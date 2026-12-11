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

internal sealed record ExtractedImportGroup(
    string RelativePath,
    JObject SyntheticTemplate,
    List<(NameType NameType, string RawArmKey, string ExportedName)> Symbols);

internal sealed record ExtractedImportsResult(
    List<ExtractedImportGroup> Groups,
    HashSet<string> ExtractedDefinitions,
    HashSet<string> ExtractedFunctions,
    HashSet<string> ExtractedVariables);

internal static class CompileTimeImportExtractor
{
    private const string DefinitionsRefPrefix = "#/definitions/";

    public static ExtractedImportsResult Extract(
        JObject template,
        IOUri currentBicepUri,
        ActiveSourceFileSet workspace,
        IReadOnlyList<JProperty> definitions,
        IReadOnlyList<(string @namespace, string name, JObject declaration)> functionsList,
        IReadOnlyList<(string name, JToken value, bool isCopyVariable)> variablesList,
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

        foreach (var sourceTemplate in allSources)
        {
            var relativePath = TryResolveLocalImportFilePath(sourceTemplate, currentBicepUri, workspace);
            if (relativePath is null)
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

            if (!IsSelfContained(groupDefs, groupFuncs, groupVarNames, groupVarSet, allVariablesByName))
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

            var syntheticTemplate = BuildSyntheticTemplate(template, groupDefs, groupFuncs, groupVarNames, allVariablesByName, defRenameMap, varRenameMap, funcRenameMap);

            var symbols = new List<(NameType NameType, string RawArmKey, string ExportedName)>();
            foreach (var def in groupDefs)
            {
                symbols.Add((NameType.Type, def.Name, defRenameMap[def.Name]));
                extractedDefinitions.Add(def.Name);
            }

            foreach (var (ns, name, _) in groupFuncs)
            {
                var funcKey = getBicepFunctionName(ns, name);
                symbols.Add((NameType.Function, funcKey, name));
                extractedFunctions.Add(funcKey);
            }

            foreach (var vName in groupVarNames)
            {
                symbols.Add((NameType.Variable, vName, varRenameMap[vName]));
                extractedVariables.Add(vName);
                claimedVars.Add(vName);
            }

            if (symbols.Count > 0)
            {
                extractedGroups.Add(new ExtractedImportGroup(relativePath, syntheticTemplate, symbols));
            }
        }

        return new(extractedGroups, extractedDefinitions, extractedFunctions, extractedVariables);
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

    private static string? TryResolveLocalImportFilePath(string sourceTemplate, IOUri currentBicepUri, ActiveSourceFileSet workspace)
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

        var relativePath = $"./{normalized}";
        try
        {
            var targetUri = currentBicepUri.Resolve(relativePath);
            if (targetUri.Equals(currentBicepUri) || workspace.TryGetSourceFile(targetUri) is not null)
            {
                return null;
            }

            return relativePath;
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
        IReadOnlyDictionary<string, (string name, JToken value, bool isCopyVariable)> allVariablesByName)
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
        List<JProperty> groupDefs,
        List<(string ns, string name, JObject decl)> groupFuncs,
        List<string> groupVarNames,
        IReadOnlyDictionary<string, (string name, JToken value, bool isCopyVariable)> allVariablesByName,
        IReadOnlyDictionary<string, string> defRenameMap,
        IReadOnlyDictionary<string, string> varRenameMap,
        IReadOnlyDictionary<string, string> funcRenameMap)
    {
        JToken RewriteGroupExpressions(JToken clonedToken)
            => JTokenHelpers.RewriteExpressions(clonedToken, expr =>
            {
                if (expr is FunctionExpression fn)
                {
                    if (fn.IsNamed("variables") &&
                        fn.Parameters.Length == 1 &&
                        ExpressionHelpers.TryGetStringValue(fn.Parameters[0]) is { } varName &&
                        varRenameMap.TryGetValue(varName, out var newVarName))
                    {
                        return new FunctionExpression("variables", [new JTokenExpression(newVarName)], fn.Properties);
                    }

                    if (funcRenameMap.TryGetValue(fn.Function, out var newFuncName))
                    {
                        return new FunctionExpression(newFuncName, fn.Parameters, fn.Properties);
                    }
                }

                return expr;
            });

        static void MarkExported(JObject obj)
        {
            if (TemplateHelpers.GetProperty(obj, "metadata")?.Value is not JObject metaObj)
            {
                metaObj = new JObject();
                obj["metadata"] = metaObj;
            }

            TemplateHelpers.GetProperty(metaObj, LanguageConstants.MetadataImportedFromPropertyName)?.Remove();
            metaObj[LanguageConstants.MetadataExportedPropertyName] = true;
        }

        var syntheticDefinitions = new JObject();
        foreach (var def in groupDefs)
        {
            var cloned = (JObject)def.Value.DeepClone();
            VisitDefinitionRefs(cloned, (refProp, root, tail) =>
            {
                if (defRenameMap.TryGetValue(root, out var newRoot))
                {
                    refProp.Value = $"{DefinitionsRefPrefix}{newRoot}{tail}";
                }
            });
            MarkExported(cloned);
            syntheticDefinitions[defRenameMap[def.Name]] = cloned;
        }

        var syntheticMembers = new JObject();
        foreach (var (_, name, decl) in groupFuncs)
        {
            var cloned = (JObject)RewriteGroupExpressions(decl.DeepClone());
            VisitDefinitionRefs(cloned, (refProp, root, tail) =>
            {
                if (defRenameMap.TryGetValue(root, out var newRoot))
                {
                    refProp.Value = $"{DefinitionsRefPrefix}{newRoot}{tail}";
                }
            });
            MarkExported(cloned);
            syntheticMembers[name] = cloned;
        }

        var syntheticVariables = new JObject();
        var syntheticCopyVars = new JArray();
        var syntheticExportedVars = new JArray();
        foreach (var vName in groupVarNames)
        {
            var (_, vVal, isCopy) = allVariablesByName[vName];
            var strippedName = varRenameMap[vName];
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

            syntheticExportedVars.Add(new JObject { ["name"] = strippedName });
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
            ["metadata"] = new JObject
            {
                [LanguageConstants.TemplateMetadataExportedVariablesName] = syntheticExportedVars,
            },
            ["definitions"] = syntheticDefinitions,
            ["variables"] = syntheticVariables,
            ["resources"] = new JObject(),
        };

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
            if (TemplateHelpers.GetProperty(obj, "$ref") is { } refProp &&
                refProp.Value.Value<string>() is { } refStr &&
                refStr.StartsWith(DefinitionsRefPrefix, StringComparison.Ordinal))
            {
                var rest = refStr[DefinitionsRefPrefix.Length..];
                var slashIdx = rest.IndexOf('/');
                var rawRoot = slashIdx >= 0 ? rest[..slashIdx] : rest;
                var tail = slashIdx >= 0 ? rest[slashIdx..] : string.Empty;
                onRef(refProp, TypeSchemaConverter.UnescapeJsonPointerSegment(rawRoot), tail);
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
