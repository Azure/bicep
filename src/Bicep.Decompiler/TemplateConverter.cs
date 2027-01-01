// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Deployments.Templates.Expressions;
using Bicep.Core;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Decompiler.Exceptions;
using Bicep.IO.Abstraction;
using Microsoft.WindowsAzure.ResourceStack.Common.Extensions;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler
{
    public class TemplateConverter
    {
        private static readonly HashSet<string> ParameterAllowedProperties = new(StringComparer.OrdinalIgnoreCase) { "defaultValue" };
        private static readonly HashSet<string> OutputAllowedProperties = new(StringComparer.OrdinalIgnoreCase) { "value", LanguageConstants.CopyLoopIdentifier };
        private static readonly HashSet<string> FunctionParameterAllowedProperties = new(StringComparer.OrdinalIgnoreCase) { "name" };
        private static readonly HashSet<string> FunctionOutputAllowedProperties = new(StringComparer.OrdinalIgnoreCase) { "value" };

        private readonly TemplateConversionContext context;
        private readonly ExpressionConverter expressionConverter;
        private readonly TypeSchemaConverter typeSchemaConverter;
        private readonly ResourceConverter resourceConverter;

        private TemplateConverter(
            ISourceFileFactory sourceFileFactory,
            ActiveSourceFileSet workspace,
            IOUri bicepFileUri,
            JObject template,
            Dictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule,
            HashSet<IOUri> reservedFileUris,
            DecompileOptions options)
        {
            this.context = new TemplateConversionContext(sourceFileFactory, workspace, bicepFileUri, template, jsonTemplateUrisByModule, reservedFileUris, options);
            this.expressionConverter = new ExpressionConverter(this.context);
            this.typeSchemaConverter = new TypeSchemaConverter(
                name => this.context.TryLookupSymbol(NameType.Type, name),
                this.context.IsSymbolShadowed,
                this.expressionConverter.TryParseJToken);
            this.resourceConverter = new ResourceConverter(
                this.context,
                this.expressionConverter,
                this.typeSchemaConverter,
                (nestedUri, nestedTemplate, nestedOptions) => new TemplateConverter(
                    sourceFileFactory,
                    workspace,
                    nestedUri,
                    nestedTemplate,
                    jsonTemplateUrisByModule,
                    reservedFileUris,
                    nestedOptions).Parse());
        }

        public static (ProgramSyntax programSyntax, IReadOnlyDictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule) DecompileTemplate(
            ISourceFileFactory sourceFileFactory,
            ActiveSourceFileSet workspace,
            IOUri bicepFileUri,
            JObject templateObject,
            DecompileOptions options)
        {
            var instance = new TemplateConverter(
                sourceFileFactory,
                workspace,
                bicepFileUri,
                templateObject,
                new(),
                new(),
                options);

            return (instance.Parse(), instance.context.JsonTemplateUrisByModule);
        }

        public static (ProgramSyntax programSyntax, IReadOnlyDictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule) DecompileTemplate(
            ISourceFileFactory sourceFileFactory,
            ActiveSourceFileSet workspace,
            IOUri bicepFileUri,
            string content,
            DecompileOptions options)
        {
            JObject templateObject = JTokenHelpers.LoadJson(content, JObject.Load, options.IgnoreTrailingInput);
            return DecompileTemplate(sourceFileFactory, workspace, bicepFileUri, templateObject, options);
        }

        public static SyntaxBase? DecompileJsonValue(
            ISourceFileFactory sourceFileFactory,
            ActiveSourceFileSet workspace,
            IOUri bicepFileUri,
            string jsonInput,
            DecompileOptions options)
        {
            JToken jToken = JTokenHelpers.LoadJson(jsonInput, JToken.Load, options.IgnoreTrailingInput);

            var instance = new TemplateConverter(
                sourceFileFactory,
                workspace,
                bicepFileUri,
                new JObject(),
                new(),
                new(),
                options);

            return instance.expressionConverter.ParseJToken(jToken);
        }

        public static IEnumerable<(string @namespace, string name, JObject declaration)> GetFunctions(IEnumerable<JToken> functionsBlock)
        {
            foreach (var ns in functionsBlock)
            {
                var nsObject = TemplateHelpers.AssertObject(ns);
                var nsName = TemplateHelpers.AssertString(TemplateHelpers.AssertRequiredProperty(nsObject, "namespace"));
                var members = TemplateHelpers.AssertRequiredProperty(nsObject, "members");

                var membersObject = TemplateHelpers.AssertObject(members);

                foreach (var property in membersObject.Properties())
                {
                    var functionName = property.Name;
                    var functionObject = TemplateHelpers.AssertObject(property.Value);

                    yield return (nsName, functionName, functionObject);
                }
            }
        }

        private JToken? GetTemplateProperty(string name)
            => TemplateHelpers.GetProperty(context.Template, name)?.Value;

        private T GetTemplatePropertyOrDefault<T>(string name) where T : JToken, new()
            => GetTemplateProperty(name) switch
            {
                null => new T(),
                T value => value,
                var value => throw new ConversionFailedException($"Unexpected type for template property '{name}'.", value),
            };

        private ProgramSyntax Parse()
        {
            var statements = new List<SyntaxBase>();

            TemplateHelpers.ValidateProperties(context.Template, "template",
                "$schema", "contentVersion", "languageVersion", "apiProfile", "metadata", "definitions", "imports", "extensions",
                "parameters", "variables", "functions", "resources", "outputs");
            if (GetTemplateProperty("apiProfile") is { } profile && TemplateHelpers.AssertString(profile).Length > 0)
            {
                throw new ConversionFailedException("Bicep does not support template API profiles.", profile);
            }

            var targetScope = ParseTargetScope(context.Template);
            if (targetScope != null)
            {
                context.TargetScope = (targetScope.Value as StringSyntax)?.TryGetLiteralValue();
                statements.Add(targetScope);
            }

            var metadata = GetTemplatePropertyOrDefault<JObject>("metadata").Properties();
            var definitions = GetTemplatePropertyOrDefault<JObject>("definitions").Properties();
            var imports = GetTemplatePropertyOrDefault<JObject>("imports").Properties();
            var extensions = GetTemplatePropertyOrDefault<JObject>("extensions").Properties();
            var parameters = GetTemplatePropertyOrDefault<JObject>("parameters").Properties();
            var variables = GetTemplatePropertyOrDefault<JObject>("variables").Properties();
            var outputs = GetTemplatePropertyOrDefault<JObject>("outputs").Properties();
            var functions = GetTemplatePropertyOrDefault<JArray>("functions");

            var extensionEntries = imports.Select(p => (Property: p, IsExtensionsBlock: false))
                .Concat(extensions.Select(p => (Property: p, IsExtensionsBlock: true)))
                .ToArray();

            foreach (var (extProp, isExtensionsBlock) in extensionEntries)
            {
                if (extProp.Value is JObject extObj &&
                    string.Equals(TemplateConversionContext.GetExtensionProviderName(extObj, isExtensionsBlock), AzNamespaceType.Settings.TemplateExtensionName, StringComparison.OrdinalIgnoreCase))
                {
                    context.AzExtensionAliases.Add(extProp.Name);
                }
            }

            if (TemplateHelpers.GetNestedProperty(context.Template, "metadata", LanguageConstants.TemplateMetadataExportedVariablesName) is JArray exportedVarsArray)
            {
                foreach (var entry in exportedVarsArray.OfType<JObject>())
                {
                    if (TemplateHelpers.GetProperty(entry, "name")?.Value.Value<string>() is { } varName)
                    {
                        var typeSchema = TemplateHelpers.GetProperty(entry, "type")?.Value as JObject;
                        var description = TemplateHelpers.GetProperty(entry, LanguageConstants.MetadataDescriptionPropertyName)?.Value.Value<string>();
                        context.ExportedVariablesByName[varName] = (typeSchema, description);
                    }
                }
            }

            var flattenedResources = ParseResourcesList(GetTemplateProperty("resources"));
            var definitionsList = definitions.ToArray();
            var functionsList = GetFunctions(functions).ToArray();
            var variablesList = GetVariables(variables).ToArray();

            var extracted = CompileTimeImportExtractor.Extract(
                context.Template,
                context.BicepFileUri,
                context.Workspace,
                context.ReservedFileUris,
                definitionsList,
                functionsList,
                variablesList,
                context.ExportedVariablesByName,
                TemplateConversionContext.GetBicepFunctionName);

            var remainingDefinitions = definitionsList.Where(d => !extracted.ExtractedDefinitions.Contains(d.Name)).ToArray();
            var remainingFunctions = functionsList.Where(f => !extracted.ExtractedFunctions.Contains(TemplateConversionContext.GetBicepFunctionName(f.@namespace, f.name))).ToArray();
            var remainingVariables = variablesList.Where(v => !extracted.ExtractedVariables.Contains(v.name)).ToArray();

            RegisterNames(parameters, extensionEntries, remainingDefinitions, flattenedResources, remainingVariables, outputs, remainingFunctions);

            var compileTimeImports = RegisterAndBuildCompileTimeImports(extracted.Groups);

            var copyResourceLookup = BuildCopyResourceLookup(flattenedResources);
            var variablesByName = variablesList.ToOrdinalInsensitiveDictionary(x => x.name, x => x);
            var evalContext = new TemplateExpressionEvaluationHelper
            {
                OnGetVariable = (variableName, _) => variablesByName[variableName].value,
            }.EvaluationContext;

            // We are ignoring _generator metadata since it is generated by bicep build
            AddSyntaxBlock(statements, metadata.Where(x => !x.Name.StartsWith('_')).Select(ParseMetadata), false);
            AddSyntaxBlock(statements, extensionEntries.Select(x => ParseExtension(x.Property, x.IsExtensionsBlock)), false);
            AddSyntaxBlock(statements, compileTimeImports, false);
            AddSyntaxBlock(statements, remainingDefinitions.Select(ParseTypeDeclaration), true);
            AddSyntaxBlock(statements, remainingFunctions.Select(x => ParseFunctionDeclaration(x.@namespace, x.name, x.declaration)), true);
            AddSyntaxBlock(statements, parameters.Select(ParseParam), false);
            AddSyntaxBlock(statements, remainingVariables.Select(x => context.WithoutPropertyLoops(() => ParseVariable(x.name, x.value, x.isCopyVariable))), false);
            var resources = flattenedResources.Select(resource => resourceConverter.ParseResource(evalContext, copyResourceLookup, resource)).ToArray();
            AddSyntaxBlock(statements, resourceConverter.ReferencedVaults.Concat(resources), true);
            AddSyntaxBlock(statements, outputs.Select(x => context.WithoutPropertyLoops(() => ParseOutput(x))), false);

            return new ProgramSyntax(
                statements.SelectMany(x => new[] { x, SyntaxFactory.NewlineToken }),
                SyntaxFactory.EndOfFileToken);
        }

        private static ResourceEntry[] ParseResourcesList(JToken? resourcesToken)
            => resourcesToken switch
            {
                JObject resourcesObject => resourcesObject.Properties()
                    .Select(prop =>
                    {
                        var resourceObj = prop.Value as JObject
                            ?? throw new ConversionFailedException($"Unable to read resource '{prop.Name}'", prop.Value);
                        return new ResourceEntry(prop.Name, resourceObj);
                    })
                    .ToArray(),
                JArray resourcesArray => ParseClassicResources(resourcesArray),
                null => [],
                _ => throw new ConversionFailedException("Expected \"resources\" to be an array or object", resourcesToken),
            };

        private static ResourceEntry[] ParseClassicResources(JArray resources)
        {
            var entries = resources.SelectMany(resource => TemplateHelpers.FlattenResources(resource)).ToArray();

            // Different scopes or guards can give collections the same type and name expression.
            // In that case the copy name, not the expression, identifies the collection.
            var collections = entries.Select((entry, index) => (entry.Resource, index))
                .Where(x => TemplateHelpers.GetNestedProperty(x.Resource, "copy", "name") is not null);
            foreach (var group in collections.GroupBy(x =>
            {
                var (type, name, _) = TemplateHelpers.ParseResource(x.Resource);
                return UniqueNamingResolver.GetResourceNameKey(type, ExpressionHelpers.NormalizeNameExpression(ExpressionHelpers.ParseExpression(name)));
            }, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                foreach (var (resource, index) in group)
                {
                    entries[index] = entries[index] with { SymbolicName = entries[index].CopyName };
                }
            }
            return entries;
        }

        private Dictionary<string, string> BuildCopyResourceLookup(ResourceEntry[] flattenedResources)
        {
            var copyResourceLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in flattenedResources)
            {
                // Flattened children run in the parent's loop but do not declare another dependency target.
                if (entry.CopyName is not { } loopName)
                {
                    continue;
                }

                var (symbolicName, resource) = entry;
                string? resourceRef;
                if (symbolicName is not null)
                {
                    resourceRef = context.NameResolver.TryLookupSymbolicName(symbolicName);
                }
                else
                {
                    var (typeString, nameString, _) = TemplateHelpers.ParseResource(resource);
                    resourceRef = context.NameResolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(nameString));
                }

                if (resourceRef is not null)
                {
                    copyResourceLookup[loopName] = resourceRef;
                }
            }

            return copyResourceLookup;
        }

        private void RegisterNames(
            IEnumerable<JProperty> parameters,
            IEnumerable<(JProperty Property, bool IsExtensionsBlock)> extensionEntries,
            IEnumerable<JProperty> definitions,
            IEnumerable<ResourceEntry> resources,
            IEnumerable<(string name, JToken value, bool isCopyVariable)> variables,
            IEnumerable<JProperty> outputs,
            IEnumerable<(string @namespace, string name, JObject declaration)> functions)
        {
            // Register names in order: parameters, outputs, extensions, definitions, resources, functions, variables to deal with naming clashes.
            // This avoids renaming 'external' template symbolic names (params & outputs) where possible,
            // and prioritizes picking a shorter resource name over a shorter variable name.
            foreach (var parameter in parameters)
            {
                if (context.NameResolver.TryRequestName(NameType.Parameter, parameter.Name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for parameter {parameter.Name}", parameter);
                }
            }

            foreach (var output in outputs)
            {
                if (context.NameResolver.TryRequestName(NameType.Output, output.Name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for output {output.Name}", output);
                }
            }

            foreach (var (extProp, _) in extensionEntries)
            {
                if (context.NameResolver.TryRequestName(NameType.Extension, extProp.Name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for extension {extProp.Name}", extProp);
                }
            }

            foreach (var definition in definitions)
            {
                if (context.NameResolver.TryRequestName(NameType.Type, definition.Name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for type {definition.Name}", definition);
                }
            }

            foreach (var (symbolicName, resource) in resources)
            {
                var isExtensible = context.IsExtensibleResource(resource);
                string typeString;
                string? identifier;
                if (symbolicName is not null)
                {
                    var (parsedType, nameString, _) = TemplateHelpers.ParseSymbolicResource(resource, isExtensible);
                    typeString = parsedType;
                    var nameExpression = nameString is not null && context.UsesSymbolicNames
                        ? ExpressionHelpers.ParseExpression(nameString)
                        : null;
                    identifier = context.NameResolver.TryRequestResourceName(symbolicName, typeString, nameExpression);
                    if (identifier == null)
                    {
                        throw new ConversionFailedException($"Unable to pick unique name for resource {symbolicName}", resource);
                    }
                }
                else
                {
                    var (parsedType, nameString, _) = TemplateHelpers.ParseResource(resource);
                    typeString = parsedType;
                    identifier = context.NameResolver.TryRequestResourceName(typeString, ExpressionHelpers.ParseExpression(nameString));
                    if (identifier == null)
                    {
                        throw new ConversionFailedException($"Unable to pick unique name for resource {typeString} {nameString}", resource);
                    }
                }

                if (TemplateHelpers.GetProperty(resource, "condition")?.Value is { } condVal)
                {
                    context.ResourceConditions[identifier] = ExpressionHelpers.ParseExpression(condVal.ToString());
                }

                if (StringComparer.OrdinalIgnoreCase.Equals(typeString, TemplateWriter.NestedDeploymentResourceType))
                {
                    context.ModuleIdentifiers.Add(identifier);
                }
                else if (StringComparer.OrdinalIgnoreCase.Equals(typeString, "Microsoft.KeyVault/vaults") &&
                    !TemplateHelpers.HasProperty(resource, "scope") && !TemplateHelpers.HasProperty(resource, "resourceGroup") &&
                    !TemplateHelpers.HasProperty(resource, "subscriptionId") && !TemplateHelpers.HasProperty(resource, "copy"))
                {
                    context.LocalVaultIdentifiers.Add(identifier);
                }
                else if (isExtensible)
                {
                    context.ExtensibleResourceIdentifiers.Add(identifier);
                }
            }

            foreach (var (@namespace, name, function) in functions)
            {
                var functionName = TemplateConversionContext.GetBicepFunctionName(@namespace, name);
                if (context.NameResolver.TryRequestName(NameType.Function, functionName) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for function {name}", function);
                }
            }

            foreach (var (name, value, _) in variables)
            {
                if (context.NameResolver.TryRequestName(NameType.Variable, name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for variable {name}", value);
                }
            }
        }

        private string RequestUniqueWildcardAlias(string relativePath)
        {
            var lastSegment = relativePath.Split('/').LastOrDefault() ?? "imported";
            var dotIdx = lastSegment.LastIndexOf('.');
            var baseAlias = UniqueNamingResolver.EscapeIdentifier(dotIdx > 0 ? lastSegment[..dotIdx] : lastSegment, isGenerated: true);
            if (string.IsNullOrEmpty(baseAlias))
            {
                baseAlias = "imported";
            }

            if (context.NameResolver.TryRequestName(NameType.Variable, baseAlias) is { } assigned)
            {
                return assigned;
            }

            for (var i = 1; ; i++)
            {
                if (context.NameResolver.TryRequestName(NameType.Variable, $"{baseAlias}_{i}") is { } fallback)
                {
                    return fallback;
                }
            }
        }

        private List<CompileTimeImportDeclarationSyntax> RegisterAndBuildCompileTimeImports(IReadOnlyList<ExtractedImportGroup> extractedGroups)
        {
            var importDeclarations = new List<CompileTimeImportDeclarationSyntax>();
            foreach (var group in extractedGroups)
            {
                var importedUri = context.BicepFileUri.Resolve(group.RelativePath);
                var nestedConverter = new TemplateConverter(context.SourceFileFactory, context.Workspace, importedUri, group.SyntheticTemplate, context.JsonTemplateUrisByModule, context.ReservedFileUris, context.Options);
                var importedBicepFile = context.SourceFileFactory.CreateBicepFile(importedUri, nestedConverter.Parse().ToString());
                context.Workspace.UpsertSourceFile(importedBicepFile);

                var namedSymbols = group.Symbols.Where(s => !s.IsWildcard).ToArray();
                var wildcardSymbols = group.Symbols.Where(s => s.IsWildcard).ToArray();

                if (namedSymbols.Length > 0)
                {
                    var importItems = new List<SyntaxBase>();
                    foreach (var symbol in namedSymbols)
                    {
                        var localAlias = context.NameResolver.TryRequestName(symbol.NameType, symbol.ExportedName)
                            ?? context.NameResolver.TryRequestName(symbol.NameType, symbol.RawArmKey)
                            ?? throw new ConversionFailedException($"Unable to pick unique name for imported symbol '{symbol.ExportedName}'", context.Template);

                        context.ImportedSymbolAliases.GetOrAdd(symbol.NameType, _ => new(StringComparer.OrdinalIgnoreCase))[symbol.RawArmKey] = (null, localAlias);

                        if (importItems.Count > 0)
                        {
                            importItems.Add(SyntaxFactory.CommaToken);
                        }

                        SyntaxBase? asClause = string.Equals(localAlias, symbol.ExportedName, StringComparison.Ordinal)
                            ? null
                            : new AliasAsClauseSyntax(SyntaxFactory.AsKeywordToken, SyntaxFactory.CreateIdentifier(localAlias));

                        importItems.Add(new ImportedSymbolsListItemSyntax(SyntaxFactory.CreateIdentifier(symbol.ExportedName), asClause));
                    }

                    importDeclarations.Add(new CompileTimeImportDeclarationSyntax(
                        [],
                        SyntaxFactory.ImportKeywordToken,
                        new ImportedSymbolsListSyntax(SyntaxFactory.LeftBraceToken, importItems, SyntaxFactory.RightBraceToken),
                        new CompileTimeImportFromClauseSyntax(SyntaxFactory.FromKeywordToken, SyntaxFactory.CreateStringLiteral(group.RelativePath))));
                }

                if (wildcardSymbols.Length > 0)
                {
                    var wildcardAlias = RequestUniqueWildcardAlias(group.RelativePath);
                    foreach (var symbol in wildcardSymbols)
                    {
                        context.ImportedSymbolAliases.GetOrAdd(symbol.NameType, _ => new(StringComparer.OrdinalIgnoreCase))[symbol.RawArmKey] = (wildcardAlias, symbol.ExportedName);
                    }

                    importDeclarations.Add(new CompileTimeImportDeclarationSyntax(
                        [],
                        SyntaxFactory.ImportKeywordToken,
                        new WildcardImportSyntax(
                            SyntaxFactory.AsteriskToken,
                            new AliasAsClauseSyntax(SyntaxFactory.AsKeywordToken, SyntaxFactory.CreateIdentifier(wildcardAlias))),
                        new CompileTimeImportFromClauseSyntax(SyntaxFactory.FromKeywordToken, SyntaxFactory.CreateStringLiteral(group.RelativePath))));
                }
            }

            return importDeclarations;
        }

        private TypeDeclarationSyntax ParseTypeDeclaration(JProperty definition)
        {
            var schemaObj = TemplateHelpers.AssertObject(definition.Value, $"Expected type definition '{definition.Name}' to be an object");
            var typeSyntax = typeSchemaConverter.ParseTypeSchema(schemaObj, allowAllowedValuesAsUnion: true, out var decoratorsAndNewLines);
            var identifier = context.NameResolver.TryLookupName(NameType.Type, definition.Name)
                ?? throw new ConversionFailedException($"Unable to find type {definition.Name}", definition);

            var leadingNodes = decoratorsAndNewLines.Count > 0
                ? SyntaxFactory.NewlineToken.AsEnumerable().Concat(decoratorsAndNewLines)
                : decoratorsAndNewLines;

            return SyntaxFactory.CreateTypeDeclaration(identifier, typeSyntax, leadingNodes);
        }

        private ExtensionDeclarationSyntax ParseExtension(JProperty extensionProp, bool isExtensionsBlock)
        {
            var extObj = TemplateHelpers.AssertObject(extensionProp.Value, $"Expected extension '{extensionProp.Name}' to be an object");
            var namePropKey = isExtensionsBlock ? "name" : "provider";
            foreach (var prop in extObj.Properties())
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(prop.Name, namePropKey) &&
                    !StringComparer.OrdinalIgnoreCase.Equals(prop.Name, "version") &&
                    !StringComparer.OrdinalIgnoreCase.Equals(prop.Name, "config"))
                {
                    throw new ConversionFailedException($"Unrecognized extension property '{prop.Name}'.", prop);
                }
            }

            var providerName = TemplateConversionContext.GetExtensionProviderName(extObj, isExtensionsBlock);
            var version = TemplateHelpers.GetProperty(extObj, "version")?.Value?.ToString();

            var alias = extensionProp.Name;
            var resolvedAlias = context.NameResolver.TryLookupName(NameType.Extension, alias)
                ?? throw new ConversionFailedException($"Unable to find extension {alias}", extensionProp);
            string? builtInName = providerName switch
            {
                var p when string.Equals(p, AzNamespaceType.Settings.TemplateExtensionName, StringComparison.OrdinalIgnoreCase) => AzNamespaceType.BuiltInName,
                var p when string.Equals(p, K8sNamespaceType.Settings.TemplateExtensionName, StringComparison.OrdinalIgnoreCase) => K8sNamespaceType.BuiltInName,
                _ => null,
            };

            var leadingNodes = new List<SyntaxBase>();
            SyntaxBase specSyntax;
            SyntaxBase asClause;
            if (builtInName is not null)
            {
                specSyntax = SyntaxFactory.CreateIdentifier(builtInName);
                asClause = string.Equals(resolvedAlias, builtInName, StringComparison.OrdinalIgnoreCase)
                    ? SyntaxFactory.EmptySkippedTrivia
                    : new AliasAsClauseSyntax(SyntaxFactory.AsKeywordToken, SyntaxFactory.CreateIdentifier(resolvedAlias));
            }
            else
            {
                var extensionSpec = !string.IsNullOrEmpty(providerName) && !string.IsNullOrEmpty(version)
                    ? $"{providerName}@{version}"
                    : providerName ?? alias;
                leadingNodes.Add(CreateTodoComment($"Configure extension '{extensionSpec}' in bicepconfig.json or replace with a registry reference."));
                var escapedSpec = UniqueNamingResolver.EscapeIdentifier(alias, isGenerated: false);
                specSyntax = SyntaxFactory.CreateIdentifier(escapedSpec);
                asClause = string.Equals(resolvedAlias, escapedSpec, StringComparison.OrdinalIgnoreCase)
                    ? SyntaxFactory.EmptySkippedTrivia
                    : new AliasAsClauseSyntax(SyntaxFactory.AsKeywordToken, SyntaxFactory.CreateIdentifier(resolvedAlias));
            }

            SyntaxBase withClause = SyntaxFactory.EmptySkippedTrivia;
            if (TemplateHelpers.GetProperty(extObj, "config") is { } configProp)
            {
                var configObj = TemplateHelpers.AssertObject(configProp.Value, $"Expected \"config\" on extension '{extensionProp.Name}' to be an object.");
                if (configObj.Properties().Any())
                {
                    var configProps = new List<ObjectPropertySyntax>();
                    foreach (var prop in configObj.Properties())
                    {
                        JToken valToken;
                        if (isExtensionsBlock && prop.Value is JObject valObj && TemplateHelpers.GetProperty(valObj, "defaultValue") is { } defaultValProp)
                        {
                            valToken = defaultValProp.Value;
                        }
                        else if (isExtensionsBlock && prop.Value is JObject schemaObj && TemplateHelpers.HasProperty(schemaObj, "type"))
                        {
                            throw new ConversionFailedException($"Extension config property '{prop.Name}' on '{extensionProp.Name}' is missing a 'defaultValue'.", prop);
                        }
                        else
                        {
                            valToken = prop.Value;
                        }

                        configProps.Add(SyntaxFactory.CreateObjectProperty(prop.Name, expressionConverter.ParseJToken(valToken)));
                    }

                    withClause = new ExtensionWithClauseSyntax(SyntaxFactory.WithKeywordToken, SyntaxFactory.CreateObject(configProps));
                }
            }

            if (withClause is not SkippedTriviaSyntax && specSyntax is IdentifierSyntax specId)
            {
                specSyntax = SyntaxFactory.CreateIdentifierWithTrailingSpace(specId.IdentifierName);
            }

            return new ExtensionDeclarationSyntax(leadingNodes, SyntaxFactory.ExtensionKeywordToken, specSyntax, withClause, asClause);
        }

        private MetadataDeclarationSyntax ParseMetadata(JProperty value)
            => new(
                [],
                SyntaxFactory.MetadataKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(value.Name),
                SyntaxFactory.AssignmentToken,
                expressionConverter.ParseJToken(value.Value));

        private ParameterDeclarationSyntax ParseParam(JProperty value)
        {
            var paramObj = TemplateHelpers.AssertObject(value.Value, $"Expected parameter '{value.Name}' to be an object");
            if (!TemplateHelpers.HasProperty(paramObj, "$ref") &&
                TemplateHelpers.GetNestedProperty(paramObj, "metadata", LanguageConstants.MetadataResourceDerivedTypePropertyName) is null &&
                TemplateHelpers.GetProperty(paramObj, "type")?.Value is not JValue { Type: JTokenType.String } &&
                !(TemplateHelpers.IsBicepGeneratedTemplate(context.Template) && !TemplateHelpers.HasProperty(paramObj, "type")))
            {
                throw new ConversionFailedException($"Parameter '{value.Name}' is missing the required 'type' property. ARM template parameters must declare a type, for example \"type\": \"string\".", value);
            }

            var finalTypeSyntax = typeSchemaConverter.ParseTypeSchema(paramObj, allowAllowedValuesAsUnion: false, out var decoratorsAndNewLines, ParameterAllowedProperties);

            // If there are decorators, insert a NewLine token at the beginning to make it more readable.
            var leadingNodes = decoratorsAndNewLines.Count > 0
                ? SyntaxFactory.NewlineToken.AsEnumerable().Concat(decoratorsAndNewLines)
                : decoratorsAndNewLines;

            var defaultValueSyntax = context.WithoutPropertyLoops(() => context.WithoutResourceReferences(() => expressionConverter.TryParseJToken(paramObj["defaultValue"])));
            SyntaxBase? modifier = defaultValueSyntax is not null
                ? new ParameterDefaultValueSyntax(SyntaxFactory.AssignmentToken, defaultValueSyntax)
                : null;

            var identifier = context.NameResolver.TryLookupName(NameType.Parameter, value.Name) ?? throw new ConversionFailedException($"Unable to find parameter {value.Name}", value);

            if (identifier != value.Name)
            {
                leadingNodes = leadingNodes.Prepend(CreateWarningComment("This parameter was renamed during decompilation because its original name could not be used as a Bicep identifier."));
            }

            return new ParameterDeclarationSyntax(
                leadingNodes,
                SyntaxFactory.ParameterKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                finalTypeSyntax,
                modifier);
        }

        private FunctionDeclarationSyntax ParseFunctionDeclaration(string @namespace, string name, JObject body)
        {
            var parameters = TemplateHelpers.AssertRequiredProperty(body, "parameters");
            var output = TemplateHelpers.AssertRequiredProperty(body, "output");

            var parametersArray = TemplateHelpers.AssertArray(parameters);
            var outputObj = TemplateHelpers.AssertObject(output);

            var parameterData = new List<(string Name, SyntaxBase Type)>();
            foreach (var parameter in parametersArray)
            {
                var parameterObj = TemplateHelpers.AssertObject(parameter);
                var parameterName = TemplateHelpers.AssertString(TemplateHelpers.AssertRequiredProperty(parameterObj, "name"));
                var parameterType = typeSchemaConverter.ParseTypeSchema(parameterObj, allowAllowedValuesAsUnion: true, out var paramDecorators, FunctionParameterAllowedProperties);
                if (paramDecorators.Count > 0)
                {
                    throw new ConversionFailedException($"Type decorators are not supported on function parameter '{parameterName}'.", parameterObj);
                }

                parameterData.Add((parameterName, parameterType));
            }

            var outputType = typeSchemaConverter.ParseTypeSchema(outputObj, allowAllowedValuesAsUnion: true, out var outputDecorators, FunctionOutputAllowedProperties);
            if (outputDecorators.Count > 0)
            {
                throw new ConversionFailedException($"Type decorators are not supported on function output for '{name}'.", outputObj);
            }
            var outputBody = context.PerformScopedAction(
                () => context.WithoutPropertyLoops(() => expressionConverter.ParseJToken(TemplateHelpers.AssertRequiredProperty(outputObj, "value"))),
                [],
                parameterData.Select(x => x.Name));

            var leadingNodes = typeSchemaConverter.ProcessMetadataDescription(body).ToList();
            if (TemplateHelpers.GetNestedProperty(body, "metadata", LanguageConstants.MetadataExportedPropertyName) is JValue { Type: JTokenType.Boolean } exportedVal &&
                exportedVal.Value<bool>())
            {
                leadingNodes.Add(typeSchemaConverter.CreateDecorator(LanguageConstants.ExportPropertyName));
                leadingNodes.Add(SyntaxFactory.NewlineToken);
            }

            var functionName = TemplateConversionContext.GetBicepFunctionName(@namespace, name);
            var identifier = context.NameResolver.TryLookupName(NameType.Function, functionName)
                ?? throw new ConversionFailedException($"Unable to find function {name}", body);

            return SyntaxFactory.CreateFunctionDeclaration(identifier, parameterData, outputType, outputBody, leadingNodes);
        }

        private VariableDeclarationSyntax ParseVariable(string name, JToken value, bool isCopyVariable)
        {
            var identifier = context.NameResolver.TryLookupName(NameType.Variable, name) ?? throw new ConversionFailedException($"Unable to find variable {name}", value);

            SyntaxBase variableValue;
            if (isCopyVariable)
            {
                if (value is not JObject copyProperty)
                {
                    throw new ConversionFailedException($"Expected a copy object", value);
                }

                TemplateHelpers.ValidateProperties(copyProperty, "variable copy", "name", "count", "input");
                var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property");
                var input = TemplateHelpers.AssertRequiredProperty(copyProperty, "input", "The copy object is missing a \"input\" property");

                var indexIdentifier = context.GetCopyLoopIndexName(TemplateConversionContext.ResourceCopyLoopIndexVar, input);

                variableValue = expressionConverter.ProcessCopySyntax(input, indexIdentifier, input => expressionConverter.ParseJToken(input), count, name);
            }
            else
            {
                variableValue = expressionConverter.ParseJToken(value);
            }

            if (context.ExportedVariablesByName.TryGetValue(name, out var exportedVarInfo))
            {
                var leadingNodes = new List<SyntaxBase>();
                if (exportedVarInfo.Description is { } description)
                {
                    leadingNodes.Add(typeSchemaConverter.CreateDecorator(LanguageConstants.MetadataDescriptionPropertyName, SyntaxFactory.CreateStringLiteral(description)));
                    leadingNodes.Add(SyntaxFactory.NewlineToken);
                }

                SyntaxBase? typeSyntax = null;
                if (exportedVarInfo.TypeSchema is { } typeSchema)
                {
                    typeSyntax = typeSchemaConverter.ParseTypeSchema(typeSchema, allowAllowedValuesAsUnion: true, out var typeDecorators);
                    leadingNodes.AddRange(typeDecorators);
                }

                leadingNodes.Add(typeSchemaConverter.CreateDecorator(LanguageConstants.ExportPropertyName));
                leadingNodes.Add(SyntaxFactory.NewlineToken);

                return new VariableDeclarationSyntax(
                    leadingNodes,
                    SyntaxFactory.VariableKeywordToken,
                    SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                    typeSyntax,
                    SyntaxFactory.AssignmentToken,
                    variableValue);
            }

            return SyntaxFactory.CreateVariableDeclaration(identifier, variableValue);
        }

        private OutputDeclarationSyntax ParseOutput(JProperty value)
        {
            var outputObj = TemplateHelpers.AssertObject(value.Value, $"Expected output '{value.Name}' to be an object");
            var finalTypeSyntax = typeSchemaConverter.ParseTypeSchema(outputObj, allowAllowedValuesAsUnion: true, out var decoratorsAndNewLines, OutputAllowedProperties);

            var identifier = context.NameResolver.TryLookupName(NameType.Output, value.Name) ?? throw new ConversionFailedException($"Unable to find output {value.Name}", value);

            SyntaxBase valueSyntax;
            var copyVal = TemplateHelpers.GetProperty(outputObj, LanguageConstants.CopyLoopIdentifier)?.Value;
            var outputValue = TemplateHelpers.GetProperty(outputObj, "value")?.Value;
            if ((copyVal is null) == (outputValue is null))
            {
                throw new ConversionFailedException($"Output '{value.Name}' must specify exactly one of 'value' or 'copy'.", outputObj);
            }
            if (copyVal is null)
            {
                valueSyntax = expressionConverter.ParseJToken(outputValue);
            }
            else
            {
                if (copyVal is not JObject copyProperty)
                {
                    throw new ConversionFailedException($"Expected a copy object", copyVal);
                }

                var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property");
                TemplateHelpers.ValidateProperties(copyProperty, "output copy", "count", "input");
                var input = TemplateHelpers.AssertRequiredProperty(copyProperty, "input", "The copy object is missing an \"input\" property");

                var indexIdentifier = context.GetCopyLoopIndexName(TemplateConversionContext.ResourceCopyLoopIndexVar, input);

                valueSyntax = expressionConverter.ProcessCopySyntax(input, indexIdentifier, value => expressionConverter.ParseJToken(value), count);
            }

            return new OutputDeclarationSyntax(
                decoratorsAndNewLines,
                SyntaxFactory.OutputKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                finalTypeSyntax,
                SyntaxFactory.AssignmentToken,
                valueSyntax);
        }

        private static TargetScopeSyntax? ParseTargetScope(JObject template)
        {
            var schema = TemplateHelpers.AssertRequiredProperty(template, "$schema", "Unable to find a template property named $schema.");
            if (!Uri.TryCreate(schema.ToString(), UriKind.Absolute, out var schemaUri))
            {
                schemaUri = null;
            }

            switch (schemaUri?.AbsolutePath)
            {
                case "/schemas/2019-08-01/tenantDeploymentTemplate.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("tenant"));
                case "/schemas/2019-08-01/managementGroupDeploymentTemplate.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("managementGroup"));
                case "/schemas/2018-05-01/subscriptionDeploymentTemplate.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("subscription"));
                // This is for decompilation of DSC JSON config documents, which
                // is a best-effort attempt and ought to work as long as they
                // stick to ARMv1.
                case "/dsc/schemas/v3/bundled/config/document.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("local"));
                case "/schemas/2014-04-01-preview/deploymentTemplate.json":
                case "/schemas/2015-01-01/deploymentTemplate.json":
                case "/schemas/2019-04-01/deploymentTemplate.json":
                    // targetScope not required for rg-level templates as 'resourceGroup' is the default
                    return null;
            }

            throw new ConversionFailedException($"$schema value \"{schema}\" did not match any of the known ARM template deployment schemas.", schema);
        }

        private static SyntaxBase CreateWarningComment(string message)
        {
            var commentTrivia = new SyntaxTrivia(SyntaxTriviaType.SingleLineComment, TextSpan.Nil, $"// WARNING: {message}");
            return SyntaxFactory.GetNewlineToken(leadingTrivia: commentTrivia.AsEnumerable());
        }

        private static SyntaxBase CreateTodoComment(string message)
        {
            var commentTrivia = new SyntaxTrivia(SyntaxTriviaType.SingleLineComment, TextSpan.Nil, $"// TODO: {message}");
            return SyntaxFactory.GetNewlineToken(leadingTrivia: commentTrivia.AsEnumerable());
        }

        private static void AddSyntaxBlock(IList<SyntaxBase> syntaxes, IEnumerable<SyntaxBase> syntaxesToAdd, bool newLineBetweenItems)
        {
            // force enumeration
            var syntaxesToAddArray = syntaxesToAdd.ToArray();

            for (var i = 0; i < syntaxesToAddArray.Length; i++)
            {
                syntaxes.Add(syntaxesToAddArray[i]);
                if (newLineBetweenItems && i < syntaxesToAddArray.Length - 1)
                {
                    // only add a new line between items, not after the last item
                    syntaxes.Add(SyntaxFactory.NewlineToken);
                }
            }

            if (syntaxesToAddArray.Any())
            {
                // always add a new line after a block
                syntaxes.Add(SyntaxFactory.NewlineToken);
            }
        }

        private static IEnumerable<(string name, JToken value, bool isCopyVariable)> GetVariables(IEnumerable<JProperty> variables)
        {
            var variablesArray = variables.ToArray();
            var nonCopyVariables = variablesArray.Where(x => !StringComparer.OrdinalIgnoreCase.Equals(x.Name, LanguageConstants.CopyLoopIdentifier));
            foreach (var nonCopyVariable in nonCopyVariables)
            {
                yield return (nonCopyVariable.Name, nonCopyVariable.Value, false);
            }

            if (variablesArray.FirstOrDefault(x => StringComparer.OrdinalIgnoreCase.Equals(x.Name, LanguageConstants.CopyLoopIdentifier)) is not { } copy)
            {
                yield break;
            }
            foreach (var copyVariable in TemplateHelpers.AssertArray(copy.Value, "Expected variable copy loops to be an array."))
            {
                if (copyVariable is not JObject variableObject)
                {
                    throw new ConversionFailedException($"Expected a copy object", copyVariable);
                }

                var name = TemplateHelpers.AssertRequiredProperty(variableObject, "name", "The copy object is missing a \"name\" property").ToString();

                yield return (name, variableObject, true);
            }
        }
    }
}
