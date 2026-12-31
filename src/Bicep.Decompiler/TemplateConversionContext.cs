// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using Azure.Deployments.Expression.Expressions;
using Bicep.Core;
using Bicep.Core.Emit;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Decompiler.ArmHelpers;
using Bicep.IO.Abstraction;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler;

internal readonly record struct ResourceEntry(string? SymbolicName, JObject Resource)
{
    public bool InheritedCopy { get; init; }

    public string? CopyName => InheritedCopy ? null : TemplateHelpers.GetNestedProperty(Resource, LanguageConstants.CopyLoopIdentifier, "name")?.ToString();
}

internal sealed class TemplateConversionContext
{
    public const string ResourceCopyLoopIndexVar = "i";
    public const string PropertyCopyLoopIndexVar = "j";

    private bool allowResourceReferences = true;

    public bool AllowPropertyLoops { get; private set; } = true;

    public TemplateConversionContext(
        ISourceFileFactory sourceFileFactory,
        ActiveSourceFileSet workspace,
        IOUri bicepFileUri,
        JObject template,
        Dictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule,
        HashSet<IOUri> reservedFileUris,
        DecompileOptions options)
    {
        SourceFileFactory = sourceFileFactory;
        Workspace = workspace;
        BicepFileUri = bicepFileUri;
        Template = template;
        JsonTemplateUrisByModule = jsonTemplateUrisByModule;
        ReservedFileUris = reservedFileUris;
        ReservedFileUris.Add(bicepFileUri);
        Options = options;
        NameResolver = new UniqueNamingResolver();
    }

    public ISourceFileFactory SourceFileFactory { get; }
    public ActiveSourceFileSet Workspace { get; }
    public IOUri BicepFileUri { get; }
    public JObject Template { get; }
    public bool UsesSymbolicNames => TemplateHelpers.GetProperty(Template, "resources")?.Value is JObject;
    public HashSet<string> LocalVaultIdentifiers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? TargetScope { get; set; }
    public Dictionary<ModuleDeclarationSyntax, IOUri> JsonTemplateUrisByModule { get; }
    public HashSet<IOUri> ReservedFileUris { get; }
    public DecompileOptions Options { get; }
    public INamingResolver NameResolver { get; private set; }
    public HashSet<string> ModuleIdentifiers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, LanguageExpression> ResourceConditions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExtensibleResourceIdentifiers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> AzExtensionAliases { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (JObject? TypeSchema, string? Description)> ExportedVariablesByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<NameType, Dictionary<string, (string? WildcardAlias, string SymbolName)>> ImportedSymbolAliases { get; } = new();

    public bool IsExtensibleResource(JObject resource)
    {
        var alias = (TemplateHelpers.GetProperty(resource, "import") ?? TemplateHelpers.GetProperty(resource, "extension"))?.Value.ToString();
        return alias is not null && !AzExtensionAliases.Contains(alias);
    }

    public (string? WildcardAlias, string SymbolName)? TryLookupSymbol(NameType nameType, string name)
    {
        if (ImportedSymbolAliases.TryGetValue(nameType, out var aliases) && aliases.TryGetValue(name, out var imported))
        {
            return imported;
        }

        return NameResolver.TryLookupName(nameType, name) is { } localName
            ? (null, localName)
            : null;
    }

    public bool IsSymbolShadowed(string name)
        => TryLookupSymbol(NameType.Type, name) is { WildcardAlias: null } ||
            TryLookupSymbol(NameType.Parameter, name) is { WildcardAlias: null } ||
            TryLookupSymbol(NameType.Variable, name) is { WildcardAlias: null } ||
            TryLookupSymbol(NameType.Function, name) is { WildcardAlias: null } ||
            TryLookupSymbol(NameType.Extension, name) is { WildcardAlias: null } ||
            NameResolver.TryLookupSymbolicName(name) is not null;

    public string LookupResourceIdentifier(string? symbolicName, string typeString, string? nameString)
    {
        var identifier = symbolicName is not null
            ? NameResolver.TryLookupSymbolicName(symbolicName)
            : nameString is not null
                ? NameResolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(nameString))
                : null;

        return identifier ?? throw new ArgumentException(symbolicName is not null
            ? $"Unable to find resource {symbolicName}"
            : nameString is not null
                ? $"Unable to find resource {typeString} {nameString}"
                : $"Unable to find resource {typeString}");
    }

