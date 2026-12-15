// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Deployments.Expression.Expressions;
using Bicep.Core;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.SourceGraph;
using Bicep.IO.Abstraction;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler.ArmHelpers;

internal sealed record ExtractedImportSymbol(
    NameType NameType,
    string RawArmKey,
    string ExportedName,
    bool IsWildcard);

internal sealed record ExtractedImportGroup(
    string RelativePath,
    JObject SyntheticTemplate,
    List<ExtractedImportSymbol> Symbols);

internal sealed record ExtractedImportsResult(
    List<ExtractedImportGroup> Groups,
    HashSet<string> ExtractedDefinitions,
    HashSet<string> ExtractedFunctions,
    HashSet<string> ExtractedVariables);

internal static class CompileTimeImportExtractor
{
    private const string DefinitionsRefPrefix = "#/definitions/";

    private sealed record CandidateGroup(
        string RelativePath,
        IOUri TargetUri,
        List<JProperty> Defs,
        List<(string ns, string name, JObject decl)> Funcs,
        List<string> VarNames,
        Dictionary<string, string> DefRenameMap,
        Dictionary<string, string> VarRenameMap,
        Dictionary<string, string> FuncRenameMap);

    public static ExtractedImportsResult Extract(
        JObject template,
        IOUri currentBicepUri,
        ActiveSourceFileSet workspace,
        HashSet<IOUri> reservedFileUris,
        IReadOnlyList<JProperty> definitions,
        IReadOnlyList<(string @namespace, string name, JObject declaration)> functionsList,
        IReadOnlyList<(string name, JToken value, bool isCopyVariable)> variablesList,
        IReadOnlyDictionary<string, (JObject? TypeSchema, string? Description)> exportedVariablesByName,
        Func<string, string, string> getBicepFunctionName)
    {
        var extractedGroups = new List<ExtractedImportGroup>();
        var extractedDefinitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extractedFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extractedVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var prefixesBySource = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var defsBySource = new Dictionary<string, List<JProperty>>(StringComparer.OrdinalIgnoreCase);
        var funcsBySource = new Dictionary<string, List<(string ns, string name, JObject decl)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var def in definitions)
        {
            if (def.Value is JObject defObj && TryGetImportedSourceTemplate(defObj) is { } src)
            {
                defsBySource.GetOrAdd(src, _ => []).Add(def);
                if (TryGetNumericImportPrefix(def.Name) is { } prefix)
                {
                    prefixesBySource.GetOrAdd(src, _ => new(StringComparer.OrdinalIgnoreCase)).Add(prefix);
                }
            }
        }

        foreach (var (ns, name, decl) in functionsList)
        {
            if (TryGetImportedSourceTemplate(decl) is { } src)
            {
                funcsBySource.GetOrAdd(src, _ => []).Add((ns, name, decl));
                if (IsNumericImportPrefix(ns))
                {
                    prefixesBySource.GetOrAdd(src, _ => new(StringComparer.OrdinalIgnoreCase)).Add(ns);
                }
            }
        }

        var allSources = defsBySource.Keys.Union(funcsBySource.Keys, StringComparer.OrdinalIgnoreCase).ToArray();
        if (allSources.Length == 0)
        {
            return new(extractedGroups, extractedDefinitions, extractedFunctions, extractedVariables);
        }

        var allVariablesByName = variablesList.ToDictionary(v => v.name, v => v, StringComparer.OrdinalIgnoreCase);
        var claimedVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<CandidateGroup>();

