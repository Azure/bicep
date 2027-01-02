// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using Azure.Deployments.Core.Definitions.Identifiers;
using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Azure.Deployments.Expression.Extensions;
using Bicep.Core;
using Bicep.Core.Artifacts;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.Syntax;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Decompiler.Exceptions;
using Bicep.IO.Abstraction;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler;

internal sealed class ResourceConverter
{
    private readonly TemplateConversionContext context;
    private readonly ExpressionConverter expressionConverter;
    private readonly TypeSchemaConverter typeSchemaConverter;
    private readonly Func<IOUri, JObject, DecompileOptions, ProgramSyntax> parseNestedTemplate;
    private readonly List<ResourceDeclarationSyntax> referencedVaults = [];

    public IEnumerable<ResourceDeclarationSyntax> ReferencedVaults => referencedVaults;

    public ResourceConverter(
        TemplateConversionContext context,
        ExpressionConverter expressionConverter,
        TypeSchemaConverter typeSchemaConverter,
        Func<IOUri, JObject, DecompileOptions, ProgramSyntax> parseNestedTemplate)
    {
        this.context = context;
        this.expressionConverter = expressionConverter;
        this.typeSchemaConverter = typeSchemaConverter;
        this.parseNestedTemplate = parseNestedTemplate;
    }

    public SyntaxBase ParseResource(IEvaluationContext evalContext, ResourceEntry entry, string identifier)
    {
        var resource = entry.Resource;
        var isExtensible = entry.IsExtensible;
        var typeString = entry.Type;
        var apiVersionString = entry.ApiVersion;
        if (apiVersionString is not null && ExpressionsEngine.IsLanguageExpression(apiVersionString))
        {
            // Using variables to define API versions is a common authoring pattern used in JSON.
            // It's not supported in Bicep. Let's try to detect it and fix it where possible.
            apiVersionString = TryEvaluate(evalContext, apiVersionString) switch
            {
                JValue jValue when jValue.IsTextBasedJTokenType() => jValue.ToString(CultureInfo.InvariantCulture),
                _ => apiVersionString,
            };
        }

        if (StringComparer.OrdinalIgnoreCase.Equals(typeString, TemplateWriter.NestedDeploymentResourceType))
        {
            return ParseModule(entry, identifier);
        }

        Token? existingKeyword = null;
        if (TemplateHelpers.GetProperty(resource, "existing") is { } existingProp)
        {
            if (existingProp.Value.Type != JTokenType.Boolean)
            {
                throw new ConversionFailedException("Expected the value of the \"existing\" property to be a boolean.", existingProp);
            }

            if (existingProp.Value.Value<bool>())
            {
                existingKeyword = SyntaxFactory.ExistingKeywordToken;
            }
        }

        // Metadata/description should be first
        var decoratorsAndNewLines = typeSchemaConverter.ProcessMetadataDescription(resource).ToList();

        if (TemplateHelpers.GetProperty(resource, "@options") is { } optionsProp)
        {
            var optionsObj = TemplateHelpers.AssertObject(optionsProp.Value, "Expected \"@options\" to be an object.");
            foreach (var option in optionsObj.Properties().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                var argsArray = TemplateHelpers.AssertArray(option.Value, $"Expected \"@options.{option.Name}\" to be an array.");
                var argSyntaxes = argsArray.Select(expressionConverter.ParseJToken).ToArray();
                decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(option.Name, argSyntaxes));
                decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
            }
        }