    public (string bicepName, LanguageExpression? indexExpression)? TryLookupSymbolicResource(LanguageExpression expression)
    {
        if (!allowResourceReferences || !UsesSymbolicNames)
        {
            return null;
        }

        var flattened = ExpressionHelpers.FlattenStringOperations(expression);

        if (flattened is JTokenExpression { Value.Type: JTokenType.String } stringToken)
        {
            var str = stringToken.Value.ToString();
            if (NameResolver.TryLookupSymbolicName(str) is { } directName)
            {
                return (directName, null);
            }

            if (str.EndsWith(']') && str.IndexOf('[') is int openBracketIndex and > 0)
            {
                var symName = str[..openBracketIndex];
                var indexStr = str[(openBracketIndex + 1)..^1];
                if (long.TryParse(indexStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var indexVal) &&
                    NameResolver.TryLookupSymbolicName(symName) is { } indexedName)
                {
                    return (indexedName, new JTokenExpression(indexVal));
                }
            }
        }
        else if (flattened is FunctionExpression concatExpr &&
            concatExpr.IsNamed("concat") &&
            concatExpr.Parameters.Length == 3 &&
            ExpressionHelpers.TryGetStringValue(concatExpr.Parameters[0]) is { } prefix &&
            prefix.EndsWith('[') &&
            ExpressionHelpers.TryGetStringValue(concatExpr.Parameters[2]) == "]")
        {
            var symName = prefix[..^1];
            if (NameResolver.TryLookupSymbolicName(symName) is { } indexedName)
            {
                return (indexedName, concatExpr.Parameters[1]);
            }
        }

        return null;
    }

    public string? TryLookupResource(LanguageExpression expression)
    {
        if (!allowResourceReferences)
        {
            return null;
        }

        var normalizedForm = ExpressionHelpers.TryGetResourceNormalizedForm(expression);
        if (normalizedForm is null)
        {
            // try to look it up without the type string, using the expression as-is as the name
            // it's fairly common to refer to another resource by name only
            return NameResolver.TryLookupResourceName(null, expression);
        }

        return NameResolver.TryLookupResourceName(normalizedForm.Value.typeString, normalizedForm.Value.nameExpression);
    }

    public T PerformScopedAction<T>(Func<T> action, IEnumerable<string> scopeVariables, IEnumerable<string> scopeParameters)
    {
        var prevNameResolver = NameResolver;
        try
        {
            NameResolver = new ScopedNamingResolver(prevNameResolver, scopeVariables, scopeParameters);
            return action();
        }
        finally
        {
            NameResolver = prevNameResolver;
        }
    }

    public T WithoutResourceReferences<T>(Func<T> action)
    {
        var prev = allowResourceReferences;
        try
        {
            allowResourceReferences = false;
            return action();
        }
        finally
        {
            allowResourceReferences = prev;
        }
    }

    /// <summary>
    /// Bicep only permits property for-expressions in resource and module bodies, and does not permit nesting them.
    /// Use this for all other positions, so that property copy loops are converted to map() calls instead.
    /// </summary>
    public T WithoutPropertyLoops<T>(Func<T> action)
    {
        var prev = AllowPropertyLoops;
        try
        {
            AllowPropertyLoops = false;
            return action();
        }
        finally
        {
            AllowPropertyLoops = prev;
        }
    }

    public string GetCopyLoopIndexName(string baseName, JToken input)
    {
        // a lambda parameter with the same name would hide the loop index inside the lambda body
        var lambdaParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        JTokenHelpers.VisitExpressions(input, expression =>
        {
            if (ExpressionHelpers.TryGetNamedFunction(expression, "lambda") is { } lambda)
            {
                lambdaParameters.UnionWith(lambda.Parameters.SkipLast(1).Select(ExpressionHelpers.TryGetStringValue).OfType<string>());
            }
        });

        var name = baseName;
        for (var i = 2; IsSymbolShadowed(name) || NameResolver.IsResourceIdentifier(name) || lambdaParameters.Contains(name); i++)
        {
            name = $"{baseName}{i}";
        }

        return name;
    }

    public static string GetBicepFunctionName(string @namespace, string name)
    {
        if (@namespace == EmitConstants.UserDefinedFunctionsNamespace)
        {
            // although we don't want to encourage decompilation of Bicep-generated templates, it doesn't
            // hurt to special-case Bicep-emitted output, where we use the namespace '__bicep'.
            return name;
        }

        return $"{@namespace}_{name}";
    }

    public static string? GetExtensionProviderName(JObject extObj, bool isExtensionsBlock)
        => (isExtensionsBlock
            ? TemplateHelpers.GetProperty(extObj, "name")
            : TemplateHelpers.GetProperty(extObj, "provider"))?.Value.ToString();
}
