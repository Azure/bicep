// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Bicep.Decompiler.Exceptions;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler.ArmHelpers;

internal sealed class ResourceReferenceResolver
{
    private sealed record Declaration(string Identifier, LanguageExpression Name, LanguageExpression? Scope, bool Collection);

    private readonly Dictionary<string, List<Declaration>> byType = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> copyLoops = new(StringComparer.OrdinalIgnoreCase);

    public string? LookupCopyLoop(string name) => copyLoops.GetValueOrDefault(name);

    public void Register(string identifier, ResourceEntry entry)
    {
        if (entry.CopyName is { } loop && !copyLoops.TryAdd(loop, identifier))
        {
            throw new ConversionFailedException($"Ambiguous copy loop name '{loop}'. Use a unique name for each collection.", entry.Resource);
        }
        if (!entry.IsExtensible && entry.NameExpression is { } name)
        {
            Register(identifier, entry.Type, name, GetScope(entry.Resource), TemplateHelpers.HasProperty(entry.Resource, "copy"));
        }
    }

    public void Register(string identifier, string type, LanguageExpression name, LanguageExpression? scope, bool collection)
    {
        if (!byType.TryGetValue(type, out var declarations))
        {
            declarations = [];
            byType.Add(type, declarations);
        }

        declarations.Add(new(identifier, name, scope, collection));
    }

    private static LanguageExpression? GetScope(JObject resource)
    {
        if (TemplateHelpers.GetProperty(resource, "scope") is { } scope)
        {
            return ExpressionHelpers.ParseExpression(scope.Value.ToString());
        }

        var subscription = TemplateHelpers.GetProperty(resource, "subscriptionId");
        var group = TemplateHelpers.GetProperty(resource, "resourceGroup");
        if (subscription is null && group is null)
        {
            return null;
        }

        var id = ExpressionHelpers.ParseExpression(subscription?.Value.ToString() ?? "[subscription().subscriptionId]");
        return group is null
            ? ExpressionHelpers.Concat(new JTokenExpression("/subscriptions/"), id)
            : ExpressionHelpers.Concat(new JTokenExpression("/subscriptions/"), id, new JTokenExpression("/resourceGroups/"), ExpressionHelpers.ParseExpression(group.Value.ToString()));
    }

    public (string name, LanguageExpression? index)? Resolve(LanguageExpression expression, INamingResolver names, JToken? source = null, IEnumerable<string>? dependencies = null)
    {
        LanguageExpression? scope = null;
        if (expression is FunctionExpression { Parameters: [var parent, ..], Properties.Length: 0 } extension && extension.IsNamed("extensionResourceId"))
        {
            scope = parent;
            expression = new FunctionExpression("resourceId", extension.Parameters[1..], []);
        }

        if (ExpressionHelpers.TryGetResourceNormalizedForm(expression) is not { } id)
        {
            return scope is null && names.TryLookupResourceName(null, expression) is { } name ? (name, null) : null;
        }
        if (!byType.TryGetValue(id.typeString.TrimEnd('/'), out var declarations))
        {
            return null;
        }

        var matches = new List<(string name, LanguageExpression? index)>();
        var requiresLocalScope = scope is null && expression is FunctionExpression fn && fn.IsNamed("resourceId");
        foreach (var declaration in declarations)
        {
            var matcher = new NameMatcher(declaration.Collection);
            if ((requiresLocalScope && declaration.Scope is not null) ||
                (scope is not null && (declaration.Scope is null || !matcher.Matches(declaration.Scope, scope))) ||
                !matcher.Matches(declaration.Name, id.nameExpression))
            {
                continue;
            }

            if (declaration.Collection && matcher.Index is null)
            {
                if (source is null)
                {
                    return null;
                }
                throw new ConversionFailedException($"Cannot determine which item in collection '{declaration.Identifier}' is referenced by '{source}'. Use an indexed symbolic reference.", source);
            }
            matches.Add((declaration.Identifier, matcher.Index));
        }

        if (matches.Count > 1)
        {
            // Ordinary expressions can keep their original ARM function; dependencies require a symbol.
            if (source is null)
            {
                return null;
            }
            // A symbolic dependsOn may disambiguate otherwise identical ARM scopes.
            var candidates = matches.Where(m => dependencies?.Contains(m.name) == true).ToArray();
            if (candidates.Length == 1)
            {
                return candidates[0];
            }
            throw new ConversionFailedException($"Ambiguous resource reference '{source}'. Use a symbolic name or a unique resource name and scope.", source);
        }
        return matches.Count == 1 ? matches[0] : null;
    }

    // ARM substitutes the selected index for every copyIndex() in the collection's ID.
    // Match the complete expression tree and require all occurrences to agree.
    private sealed class NameMatcher(bool collection)
    {
        public LanguageExpression? Index { get; private set; }

        public bool Matches(LanguageExpression pattern, LanguageExpression value)
        {
            var saved = Index;
            if (MatchExpression(pattern, value))
            {
                return true;
            }
            Index = saved;
            return MatchExpression(ExpressionHelpers.NormalizeNameExpression(pattern), ExpressionHelpers.NormalizeNameExpression(value));
        }

        private bool MatchExpression(LanguageExpression pattern, LanguageExpression value)
        {
            if (pattern is JTokenExpression literal)
            {
                return value is JTokenExpression token && (JToken.DeepEquals(literal.Value, token.Value) ||
                    (literal.Value.Type == JTokenType.String && token.Value.Type == JTokenType.String &&
                     StringComparer.OrdinalIgnoreCase.Equals(literal.Value.ToString(), token.Value.ToString())));
            }
            if (pattern is not FunctionExpression function)
            {
                return false;
            }
            if (collection && function.IsNamed("copyIndex") && function.Parameters.Length == 0 && function.Properties.Length == 0)
            {
                Index ??= value;
                return ExpressionsEngine.SerializeExpression(Index) == ExpressionsEngine.SerializeExpression(value);
            }
            return value is FunctionExpression actual && actual.IsNamed(function.Function) &&
                MatchAll(function.Parameters, actual.Parameters) && MatchAll(function.Properties, actual.Properties);
        }

        private bool MatchAll(LanguageExpression[] patterns, LanguageExpression[] values) =>
            patterns.Length == values.Length && patterns.Zip(values).All(pair => MatchExpression(pair.First, pair.Second));
    }
}