        foreach (var sourceTemplate in allSources)
        {
            if (TryResolveLocalImportFilePath(sourceTemplate, currentBicepUri, workspace, reservedFileUris) is not { } resolved)
            {
                continue;
            }

            var prefixes = prefixesBySource.TryGetValue(sourceTemplate, out var p)
                ? p
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groupDefs = defsBySource.TryGetValue(sourceTemplate, out var d) ? d : [];
            var groupFuncs = funcsBySource.TryGetValue(sourceTemplate, out var f) ? f : [];

            var groupVarNames = CollectGroupVariables(variablesList, allVariablesByName, claimedVars, prefixes, groupFuncs);
            var groupVarSet = new HashSet<string>(groupVarNames, StringComparer.OrdinalIgnoreCase);

            if (!IsSelfContained(groupDefs, groupFuncs, groupVarNames, groupVarSet, allVariablesByName, exportedVariablesByName))
            {
                continue;
            }

            // Build rename maps (stripping _<N>. prefix)
            var defRenameMap = groupDefs.ToDictionary(x => x.Name, x => StripPrefix(x.Name, prefixes), StringComparer.OrdinalIgnoreCase);
            var varRenameMap = groupVarNames.ToDictionary(x => x, x => StripPrefix(x, prefixes), StringComparer.OrdinalIgnoreCase);
            var funcRenameMap = groupFuncs.ToDictionary(
                x => $"{x.ns}.{x.name}",
                x => $"{EmitConstants.UserDefinedFunctionsNamespace}.{x.name}",
                StringComparer.OrdinalIgnoreCase);

            // Avoid duplicate stripped names within the same file
            if (defRenameMap.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != defRenameMap.Count ||
                varRenameMap.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != varRenameMap.Count ||
                groupFuncs.Select(x => x.name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != groupFuncs.Count)
            {
                continue;
            }

            reservedFileUris.Add(resolved.TargetUri);
            candidates.Add(new CandidateGroup(resolved.RelativePath, resolved.TargetUri, groupDefs, groupFuncs, groupVarNames, defRenameMap, varRenameMap, funcRenameMap));

            foreach (var def in groupDefs)
            {
                extractedDefinitions.Add(def.Name);
            }

            foreach (var (ns, name, _) in groupFuncs)
            {
                extractedFunctions.Add(getBicepFunctionName(ns, name));
            }

            foreach (var vName in groupVarNames)
            {
                extractedVariables.Add(vName);
                claimedVars.Add(vName);
            }
        }

        if (candidates.Count == 0)
        {
            return new(extractedGroups, extractedDefinitions, extractedFunctions, extractedVariables);
        }

        // Only export and import symbols that are directly referenced by what remains in the parent template.
        var (parentReferencedDefs, parentReferencedFuncs, parentReferencedVars) = CollectParentReferences(
            template,
            definitions,
            functionsList,
            variablesList,
            extractedDefinitions,
            extractedFunctions,
            extractedVariables,
            getBicepFunctionName);

        foreach (var group in candidates)
        {
            var symbols = new List<ExtractedImportSymbol>();
            var exportedDefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exportedFuncKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exportedVarNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var def in group.Defs)
            {
                if (parentReferencedDefs.Contains(def.Name))
                {
                    exportedDefNames.Add(def.Name);
                    symbols.Add(new(NameType.Type, def.Name, group.DefRenameMap[def.Name], TryGetNumericImportPrefix(def.Name) is not null));
                }
            }

            foreach (var (ns, name, _) in group.Funcs)
            {
                var funcKey = getBicepFunctionName(ns, name);
                if (parentReferencedFuncs.Contains(funcKey))
                {
                    exportedFuncKeys.Add(funcKey);
                    symbols.Add(new(NameType.Function, funcKey, name, IsNumericImportPrefix(ns)));
                }
            }

            foreach (var vName in group.VarNames)
            {
                if (parentReferencedVars.Contains(vName))
                {
                    exportedVarNames.Add(vName);
                    symbols.Add(new(NameType.Variable, vName, group.VarRenameMap[vName], TryGetNumericImportPrefix(vName) is not null));
                }
            }

            if (symbols.Count == 0)
            {
                // Nothing in the parent template references this group; keep its declarations inline instead of emitting an empty import.
                reservedFileUris.Remove(group.TargetUri);
                foreach (var def in group.Defs)
                {
                    extractedDefinitions.Remove(def.Name);
                }

                foreach (var (ns, name, _) in group.Funcs)
                {
                    extractedFunctions.Remove(getBicepFunctionName(ns, name));
                }

                foreach (var vName in group.VarNames)
                {
                    extractedVariables.Remove(vName);
                }

                continue;
            }

            var syntheticTemplate = BuildSyntheticTemplate(
                template,
                group,
                allVariablesByName,
                exportedVariablesByName,
                exportedDefNames,
                exportedFuncKeys,
                exportedVarNames,
                getBicepFunctionName);

            extractedGroups.Add(new ExtractedImportGroup(group.RelativePath, syntheticTemplate, symbols));
        }

