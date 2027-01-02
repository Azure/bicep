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

    // Ordinary expressions can retain their ARM call if a rewrite would be ambiguous or add a dependency.
    public string? TryResolveSingleton(LanguageExpression expression, bool templateReference) =>
        FindMatches(expression, null, templateReference).Take(2).ToArray() is [(var name, null, false)] ? name : null;

    public (string name, LanguageExpression? index)? Resolve(LanguageExpression expression, JToken source, IEnumerable<string>? dependencies = null, bool templateReference = false)
    {
        var matches = FindMatches(expression, dependencies, templateReference).ToArray();
        if (matches.Length > 1)
        {
            var candidates = matches.Where(m => dependencies?.Contains(m.name) == true).ToArray();
            if (candidates.Length != 1)
            {
                throw new ConversionFailedException($"Ambiguous resource reference '{source}'. Use a symbolic name or a unique resource name and scope.", source);
            }
            matches = candidates;
        }
        if (matches.Length == 0)
        {
            return null;
        }
        var (name, index, collection) = matches[0];
        if (collection && index is null)
        {
            throw new ConversionFailedException($"Cannot determine which item in collection '{name}' is referenced by '{source}'. Use an indexed symbolic reference.", source);
        }
        return (name, index);
    }

    private IEnumerable<(string name, LanguageExpression? index, bool collection)> FindMatches(LanguageExpression expression, IEnumerable<string>? dependencies, bool templateReference)
    {
        LanguageExpression? scope = null;
        if (expression is FunctionExpression { Parameters: [var parent, ..], Properties.Length: 0 } extension && extension.IsNamed("extensionResourceId"))
        {
            scope = parent;
            expression = new FunctionExpression("resourceId", extension.Parameters[1..], []);
        }

        var id = ExpressionHelpers.TryGetResourceNormalizedForm(expression);
        var declarations = id is { } typed
            ? byType.GetValueOrDefault(typed.typeString.TrimEnd('/')) ?? []
            : byType.Values.SelectMany(group => group);
        // Classic dependsOn and reference(name) can identify a deployment in this template
        // by name, even across scopes. A resourceId() still specifies the current scope.
        var byName = expression is not FunctionExpression fn || !fn.IsNamed("resourceId");
        foreach (var declaration in declarations)
        {
            var matcher = new NameMatcher(declaration.Collection);
            var scopedByName = byName && (templateReference || (id is not null && dependencies?.Contains(declaration.Identifier) == true));
            if ((scope is null && declaration.Scope is not null && !scopedByName) ||
                (scope is not null && (declaration.Scope is null || !matcher.Matches(declaration.Scope, scope))) ||
                !matcher.MatchesName(declaration.Name, id?.nameExpression ?? expression, templateReference))
            {
                continue;
            }

            yield return (declaration.Identifier, matcher.Index, declaration.Collection);
        }
    }

    // ARM substitutes the selected index for every copyIndex() in the collection's ID.
    // Match the complete expression tree and require all occurrences to agree.
    private sealed class NameMatcher(bool collection)
    {
        public LanguageExpression? Index { get; private set; }

        // Only the complete resource name is case-insensitive, not literals inside expressions.
        public bool MatchesName(LanguageExpression pattern, LanguageExpression value, bool templateReference) =>
            templateReference && ExpressionHelpers.TryGetStringValue(pattern) is { } name && ExpressionHelpers.TryGetStringValue(value) is { } other
                ? StringComparer.OrdinalIgnoreCase.Equals(name, other)
                : Matches(pattern, value);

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
                return value is JTokenExpression token && JToken.DeepEquals(literal.Value, token.Value);
            }
            if (pattern is not FunctionExpression function)
            {
                return false;
            }
            // ARM identifiers are case-insensitive, unlike string operands of functions such as uniqueString.
            if ((function.IsNamed("variables") || function.IsNamed("parameters")) &&
                function.Parameters is [var key] && ExpressionHelpers.TryGetStringValue(key) is { } identifier &&
                value is FunctionExpression { Parameters: [var otherKey] } lookup && lookup.IsNamed(function.Function))
            {
                return StringComparer.OrdinalIgnoreCase.Equals(identifier, ExpressionHelpers.TryGetStringValue(otherKey)) &&
                    MatchAll(function.Properties, lookup.Properties);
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