        if (TemplateHelpers.GetProperty(resource, LanguageConstants.ResourceMethodPropertyName) is { } methodProp)
        {
            var methodValue = TemplateHelpers.AssertString(methodProp.Value, $"Expected \"{LanguageConstants.ResourceMethodPropertyName}\" to be a string.");
            if (string.Equals(methodValue, LanguageConstants.ResourceMethodPatchValue, StringComparison.OrdinalIgnoreCase))
            {
                decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(LanguageConstants.PatchDecoratorName));
                decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
            }
            else
            {
                throw new ConversionFailedException($"Unsupported resource method '{methodValue}'.", methodProp);
            }
        }

        var (value, resourceCopyDecorators) = ProcessResourceCopy(resource, res =>
        {
            var body = isExtensible
                ? ProcessExtensibleResourceBody(res)
                : ProcessResourceBody(res);

            return ProcessCondition(res, body);
        });

        decoratorsAndNewLines.AddRange(resourceCopyDecorators);

        var fullTypeString = apiVersionString is not null ? $"{typeString}@{apiVersionString}" : typeString;
        if (TemplateHelpers.GetProperty(resource, "extension")?.Value is { } extension &&
            context.AzExtensionAliases.Contains(extension.ToString()) &&
            context.NameResolver.TryLookupName(NameType.Extension, extension.ToString()) is { } alias)
        {
            fullTypeString = $"{alias}:{fullTypeString}";
        }

        return new ResourceDeclarationSyntax(
            decoratorsAndNewLines,
            SyntaxFactory.ResourceKeywordToken,
            SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
            SyntaxFactory.CreateStringLiteral(fullTypeString),
            existingKeyword,
            SyntaxFactory.AssignmentToken,
            [],
            value);
    }

    private JObject ValidateDeployment(JObject resource)
    {
        TemplateHelpers.ValidateProperties(resource, "top-level resource",
            "name", "type", "apiVersion", "location", "properties", "dependsOn", "comments", "metadata",
            "condition", LanguageConstants.CopyLoopIdentifier, "resourceGroup", "subscriptionId", "scope");
        if (TemplateHelpers.GetProperty(resource, "location") is { } location)
        {
            var implicitLocation = context.TargetScope is null ? "[resourceGroup().location]" : "[deployment().location]";
            if (!StringComparer.OrdinalIgnoreCase.Equals(location.Value.ToString(), implicitLocation))
            {
                throw new ConversionFailedException("An explicit deployment location cannot be represented by a Bicep module.", location);
            }
        }

        var nestedProperties = TemplateHelpers.AssertObject(TemplateHelpers.AssertRequiredProperty(resource, "properties", "Missing deployment properties."));
        TemplateHelpers.ValidateProperties(nestedProperties, "deployment",
            "template", "templateLink", "parameters", "mode", "expressionEvaluationOptions");
        if (TemplateHelpers.GetProperty(nestedProperties, "mode") is { } mode &&
            !StringComparer.OrdinalIgnoreCase.Equals(mode.Value.ToString(), "Incremental"))
        {
            throw new ConversionFailedException("Only incremental deployments can be represented by a Bicep module.", mode);
        }
        if (TemplateHelpers.GetProperty(nestedProperties, "expressionEvaluationOptions") is { } options)
        {
            var evaluation = TemplateHelpers.AssertObject(options.Value);
            TemplateHelpers.ValidateProperties(evaluation, "expression evaluation", "scope");
            if (TemplateHelpers.GetProperty(evaluation, "scope") is { } scope &&
                !StringComparer.OrdinalIgnoreCase.Equals(scope.Value.ToString(), "inner") &&
                !StringComparer.OrdinalIgnoreCase.Equals(scope.Value.ToString(), "outer"))
            {
                throw new ConversionFailedException("Expected 'inner' or 'outer' evaluation scope.", scope);
            }
        }
        if (TemplateHelpers.GetProperty(nestedProperties, "templateLink") is { } link)
        {
            var linkObject = TemplateHelpers.AssertObject(link.Value);
            TemplateHelpers.ValidateProperties(linkObject, "template link", "uri", "relativePath", "id");
            if (TemplateHelpers.HasProperty(nestedProperties, "template") ||
                new[] { "uri", "relativePath", "id" }.Count(key => TemplateHelpers.HasProperty(linkObject, key)) > 1)
            {
                throw new ConversionFailedException("A deployment must specify a single template source.", link);
            }
        }
        return nestedProperties;
    }

    private SyntaxBase ParseModule(ResourceEntry entry, string identifier)
    {
        var resource = entry.Resource;
        var nestedProperties = ValidateDeployment(resource);
        var nestedTemplate = TemplateHelpers.GetNestedProperty(nestedProperties, "template");
        if (nestedTemplate is not null)
        {
            if (nestedTemplate is not JObject nestedTemplateObject)
            {
                throw new ConversionFailedException($"Expected template object for {entry.Type} {entry.Name}", nestedTemplate);
            }

            var expressionEvaluationScope = TemplateHelpers.GetNestedProperty(resource, "properties", "expressionEvaluationOptions", "scope")?.ToString();
            var existingParameters = TemplateHelpers.GetNestedProperty(nestedTemplateObject, "parameters");
            var hasNestedParameters = existingParameters is not null && existingParameters.Children().Any();
            var isInnerScope = StringComparer.OrdinalIgnoreCase.Equals(expressionEvaluationScope, "inner") ||
                (expressionEvaluationScope is null && (hasNestedParameters || context.UsesSymbolicNames));

            if (!isInnerScope)
            {
                if (hasNestedParameters && existingParameters is not null)
                {
                    throw new ConversionFailedException($"Outer-scoped nested templates cannot contain parameters", existingParameters);
                }
                if (TemplateHelpers.GetProperty(nestedProperties, "parameters") is { Value: not JObject { Count: 0 } } supplied)
                {
                    throw new ConversionFailedException("Outer-scoped nested templates cannot accept parameters.", supplied);
                }

                var (rewrittenTemplate, parameters) = TemplateHelpers.ConvertNestedTemplateInnerToOuter(nestedTemplateObject);

                if (TemplateHelpers.GetNestedProperty(rewrittenTemplate, "parameters") is not JObject rewrittenParameters)
                {
                    rewrittenParameters = new JObject();
                    rewrittenTemplate["parameters"] = rewrittenParameters;
                }

                foreach (var parameter in parameters.Keys)
                {
                    if (TemplateHelpers.GetNestedProperty(context.Template, "parameters", parameter) is { } parentTemplateParam &&
                        parentTemplateParam.DeepClone() is JObject nestedParam)
                    {
                        rewrittenParameters[parameter] = nestedParam;
                        TemplateHelpers.RemoveNestedProperty(nestedParam, "defaultValue");
                    }
                    else
                    {
                        rewrittenParameters[parameter] = new JObject
                        {
                            ["type"] = parameters[parameter].type,
                        };
                    }
                }

                nestedTemplateObject = rewrittenTemplate;
                nestedProperties["template"] = rewrittenTemplate;
                nestedProperties["parameters"] = new JObject(parameters.Select(x => new JProperty(
                    x.Key,
                    new JObject
                    {
                        ["value"] = ExpressionsEngine.SerializeExpression(x.Value.expression),
                    })));
            }

            // Metadata/description should be first
            var decoratorsAndNewLines = typeSchemaConverter.ProcessMetadataDescription(resource).ToList();

            var (nestedValue, resourceCopyDecorators) = ProcessResourceCopy(resource, x => ProcessCondition(x, ProcessModuleBody(x)));
            decoratorsAndNewLines.AddRange(resourceCopyDecorators);

            var filePath = $"./nested_{identifier}.bicep";
            var nestedModuleUri = context.BicepFileUri.Resolve(filePath);
            for (var i = 1; !context.ReservedFileUris.Add(nestedModuleUri) || context.Workspace.TryGetSourceFile(nestedModuleUri) is not null; i++)
            {
                filePath = $"./nested_{identifier}_{i}.bicep";
                nestedModuleUri = context.BicepFileUri.Resolve(filePath);
            }

            var nestedOptions = context.Options with { AllowMissingParamsAndVars = context.Options.AllowMissingParamsAndVarsInNestedTemplates };
            var nestedProgram = parseNestedTemplate(nestedModuleUri, nestedTemplateObject, nestedOptions);
            var nestedBicepFile = context.SourceFileFactory.CreateBicepFile(nestedModuleUri, nestedProgram.ToString());
            context.Workspace.UpsertSourceFile(nestedBicepFile);

            return new ModuleDeclarationSyntax(
                decoratorsAndNewLines,
                SyntaxFactory.ModuleKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                SyntaxFactory.CreateStringLiteral(filePath),
                SyntaxFactory.AssignmentToken,
                [],
                nestedValue);
        }
        else
        {
            var pathProperty = TemplateHelpers.GetNestedProperty(resource, "properties", "templateLink", "uri")
                            ?? TemplateHelpers.GetNestedProperty(resource, "properties", "templateLink", "relativePath");

            var idProperty = TemplateHelpers.GetNestedProperty(resource, "properties", "templateLink", "id");

            // Metadata/description should be first
            var decoratorsAndNewLines = typeSchemaConverter.ProcessMetadataDescription(resource).ToList();

            var (value, resourceCopyDecorators) = ProcessResourceCopy(resource, x => ProcessCondition(x, ProcessModuleBody(x)));
            decoratorsAndNewLines.AddRange(resourceCopyDecorators);

            // fetch the module templatespec if the id property set else fetch the module path
            SyntaxBase modulePath;
            IOUri? jsonTemplateUri = null;
            if (pathProperty?.Value<string>() is string templatePathString)
            {
                (modulePath, jsonTemplateUri) = GetModuleFilePath(templatePathString);
            }
            else if (idProperty?.Value<string>() is string templateSpecIdString)
            {
                modulePath = GetModuleFromId(templateSpecIdString, resource);
            }
            else
            {
                throw new ConversionFailedException($"Unable to find \"uri\" or \"relativePath\" or \"id\" properties under {resource["name"]}.properties.templateLink for linked template.", resource);
            }

            var module = new ModuleDeclarationSyntax(
                decoratorsAndNewLines,
                SyntaxFactory.ModuleKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                modulePath,
                SyntaxFactory.AssignmentToken,
                [],
                value);

            /*
            * We need to save jsonTemplateUri because it may not necessarily end with .json extension.
            * When decompiling the module, jsonTemplateUri will be used to load the JSON template file.
            */
            if (jsonTemplateUri is not null)
            {
                context.JsonTemplateUrisByModule[module] = jsonTemplateUri;
            }

            return module;
        }
    }

    private const string VaultType = "Microsoft.KeyVault/vaults";

    private SyntaxBase ParseSecretReference(string parameterName, JToken source, LanguageExpression expression)
    {
        var reference = ParseReferenceObject(expression, source);
        if (!reference.Remove("keyVault", out var vault) ||
            !reference.Remove("secretName", out var secretName) ||
            ParseReferenceObject(vault, source) is not { Count: 1 } vaultProperties ||
            vaultProperties.GetValueOrDefault("id") is not FunctionExpression { Properties.Length: 0 } resourceId ||
            !(resourceId.IsNamed("resourceId") && resourceId.Parameters.Length == 2 ||
              resourceId.IsNamed("extensionResourceId") && resourceId.Parameters.Length == 3) ||
            !StringComparer.OrdinalIgnoreCase.Equals(ExpressionHelpers.TryGetStringValue(resourceId.Parameters[^2]), VaultType))
        {
            throw new ConversionFailedException($"Failed to convert parameter \"{parameterName}\": unsupported Key Vault secret reference.", source);
        }

        reference.Remove("secretVersion", out var version);
        if (reference.Count > 0)
        {
            throw new ConversionFailedException($"Unrecognized secret reference property '{reference.Keys.First()}'.", source);
        }

        var receiver = ResolveOrCreateVault(resourceId, source);
        var arguments = new List<SyntaxBase> { expressionConverter.ParseLanguageExpression(secretName) };
        if (version is not null)
        {
            arguments.Add(expressionConverter.ParseLanguageExpression(version));
        }
        return SyntaxFactory.CreateInstanceFunctionCall(receiver, "getSecret", [.. arguments]);
    }

    private SyntaxBase ResolveOrCreateVault(FunctionExpression resourceId, JToken source)
    {
        if (context.References.Resolve(resourceId, source) is { } declared)
        {
            return expressionConverter.CreateResourceReferenceSyntax(declared.name, declared.index);
        }
        if (context.UsesSymbolicNames || context.NameResolver is ScopedNamingResolver)
        {
            throw new ConversionFailedException("Unable to resolve the Key Vault reference. Declare a vault with the matching name and scope.", source);
        }

        // Classic templates omit existing resources. Reintroduce the vault so getSecret has a receiver.
        var name = resourceId.Parameters[^1];
        var properties = new List<ObjectPropertySyntax> { SyntaxFactory.CreateObjectProperty("name", expressionConverter.ParseLanguageExpression(name)) };
        LanguageExpression? vaultScope = null;
        if (resourceId.IsNamed("extensionResourceId"))
        {
            if (resourceId.Parameters[0] is not FunctionExpression { Properties.Length: 0, Parameters: [var format, var subscription, var group] } scope ||
                !scope.IsNamed("format") || !StringComparer.OrdinalIgnoreCase.Equals(ExpressionHelpers.TryGetStringValue(format), "/subscriptions/{0}/resourceGroups/{1}"))
            {
                throw new ConversionFailedException("Expected a resource group scope for the referenced Key Vault.", source);
            }
            vaultScope = scope;
            var groupSyntax = expressionConverter.ParseLanguageExpression(group);
            var groupScope = subscription is FunctionExpression { Parameters.Length: 0, Properties: [var property] } current &&
                current.IsNamed("subscription") && ExpressionHelpers.TryGetStringValue(property) == "subscriptionId"
                ? expressionConverter.CreateAzFunctionCall("resourceGroup", groupSyntax)
                : expressionConverter.CreateAzFunctionCall("resourceGroup", expressionConverter.ParseLanguageExpression(subscription), groupSyntax);
            properties.Add(SyntaxFactory.CreateObjectProperty("scope", groupScope));
        }
        var identifier = context.NameResolver.TryRequestResourceName($"vault{referencedVaults.Count}", VaultType, null)
            ?? throw new ConversionFailedException("Unable to name the referenced Key Vault.", source);
        context.References.Register(identifier, VaultType, name, vaultScope, collection: false);
        referencedVaults.Add(new ResourceDeclarationSyntax(
            [], SyntaxFactory.ResourceKeywordToken, SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
            SyntaxFactory.CreateStringLiteral($"{VaultType}@2022-07-01"), SyntaxFactory.ExistingKeywordToken,
            SyntaxFactory.AssignmentToken, [], SyntaxFactory.CreateObject(properties)));
        return SyntaxFactory.CreateVariableAccess(identifier);
    }

    private ObjectSyntax ParseModuleArguments(JObject arguments, ArraySyntax? dependsOn)
    {
        var expressionConverter = new ExpressionConverter(context, dependencies: GetDependencies(dependsOn));
        var paramProperties = new List<ObjectPropertySyntax>();
        foreach (var param in arguments.Properties())
        {
            if (param.Value is JValue { Type: JTokenType.String } paramValueStr &&
                ExpressionsEngine.IsLanguageExpression(paramValueStr.ToString()) &&
                TryParseArgument(ExpressionHelpers.ParseExpression(paramValueStr.ToString()), param) is { } argument)
            {
                paramProperties.Add(SyntaxFactory.CreateObjectProperty(param.Name, argument));
                continue;
            }

            var paramObj = ExpectObject(param.Value);
            TemplateHelpers.ValidateProperties(paramObj, "module argument", "value", "copy", "reference");
            if (paramObj.Count > 1)
            {
                throw new ConversionFailedException($"Conflicting values for module argument '{param.Name}'.", paramObj);
            }
            if (TemplateHelpers.GetProperty(paramObj, "reference")?.Value is { } referenceValue)
            {
                var reference = ConvertReferenceObject(TemplateHelpers.AssertObject(referenceValue));
                paramProperties.Add(SyntaxFactory.CreateObjectProperty(param.Name, ParseSecretReference(param.Name, referenceValue, reference)));
                continue;
            }

            if (TemplateHelpers.GetProperty(paramObj, "copy") is { } copy)
            {
                if (copy.Value is not JArray { Count: 1 } entries || entries[0] is not JObject entry ||
                    !StringComparer.OrdinalIgnoreCase.Equals(TemplateHelpers.GetProperty(entry, "name")?.Value.ToString(), "value"))
                {
                    throw new ConversionFailedException("A module argument copy must contain exactly one entry named 'value'.", copy);
                }
                TemplateHelpers.ValidateProperties(entry, "module argument copy", "name", "count", "input");
            }

            var parsedParamObj = expressionConverter.ParseJObject(paramObj);
            var valueProp = parsedParamObj.TryGetPropertyByName("value", StringComparison.OrdinalIgnoreCase)
                ?? throw new ConversionFailedException($"Failed to convert parameter \"{param.Name}\": missing \"value\" property.", paramObj);
            paramProperties.Add(SyntaxFactory.CreateObjectProperty(param.Name, valueProp.Value));
        }
        return SyntaxFactory.CreateObject(paramProperties);
    }

    private ObjectSyntax ProcessModuleBody(JObject resource)
    {
        var properties = new List<ObjectPropertySyntax>();
        if (TemplateHelpers.GetProperty(resource, "name") is { } nameProperty)
        {
            properties.Add(SyntaxFactory.CreateObjectProperty("name", expressionConverter.ParseJToken(nameProperty.Value)));
        }

        var scope = TryGetScope(resource, isModule: true);
        if (scope is not null)
        {
            properties.Add(SyntaxFactory.CreateObjectProperty("scope", scope));
        }

        var dependsOn = ProcessDependsOn(resource);
        if (TemplateHelpers.GetNestedProperty(resource, "properties", "parameters") is { } parameters)
        {
            properties.Add(SyntaxFactory.CreateObjectProperty("params", ParseModuleArguments(TemplateHelpers.AssertObject(parameters), dependsOn)));
        }
        else if (TemplateHelpers.GetNestedProperty(resource, "properties", "templateLink") is not null)
        {
            // A linked template may require parameters that we cannot inspect here.
            properties.Add(SyntaxFactory.CreateObjectProperty("params", SyntaxFactory.CreateObject([])));
        }

        if (dependsOn != null)
        {
            properties.Add(SyntaxFactory.CreateObjectProperty("dependsOn", dependsOn));
        }

        return SyntaxFactory.CreateObject(properties);
    }

    private ObjectSyntax ProcessExtensibleResourceBody(JObject resource)
    {
        var allowedExtensibleResourceProps = new HashSet<string>(new[]
        {
            "type",
            "apiVersion",
            "import",
            "extension",
            "properties",
            "dependsOn",
            "condition",
            LanguageConstants.CopyLoopIdentifier,
            "existing",
            "@options",
            LanguageConstants.ResourceMethodPropertyName,
            "metadata",
            "comments",
        }, StringComparer.OrdinalIgnoreCase);

        foreach (var prop in resource.Properties())
        {
            if (!allowedExtensibleResourceProps.Contains(prop.Name))
            {
                throw new ConversionFailedException($"Unrecognized top-level resource property '{prop.Name}'", prop);
            }
        }

        var topLevelProperties = new List<ObjectPropertySyntax>();
        if (TemplateHelpers.GetProperty(resource, "properties") is { } propsProp)
        {
            var propsObj = TemplateHelpers.AssertObject(propsProp.Value, "Expected \"properties\" to be an object.");
            var parsedProps = expressionConverter.ParseJObject(propsObj);
            topLevelProperties.AddRange(parsedProps.Properties);
        }

        var dependsOn = ProcessDependsOn(resource);
        if (dependsOn != null)
        {
            topLevelProperties.Add(SyntaxFactory.CreateObjectProperty("dependsOn", dependsOn));
        }

        return SyntaxFactory.CreateObject(topLevelProperties);
    }

    private ObjectSyntax ProcessResourceBody(JObject resource)
    {
        var expectedResourceProps = new HashSet<string>(new[]
        {
            "name",
            "type",
            "apiVersion",
            "sku",
            "kind",
            "managedBy",
            "managedByExtended",
            "location",
            "extendedLocation",
            "zones",
            "plan",
            "eTag",
            "tags",
            "scale",
            "identity",
            "properties",
            "dependsOn",
            "comments",
            "scope",
            "metadata",
        }, StringComparer.OrdinalIgnoreCase);

        var resourcePropsToOmit = new HashSet<string>(new[]
        {
            "condition",
            LanguageConstants.CopyLoopIdentifier,
            "existing",
            "import",
            "extension",
            "@options",
            LanguageConstants.ResourceMethodPropertyName,
            "type",
            "apiVersion",
            "dependsOn",
            "comments",
            "scope",
            "subscriptionId",
            "resourceGroup",
            "metadata",
        }, StringComparer.OrdinalIgnoreCase);

        var topLevelProperties = new List<ObjectPropertySyntax>();
        var scope = TryGetScope(resource, isModule: false);
        var dependsOn = ProcessDependsOn(resource, scope);
        var bodyConverter = new ExpressionConverter(context, dependencies: GetDependencies(dependsOn));
        if (scope is not null)
        {
            topLevelProperties.Add(SyntaxFactory.CreateObjectProperty("scope", scope));
        }

        foreach (var prop in resource.Properties())
        {
            if (resourcePropsToOmit.Contains(prop.Name))
            {
                continue;
            }

            if (!expectedResourceProps.Contains(prop.Name))
            {
                throw new ConversionFailedException($"Unrecognized top-level resource property '{prop.Name}'", prop);
            }

            var valueSyntax = bodyConverter.TryParseJToken(prop.Value);
            if (valueSyntax == null)
            {
                throw new ConversionFailedException($"Parsing failed for property value {prop.Value}", prop.Value);
            }

            topLevelProperties.Add(SyntaxFactory.CreateObjectProperty(prop.Name, valueSyntax));
        }

        if (dependsOn != null)
        {
            topLevelProperties.Add(SyntaxFactory.CreateObjectProperty("dependsOn", dependsOn));
        }

        return SyntaxFactory.CreateObject(topLevelProperties);
    }

    private (SyntaxBase moduleFilePathStringLiteral, IOUri? jsonTemplateUri) GetModuleFilePath(string templateLink)
    {
        StringSyntax createFakeModulePath(string templateLinkExpression)
            => SyntaxFactory.CreateStringLiteralWithComment("?", $"TODO: replace with correct path to {templateLinkExpression}");

        var templateLinkExpression = InlineVariables(ExpressionHelpers.ParseExpression(templateLink));

        var nestedRelativePath = ExpressionHelpers.TryGetLocalFilePathForTemplateLink(templateLinkExpression);
        if (nestedRelativePath is null)
        {
            // return the original expression so that the author can fix it up rather than failing
            return (createFakeModulePath(templateLink), null);
        }

        try
        {
            var nestedUri = context.BicepFileUri.Resolve(nestedRelativePath);
            return (SyntaxFactory.CreateStringLiteral(nestedRelativePath), nestedUri);
        }
        catch (IOException)
        {
            // return the original expression so that the author can fix it up rather than failing
            return (createFakeModulePath(templateLink), null);
        }
    }

    /// <summary>
    /// Used to generate the module's templateSpec format from the id parameter.
    /// </summary>
    private static SyntaxBase GetModuleFromId(string templateID, JObject resource)
    {
        // eg for modules templateSpec - ts:<subscription-ID>/<resource-group-name>/<Template-spec-name>:<version>
        if (!ResourceGroupLevelResourceId.TryParse(templateID, out var id))
        {
            throw new ConversionFailedException($"Unable to interpret \"{templateID}\" as a valid template spec resource id under property {resource["name"]}.properties.templateLink.id", resource);
        }
        var templateSpec = $"{ArtifactSchemes.TemplateSpecs}:{id.SubscriptionId}/{id.ResourceGroup}/{id.NameHierarchy.First()}:{id.NameHierarchy.Last()}";
        return SyntaxFactory.CreateStringLiteral(templateSpec);
    }

    private LanguageExpression InlineVariablesRecursive(LanguageExpression original)
    {
        if (original is not FunctionExpression functionExpression)
        {
            return original;
        }

        if (functionExpression.Function == "variables" && functionExpression.Parameters.Length == 1 && functionExpression.Parameters[0] is JTokenExpression variableNameExpression)
        {
            var variableVal = context.Template["variables"]?[variableNameExpression.Value.ToString()];
            if (variableVal == null)
            {
                throw new ArgumentException($"Unable to resolve variable {variableNameExpression.Value}");
            }

            if (variableVal.Type == JTokenType.String && variableVal.ToObject<string>() is string stringValue)
            {
                var variableExpression = ExpressionHelpers.ParseExpression(stringValue);
                return InlineVariablesRecursive(variableExpression);
            }
        }

        var inlinedParameters = functionExpression.Parameters.Select(InlineVariablesRecursive);

        return new FunctionExpression(
            functionExpression.Function,
            [.. inlinedParameters],
            functionExpression.Properties);
    }

    private LanguageExpression InlineVariables(LanguageExpression original)
        => ExpressionHelpers.FlattenStringOperations(InlineVariablesRecursive(original));

    private (SyntaxBase body, IEnumerable<SyntaxBase> decorators) ProcessResourceCopy(JObject resource, Func<JObject, SyntaxBase> resourceBodyFunc)
    {
        if (TemplateHelpers.GetProperty(resource, LanguageConstants.CopyLoopIdentifier) is not { } copy)
        {
            return (resourceBodyFunc(resource), Enumerable.Empty<SyntaxBase>());
        }

        var copyProperty = TemplateHelpers.AssertObject(copy.Value);
        TemplateHelpers.ValidateProperties(copyProperty, "resource copy", "name", "count", "mode", "batchSize");
        var name = TemplateHelpers.AssertRequiredProperty(copyProperty, "name", "The copy object is missing a \"name\" property").ToString();
        var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property");

        var indexIdentifier = context.GetCopyLoopIndexName(TemplateConversionContext.ResourceCopyLoopIndexVar, resource);

        var bodySyntax = expressionConverter.ProcessCopySyntax(resource, indexIdentifier, resourceBodyFunc, count, name);

        var decoratorAndNewLines = new List<SyntaxBase>();

        if (IsSerialMode(TemplateHelpers.GetProperty(copyProperty, "mode")?.Value, resource))
        {
            var batchSize = ParseBatchSize(TemplateHelpers.GetProperty(copyProperty, "batchSize")?.Value, resource);
            decoratorAndNewLines.Add(typeSchemaConverter.CreateDecorator("batchSize", batchSize));
            decoratorAndNewLines.Add(SyntaxFactory.NewlineToken);
        }

        return (bodySyntax, decoratorAndNewLines);
    }

    private static ExpressionSyntax ParseBatchSize(JToken? batchSize, JObject resource)
    {
        if (batchSize is null)
        {
            // default batch size is 1
            return SyntaxFactory.CreateIntegerLiteral(1);
        }

        if (batchSize is not JValue value || batchSize.Type != JTokenType.Integer)
        {
            throw new ConversionFailedException("Expected the value of the \"batchSize\" property to be an integer.", resource);
        }

        return ExpressionConverter.ParseIntegerJToken(value);
    }

    private static bool IsSerialMode(JToken? mode, JObject resource)
    {
        const string Serial = "serial";
        const string Parallel = "parallel";

        if (mode is null)
        {
            // default mode is parallel
            return false;
        }

        if (mode.Type != JTokenType.String)
        {
            throw new ConversionFailedException("Expected the value of the \"mode\" property in a property copy object to be a string.", resource);
        }

        var value = mode.ToString();

        if (string.Equals(value, Serial, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(value, Parallel, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new ConversionFailedException($"Expected the value of the \"mode\" property to be either \"{Serial}\" or \"{Parallel}\", but the provided value was \"{value}\".", resource);
    }

    private SyntaxBase ProcessCondition(JObject resource, SyntaxBase body)
    {
        if (TemplateHelpers.GetProperty(resource, "condition") is not { } conditionProperty)
        {
            return body;
        }

        var conditionExpression = expressionConverter.ParseJToken(conditionProperty.Value);
        if (conditionExpression is not ParenthesizedExpressionSyntax)
        {
            conditionExpression = new ParenthesizedExpressionSyntax(
                SyntaxFactory.LeftParenToken,
                conditionExpression,
                SyntaxFactory.RightParenToken);
        }

        return new IfConditionSyntax(
            SyntaxFactory.IfKeywordToken,
            conditionExpression,
            body);
    }

    private IEnumerable<string> GetDependencies(ArraySyntax? dependsOn)
    {
        if (dependsOn is null)
        {
            yield break;
        }

        var visited = new HashSet<string>();
        var pending = new Queue<ArraySyntax>();
        pending.Enqueue(dependsOn);
        while (pending.TryDequeue(out var dependencies))
        {
            foreach (var item in dependencies.Items)
            {
                if (item.Value is not VariableAccessSyntax access || !visited.Add(access.Name.IdentifierName))
                {
                    continue;
                }

                var name = access.Name.IdentifierName;
                // A skipped intermediary cannot guarantee ordering, nor can an empty collection.
                if (!context.Resources.TryGetValue(name, out var entry) || context.ResourceConditions.ContainsKey(name) ||
                    TemplateHelpers.HasProperty(entry.Resource, "copy") || TemplateHelpers.HasProperty(entry.Resource, "existing"))
                {
                    if (dependencies == dependsOn)
                    {
                        yield return name;
                    }
                    continue;
                }

                yield return name;
                if (ProcessDependsOn(entry.Resource) is { } next)
                {
                    pending.Enqueue(next);
                }
            }
        }
    }

    private ArraySyntax? ProcessDependsOn(JObject resource, SyntaxBase? scope = null)
    {
        if (TemplateHelpers.GetProperty(resource, "dependsOn") is not { } dependsOnProp)
        {
            return null;
        }

        if (dependsOnProp.Value is not JArray dependsOn)
        {
            throw new ConversionFailedException($"Parsing failed for dependsOn - expected an array", resource);
        }

        var syntaxItems = new List<SyntaxBase>();
        foreach (var entry in dependsOn)
        {
            var entryString = entry.Value<string>();
            if (entryString == null)
            {
                throw new ConversionFailedException($"Parsing failed for dependsOn - expected a string value", entry);
            }

            var entryExpression = ExpressionHelpers.ParseExpression(entryString);

            SyntaxBase syntaxEntry;
            if (context.TryLookupSymbolicResource(entryExpression) is { } symbolicRef)
            {
                syntaxEntry = expressionConverter.CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
            }
            else if (context.References.LookupCopyLoop(entryString) is { } resourceRef)
            {
                syntaxEntry = new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(resourceRef));
            }
            else
            {
                syntaxEntry = ResolveResourceReference(entryExpression, entry, "dependency", templateReference: !context.UsesSymbolicNames);
            }

            // The scope already emits a dependency on this exact item, not on the whole collection.
            if (scope is ArrayAccessSyntax && syntaxEntry is ArrayAccessSyntax && scope.ToString() == syntaxEntry.ToString())
            {
                continue;
            }
            syntaxItems.Add(syntaxEntry);
        }

        return syntaxItems.Count == 0 && dependsOn.Count > 0 ? null : SyntaxFactory.CreateArray(syntaxItems);
    }

    private SyntaxBase ResolveResourceReference(LanguageExpression expression, JToken source, string kind, IEnumerable<string>? dependencies = null, bool templateReference = false)
    {
        var normalized = NormalizeDependency(expression);
        if (context.References.Resolve(normalized, source, dependencies, templateReference) is { } reference)
        {
            return expressionConverter.CreateResourceReferenceSyntax(reference.name, reference.index);
        }
        throw new ConversionFailedException($"Unable to resolve {kind} '{source}'. Specify a resource declared in this template with a matching name and scope.", source);
    }

    private LanguageExpression NormalizeDependency(LanguageExpression expression)
    {
        if (expression is not FunctionExpression { Properties.Length: 0 } function)
        {
            return expression;
        }

        // Only strip a scope that is the current deployment scope, never an explicit subscription or parent.
        if ((context.TargetScope == "tenant" && function.IsNamed("tenantResourceId")) ||
            (context.TargetScope == "subscription" && function.IsNamed("subscriptionResourceId") &&
                function.Parameters.Length >= 2 && ExpressionHelpers.TryGetStringValue(function.Parameters[0])?.Contains('/') == true))
        {
            return new FunctionExpression("resourceId", function.Parameters, []);
        }
        if (context.TargetScope == "managementGroup" && function.IsNamed("extensionResourceId") &&
            function.Parameters.FirstOrDefault() is FunctionExpression { Parameters.Length: 0, Properties: [var property] } parent &&
            parent.IsNamed("managementGroup") && ExpressionHelpers.TryGetStringValue(property) == "id")
        {
            return new FunctionExpression("resourceId", function.Parameters[1..], []);
        }
        return expression;
    }

    private SyntaxBase? TryGetSubscriptionOrResourceGroupScope(JObject resource)
    {
        var subscriptionId = TemplateHelpers.GetProperty(resource, "subscriptionId");
        var resourceGroup = TemplateHelpers.GetProperty(resource, "resourceGroup");

        return (subscriptionId, resourceGroup) switch
        {
            (JProperty subId, JProperty rgName) => expressionConverter.CreateAzFunctionCall("resourceGroup", expressionConverter.ParseJToken(subId.Value), expressionConverter.ParseJToken(rgName.Value)),
            (null, JProperty rgName) => expressionConverter.CreateAzFunctionCall("resourceGroup", expressionConverter.ParseJToken(rgName.Value)),
            (JProperty subId, null) => expressionConverter.CreateAzFunctionCall("subscription", expressionConverter.ParseJToken(subId.Value)),
            _ => null,
        };
    }

    private SyntaxBase? TryGetScope(JObject resource, bool isModule)
    {
        if (TemplateHelpers.GetProperty(resource, "scope") is not JProperty scopeProperty)
        {
            return TryGetSubscriptionOrResourceGroupScope(resource);
        }

        if (TemplateHelpers.GetProperty(resource, "subscriptionId") is not null ||
            TemplateHelpers.GetProperty(resource, "resourceGroup") is not null)
        {
            throw new ConversionFailedException("Cannot specify \"scope\" together with \"subscriptionId\" or \"resourceGroup\".", scopeProperty);
        }

        var scopeExpression = ExpressionHelpers.ParseExpression(TemplateHelpers.AssertString(scopeProperty.Value));
        if (ExpressionHelpers.TryGetStringValue(scopeExpression) == "/")
        {
            return expressionConverter.CreateAzFunctionCall("tenant");
        }

        if (isModule)
        {
            if (ExpressionHelpers.TryGetResourceNormalizedForm(scopeExpression) is { } normalized &&
                StringComparer.OrdinalIgnoreCase.Equals(normalized.typeString, "Microsoft.Management/managementGroups"))
            {
                return expressionConverter.CreateAzFunctionCall("managementGroup", expressionConverter.ParseLanguageExpression(normalized.nameExpression));
            }
            throw new ConversionFailedException("Unsupported deployment scope.", scopeProperty);
        }

        if (context.TryLookupSymbolicResource(scopeExpression) is { } symbolicRef)
        {
            return expressionConverter.CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
        }

        var dependencies = TemplateHelpers.GetProperty(resource, "dependsOn")?.Value as JArray;
        return ResolveResourceReference(scopeExpression, scopeProperty.Value, "resource scope",
            dependencies?.Select(entry => context.TryLookupSymbolicResource(ExpressionHelpers.ParseExpression(entry.ToString()))?.bicepName).OfType<string>());
    }

    private SyntaxBase? TryParseArgument(LanguageExpression expression, JProperty param)
    {
        if (expression is not FunctionExpression { Properties.Length: 0 } fn)
        {
            return null;
        }
        if (fn.IsNamed("createObject") && fn.Parameters is [var key, var value])
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(ExpressionHelpers.TryGetStringValue(key), "value"))
            {
                return expressionConverter.ParseLanguageExpression(value);
            }
            if (StringComparer.OrdinalIgnoreCase.Equals(ExpressionHelpers.TryGetStringValue(key), "reference"))
            {
                return ParseSecretReference(param.Name, param, value);
            }
        }
        if (fn.IsNamed("if") && fn.Parameters is [var condition, var yes, var no] &&
            TryParseArgument(yes, param) is { } trueBranch &&
            TryParseArgument(no, param) is { } falseBranch)
        {
            // Parentheses between getSecret() and its module argument prevent secure argument validation.
            return new TernaryOperationSyntax(expressionConverter.ParseLanguageExpression(condition), [], SyntaxFactory.QuestionToken,
                trueBranch, [], SyntaxFactory.ColonToken, falseBranch);
        }
        return null;
    }

    // Conditional arguments already use createObject(). Give literal references the same shape.
    private static FunctionExpression ConvertReferenceObject(JObject obj)
    {
        var arguments = new List<LanguageExpression>();
        foreach (var property in obj.Properties())
        {
            arguments.Add(new JTokenExpression(property.Name));
            arguments.Add(StringComparer.OrdinalIgnoreCase.Equals(property.Name, "keyVault")
                ? ConvertReferenceObject(TemplateHelpers.AssertObject(property.Value))
                : ExpressionHelpers.ParseExpression(TemplateHelpers.AssertString(property.Value)));
        }
        return new FunctionExpression("createObject", [.. arguments], []);
    }

    private static Dictionary<string, LanguageExpression> ParseReferenceObject(LanguageExpression expression, JToken source)
    {
        var result = new Dictionary<string, LanguageExpression>(StringComparer.OrdinalIgnoreCase);
        if (expression is not FunctionExpression { Properties.Length: 0 } fn || !fn.IsNamed("createObject") || fn.Parameters.Length % 2 != 0)
        {
            throw new ConversionFailedException("Expected a Key Vault reference object.", source);
        }
        foreach (var pair in fn.Parameters.Chunk(2))
        {
            if (ExpressionHelpers.TryGetStringValue(pair[0]) is not { } key || !result.TryAdd(key, pair[1]))
            {
                throw new ConversionFailedException("Expected unique literal Key Vault reference keys.", source);
            }
        }
        return result;
    }

    private static JObject ExpectObject(JToken jToken)
    {
        if (jToken is JObject jObject)
        {
            return jObject;
        }
        else if (jToken is JValue jValue && jValue.Type == JTokenType.String && (jValue.Value as string ?? string.Empty).StartsWith('['))
        {
            throw new ConversionFailedException($"Expected to find an object, but found an expression. This is not currently supported by the decompiler.", jValue);
        }

        throw new ConversionFailedException($"Expected to find an object, but found: {jToken}", jToken);
    }

    private static JToken? TryEvaluate(IEvaluationContext evalContext, string expression)
    {
        try
        {
            return ExpressionsEngine.ParseLanguageExpression(expression).EvaluateExpression(evalContext);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