        return new(extractedGroups, extractedDefinitions, extractedFunctions, extractedVariables);
    }

    private static (HashSet<string> Defs, HashSet<string> Funcs, HashSet<string> Vars) CollectParentReferences(
        JObject template,
        IReadOnlyList<JProperty> definitions,
        IReadOnlyList<(string @namespace, string name, JObject declaration)> functionsList,
        IReadOnlyList<(string name, JToken value, bool isCopyVariable)> variablesList,
        HashSet<string> extractedDefinitions,
        HashSet<string> extractedFunctions,
        HashSet<string> extractedVariables,
        Func<string, string, string> getBicepFunctionName)
    {
        var referencedDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedFuncs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanToken(JToken? token)
        {
            if (token is null)
            {
                return;
            }

            VisitDefinitionRefs(token, (_, root, _) => referencedDefs.Add(root));
            CollectReferencedVariables(token, referencedVars);
            JTokenHelpers.VisitExpressions(token, expr =>
            {
                if (expr is FunctionExpression fn && fn.Function.Split('.') is { Length: 2 } parts)
                {
                    referencedFuncs.Add(getBicepFunctionName(parts[0], parts[1]));
                }
            });
        }

        foreach (var sectionName in new[] { "parameters", "outputs", "resources", "imports", "extensions" })
        {
            ScanToken(TemplateHelpers.GetProperty(template, sectionName)?.Value);
        }

        if (TemplateHelpers.GetProperty(template, "metadata")?.Value is JObject metadataObj)
        {
            foreach (var prop in metadataObj.Properties())
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(prop.Name, LanguageConstants.TemplateMetadataExportedVariablesName) &&
                    prop.Value is JArray exportedVarsArray)
                {
                    foreach (var entry in exportedVarsArray.OfType<JObject>())
                    {
                        if (TemplateHelpers.GetProperty(entry, "name")?.Value.Value<string>() is { } varName &&
                            !extractedVariables.Contains(varName))
                        {
                            ScanToken(entry);
                        }
                    }
                }
                else
                {
                    ScanToken(prop.Value);
                }
            }
        }

        foreach (var def in definitions)
        {
            if (!extractedDefinitions.Contains(def.Name))
            {
                ScanToken(def.Value);
            }
        }

        foreach (var (ns, name, decl) in functionsList)
        {
            if (!extractedFunctions.Contains(getBicepFunctionName(ns, name)))
            {
                ScanToken(decl);
            }
        }

        foreach (var (name, value, _) in variablesList)
        {
            if (!extractedVariables.Contains(name))
            {
                ScanToken(value);
            }
        }

        return (referencedDefs, referencedFuncs, referencedVars);
    }

    private static string? TryGetImportedSourceTemplate(JObject obj)
        => TemplateHelpers.GetNestedProperty(obj, "metadata", LanguageConstants.MetadataImportedFromPropertyName, LanguageConstants.ImportMetadataSourceTemplatePropertyName)?.Value<string>();

    private static bool IsNumericImportPrefix(string value)
        => value.Length > 1 && value[0] == '_' && value[1..].All(char.IsAsciiDigit);

    private static string? TryGetNumericImportPrefix(string name)
    {
        if (name.Length > 2 && name[0] == '_' && name.IndexOf('.') is int dotIndex and > 1)
        {
            var prefix = name[..dotIndex];
            if (IsNumericImportPrefix(prefix))
            {
                return prefix;
            }
        }

        return null;
    }

    private static string StripPrefix(string name, IReadOnlySet<string> prefixes)
        => TryGetNumericImportPrefix(name) is { } prefix && prefixes.Contains(prefix)
            ? name[(prefix.Length + 1)..]
            : name;

    private static (string RelativePath, IOUri TargetUri)? TryResolveLocalImportFilePath(
        string sourceTemplate,
        IOUri currentBicepUri,
        ActiveSourceFileSet workspace,
        HashSet<IOUri> reservedUris)
    {
        if (string.IsNullOrWhiteSpace(sourceTemplate) ||
            sourceTemplate.Contains(':') ||
            sourceTemplate.StartsWith('/') ||
            sourceTemplate.StartsWith('\\'))
        {
            return null;
        }

        var normalized = sourceTemplate.Replace('\\', '/').TrimStart('.').TrimStart('/');
        if (sourceTemplate.Replace('\\', '/').Split('/').Any(seg => seg == ".."))
        {
            var lastSegment = normalized.Split('/').LastOrDefault() ?? "shared";
            var dotIdx = lastSegment.LastIndexOf('.');
            var fileName = dotIdx > 0 ? lastSegment[..dotIdx] : lastSegment;
            normalized = $"imported_{UniqueNamingResolver.EscapeIdentifier(fileName, isGenerated: true)}.bicep";
        }
        else if (!normalized.EndsWith(LanguageConstants.LanguageFileExtension, StringComparison.OrdinalIgnoreCase))
        {
            // The source may be an ARM JSON template; the reconstructed file is always Bicep.
            var dotIdx = normalized.LastIndexOf('.');
            var baseName = dotIdx > normalized.LastIndexOf('/') + 1 ? normalized[..dotIdx] : normalized;
            normalized = $"{baseName}{LanguageConstants.LanguageFileExtension}";
        }

        var relativePath = $"./{normalized}";
        try
        {
            var targetUri = currentBicepUri.Resolve(relativePath);
            if (targetUri.Equals(currentBicepUri) ||
                workspace.TryGetSourceFile(targetUri) is not null ||
                reservedUris.Contains(targetUri))
            {
                return null;
            }

            return (relativePath, targetUri);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static List<string> CollectGroupVariables(
        IReadOnlyList<(string name, JToken value, bool isCopyVariable)> variablesList,
        IReadOnlyDictionary<string, (string name, JToken value, bool isCopyVariable)> allVariablesByName,
        HashSet<string> claimedVars,
        HashSet<string> prefixes,
        List<(string ns, string name, JObject decl)> groupFuncs)
    {
        var groupVarNames = new List<string>();
        var groupVarSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var v in variablesList)
        {
            if (!claimedVars.Contains(v.name) &&
                TryGetNumericImportPrefix(v.name) is { } vPrefix &&
                prefixes.Contains(vPrefix))
            {
                groupVarNames.Add(v.name);
                groupVarSet.Add(v.name);
            }
        }

        var queue = new Queue<JToken>();
        foreach (var (_, _, decl) in groupFuncs)
        {
            queue.Enqueue(decl);
        }

        foreach (var vName in groupVarNames)
        {
            queue.Enqueue(allVariablesByName[vName].value);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectReferencedVariables(current, referenced);
            foreach (var refVar in referenced)
            {
                if (!groupVarSet.Contains(refVar) &&
                    !claimedVars.Contains(refVar) &&
                    allVariablesByName.TryGetValue(refVar, out var varInfo))
                {
                    if (TryGetNumericImportPrefix(refVar) is { } otherPrefix && !prefixes.Contains(otherPrefix))
                    {
                        continue;
                    }

                    groupVarNames.Add(refVar);
                    groupVarSet.Add(refVar);
                    queue.Enqueue(varInfo.value);
                }
            }
        }

        return groupVarNames;
    }

    private static bool IsSelfContained(
        List<JProperty> groupDefs,
        List<(string ns, string name, JObject decl)> groupFuncs,
        List<string> groupVarNames,
        HashSet<string> groupVarSet,
        IReadOnlyDictionary<string, (string name, JToken value, bool isCopyVariable)> allVariablesByName,
        IReadOnlyDictionary<string, (JObject? TypeSchema, string? Description)> exportedVariablesByName)
    {
        var groupDefSet = new HashSet<string>(groupDefs.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
        var referencedDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in groupDefs)
        {
            VisitDefinitionRefs(def.Value, (_, root, _) => referencedDefs.Add(root));
        }

        foreach (var (_, _, decl) in groupFuncs)
        {
            VisitDefinitionRefs(decl, (_, root, _) => referencedDefs.Add(root));
        }

        foreach (var vName in groupVarNames)
        {
            if (exportedVariablesByName.TryGetValue(vName, out var varMeta) && varMeta.TypeSchema is { } typeSchema)
            {
                VisitDefinitionRefs(typeSchema, (_, root, _) => referencedDefs.Add(root));
            }
        }

        if (!referencedDefs.IsSubsetOf(groupDefSet))
        {
            return false;
        }

        var allReferencedVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, _, decl) in groupFuncs)
        {
            CollectReferencedVariables(decl, allReferencedVars);
        }

        foreach (var vName in groupVarNames)
        {
            CollectReferencedVariables(allVariablesByName[vName].value, allReferencedVars);
        }

        if (!allReferencedVars.IsSubsetOf(groupVarSet))
        {
            return false;
        }

        var groupFuncSet = new HashSet<string>(groupFuncs.Select(x => $"{x.ns}.{x.name}"), StringComparer.OrdinalIgnoreCase);
        var hasExternalFuncCall = false;
        void CheckExternalFuncs(JToken tok)
        {
            JTokenHelpers.VisitExpressions(tok, expr =>
            {
                if (expr is FunctionExpression fn && fn.Function.Contains('.') && !groupFuncSet.Contains(fn.Function))
                {
                    hasExternalFuncCall = true;
                }
            });
        }

        foreach (var (_, _, decl) in groupFuncs)
        {
            CheckExternalFuncs(decl);
        }

        foreach (var vName in groupVarNames)
        {
            CheckExternalFuncs(allVariablesByName[vName].value);
        }

        return !hasExternalFuncCall;
    }

    private static JObject BuildSyntheticTemplate(
        JObject template,
        CandidateGroup group,
        IReadOnlyDictionary<string, (string name, JToken value, bool isCopyVariable)> allVariablesByName,
        IReadOnlyDictionary<string, (JObject? TypeSchema, string? Description)> exportedVariablesByName,
        HashSet<string> exportedDefNames,
        HashSet<string> exportedFuncKeys,
        HashSet<string> exportedVarNames,
        Func<string, string, string> getBicepFunctionName)
    {
        JToken RewriteGroupExpressions(JToken clonedToken)
            => JTokenHelpers.RewriteExpressions(clonedToken, expr =>
            {
                if (expr is FunctionExpression fn)
                {
                    if (fn.IsNamed("variables") &&
                        fn.Parameters.Length == 1 &&
                        ExpressionHelpers.TryGetStringValue(fn.Parameters[0]) is { } varName &&
                        group.VarRenameMap.TryGetValue(varName, out var newVarName))
                    {
                        return new FunctionExpression("variables", [new JTokenExpression(newVarName)], fn.Properties);
                    }

                    if (group.FuncRenameMap.TryGetValue(fn.Function, out var newFuncName))
                    {
                        return new FunctionExpression(newFuncName, fn.Parameters, fn.Properties);
                    }
                }

                return expr;
            });

        void RewriteDefinitionRefs(JToken token)
            => VisitDefinitionRefs(token, (refProp, root, tail) =>
            {
                if (group.DefRenameMap.TryGetValue(root, out var newRoot))
                {
                    refProp.Value = $"{DefinitionsRefPrefix}{newRoot}{tail}";
                }
            });

        JObject RewriteAndPrepareDeclaration(JObject original, bool rewriteExpressions, bool isExported)
        {
            var cloned = (JObject)(rewriteExpressions ? RewriteGroupExpressions(original.DeepClone()) : original.DeepClone());
            RewriteDefinitionRefs(cloned);

            if (TemplateHelpers.GetProperty(cloned, "metadata")?.Value is JObject metaObj)
            {
                TemplateHelpers.GetProperty(metaObj, LanguageConstants.MetadataImportedFromPropertyName)?.Remove();
                if (isExported)
                {
                    metaObj[LanguageConstants.MetadataExportedPropertyName] = true;
                }
                else if (!metaObj.Properties().Any())
                {
                    TemplateHelpers.GetProperty(cloned, "metadata")?.Remove();
                }
            }
            else if (isExported)
            {
                cloned["metadata"] = new JObject { [LanguageConstants.MetadataExportedPropertyName] = true };
            }

            return cloned;
        }

        var syntheticDefinitions = new JObject();
        foreach (var def in group.Defs)
        {
            syntheticDefinitions[group.DefRenameMap[def.Name]] = RewriteAndPrepareDeclaration(
                (JObject)def.Value,
                rewriteExpressions: false,
                isExported: exportedDefNames.Contains(def.Name));
        }

        var syntheticMembers = new JObject();
        foreach (var (ns, name, decl) in group.Funcs)
        {
            syntheticMembers[name] = RewriteAndPrepareDeclaration(
                decl,
                rewriteExpressions: true,
                isExported: exportedFuncKeys.Contains(getBicepFunctionName(ns, name)));
        }

        var syntheticVariables = new JObject();
        var syntheticCopyVars = new JArray();
        var syntheticExportedVars = new JArray();
        foreach (var vName in group.VarNames)
        {
            var (_, vVal, isCopy) = allVariablesByName[vName];
            var strippedName = group.VarRenameMap[vName];
            var clonedVal = RewriteGroupExpressions(vVal.DeepClone());
            if (isCopy && clonedVal is JObject copyObj)
            {
                copyObj["name"] = strippedName;
                syntheticCopyVars.Add(copyObj);
            }
            else
            {
                syntheticVariables[strippedName] = clonedVal;
            }

            if (exportedVarNames.Contains(vName))
            {
                var exportEntry = new JObject { ["name"] = strippedName };
                if (exportedVariablesByName.TryGetValue(vName, out var varMeta))
                {
                    if (varMeta.Description is { } description)
                    {
                        exportEntry[LanguageConstants.MetadataDescriptionPropertyName] = description;
                    }

                    if (varMeta.TypeSchema is { } typeSchema)
                    {
                        var clonedSchema = (JObject)typeSchema.DeepClone();
                        RewriteDefinitionRefs(clonedSchema);
                        exportEntry["type"] = clonedSchema;
                    }
                }

                syntheticExportedVars.Add(exportEntry);
            }
        }

        if (syntheticCopyVars.Count > 0)
        {
            syntheticVariables[LanguageConstants.CopyLoopIdentifier] = syntheticCopyVars;
        }

        var syntheticTemplate = new JObject
        {
            ["$schema"] = TemplateHelpers.GetProperty(template, "$schema")?.Value?.ToString()
                ?? "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
            ["languageVersion"] = "2.0",
            ["contentVersion"] = "1.0.0.0",
            ["definitions"] = syntheticDefinitions,
            ["variables"] = syntheticVariables,
            ["resources"] = new JObject(),
        };

        if (syntheticExportedVars.Count > 0)
        {
            syntheticTemplate["metadata"] = new JObject
            {
                [LanguageConstants.TemplateMetadataExportedVariablesName] = syntheticExportedVars,
            };
        }

        if (syntheticMembers.Properties().Any())
        {
            syntheticTemplate["functions"] = new JArray
            {
                new JObject
                {
                    ["namespace"] = EmitConstants.UserDefinedFunctionsNamespace,
                    ["members"] = syntheticMembers,
                },
            };
        }

        return syntheticTemplate;
    }

    private static void CollectReferencedVariables(JToken token, HashSet<string> referencedVars)
    {
        JTokenHelpers.VisitExpressions(token, expr =>
        {
            if (ExpressionHelpers.TryGetNamedFunction(expr, "variables") is { Parameters.Length: 1 } varFunc &&
                ExpressionHelpers.TryGetStringValue(varFunc.Parameters[0]) is { } varName)
            {
                referencedVars.Add(varName);
            }
        });
    }

    private static void VisitDefinitionRefs(JToken token, Action<JProperty, string, string> onRef)
    {
        if (token is JObject obj)
        {
            if (TemplateHelpers.GetProperty(obj, "$ref") is { Value: JValue { Value: string refStr } } refProp &&
                refStr.StartsWith(DefinitionsRefPrefix, StringComparison.Ordinal))
            {
                var rest = refStr[DefinitionsRefPrefix.Length..];
                var slashIdx = rest.IndexOf('/');
                var rawRoot = slashIdx >= 0 ? rest[..slashIdx] : rest;
                var tail = slashIdx >= 0 ? rest[slashIdx..] : string.Empty;
                onRef(refProp, StringExtensions.Rfc6901Decode(rawRoot), tail);
            }

            foreach (var prop in obj.Properties())
            {
                VisitDefinitionRefs(prop.Value, onRef);
            }
        }
        else if (token is JArray arr)
        {
            foreach (var item in arr)
            {
                VisitDefinitionRefs(item, onRef);
            }
        }
    }
}
