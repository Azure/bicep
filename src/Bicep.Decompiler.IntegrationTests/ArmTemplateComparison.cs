// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using Azure.Deployments.Expression.Configuration;
using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Azure.Deployments.Templates.Expressions;
using Azure.Deployments.Templates.Extensions;
using Bicep.Core;
using Bicep.Core.ArmHelpers;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler.IntegrationTests;

internal static class ArmTemplateComparison
{
    public static IEnumerable<string> Differences(JToken? expected, JToken? actual, string path = "")
    {
        if (JToken.DeepEquals(expected, actual))
        {
            yield break;
        }

        if (expected is JObject left && actual is JObject right)
        {
            foreach (var key in left.Properties().Concat(right.Properties()).Select(p => p.Name).Distinct())
            {
                foreach (var difference in Differences(left[key], right[key], $"{path}/{key.Replace("~", "~0").Replace("/", "~1")}"))
                {
                    yield return difference;
                }
            }
        }
        else if (expected is JArray a && actual is JArray b)
        {
            for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
            {
                foreach (var difference in Differences(i < a.Count ? a[i] : null, i < b.Count ? b[i] : null, $"{path}/{i}"))
                {
                    yield return difference;
                }
            }
        }
        else
        {
            yield return path;
        }
    }

    public static JObject Lower(JObject template)
    {
        var result = (JObject)template.DeepClone();
        foreach (var section in new[] { "metadata", "variables" })
        {
            if (result[section] is JObject { Count: 0 })
            {
                result.Property(section)!.Remove();
            }
        }
        var hasImports = NormalizeImportedDefinitions(result);
        var variables = result["variables"] as JObject;
        var names = RenameGeneratedVariables(variables, hasImports);
        var symbols = FlattenSymbols(result["resources"] as JObject);
        var copies = BindClassicCopies(result["resources"] as JArray);
        var context = new TemplateExpressionEvaluationHelper().EvaluationContext;
        LanguageExpression Simplify(LanguageExpression expression, LanguageExpression? count, JObject? loop)
        {
            if (expression is not FunctionExpression function)
            {
                return expression;
            }

            if (function is { Function: "variables", Parameters: [JTokenExpression name] } &&
                names.TryGetValue(name.Value.ToString(), out var replacement))
            {
                return new FunctionExpression("variables", [new JTokenExpression(replacement)], function.Properties);
            }

            if (symbols.Count > 0 && function is { Function: "reference" or "references", Parameters: [var target, ..] })
            {
                var renamed = RenameTarget(target, symbols);
                if (renamed != target)
                {
                    return new FunctionExpression(function.Function, [renamed, .. function.Parameters.Skip(1)], function.Properties);
                }
            }

            if (function is { Function: "copyIndex", Parameters: [JTokenExpression indexName, ..] } &&
                loop?.Parent?.Parent == variables?.Property("copy") && names.TryGetValue(indexName.Value.ToString(), out var renamedIndex) &&
                loop?["name"]?.Value<string>() == renamedIndex)
            {
                return new FunctionExpression("copyIndex", [new JTokenExpression(renamedIndex), .. function.Parameters.Skip(1)], function.Properties);
            }

            if ((function.Function is "format" or "concat" && IsConstant(function) ||
                function is { Function: "split", Parameters: [JTokenExpression { Value.Type: JTokenType.String }, JTokenExpression { Value.Type: JTokenType.String }],
                    Properties: [JTokenExpression { Value.Type: JTokenType.Integer }] }) &&
                function.EvaluateExpression(context, null) is JValue { Value: string folded })
            {
                return new JTokenExpression(folded);
            }

            if (function is
                {
                    Function: "format", Properties: [], Parameters: [JTokenExpression pattern,
                FunctionExpression { Function: "variables", Properties: [], Parameters: [JTokenExpression variable] } reference]
                } &&
                pattern.Value.ToString() == "{0}" && variables?[variable.Value.ToString()] is JValue { Value: string str } &&
                !ExpressionsEngine.IsLanguageExpression(str))
            {
                return reference;
            }

            return function.Function is "concat" or "format" && !IsConstant(function)
                ? NormalizeInterpolation(function, variables)
                : SimplifyRange(function, count, loop, variables);
        }

        void Rewrite(JToken? token, LanguageExpression? count = null)
        {
            if (token is null)
            {
                return;
            }

            if (token is JContainer root)
            {
                // A computed "copy" property is data, not the ARM copy directive.
                foreach (var key in root.Descendants().OfType<JProperty>().Where(p => p.Parent != variables && ExpressionsEngine.IsLanguageExpression(p.Name)).ToArray())
                {
                    var expression = ExpressionsEngine.ParseLanguageExpression(key.Name);
                    if (expression is FunctionExpression { Function: "format" or "string", Properties: [] } && IsConstant(expression) &&
                        expression.EvaluateExpression(context).Value<string>() == "copy")
                    {
                        key.Replace(new JProperty("[string('copy')]", key.Value));
                    }
                }
            }
            JToken[] values = token is JContainer container ? container.Descendants().OfType<JValue>().ToArray() : [token];
            foreach (var value in values)
            {
                if (value.Type != JTokenType.String || value.Value<string>() is not { } text || !ExpressionsEngine.IsLanguageExpression(text))
                {
                    continue;
                }

                var original = ExpressionsEngine.ParseLanguageExpression(text);
                var loop = value.Ancestors().OfType<JProperty>().FirstOrDefault(p =>
                    p.Name == "input" && p.Parent?.Parent is JArray { Parent: JProperty { Name: "copy" } })?.Parent as JObject;
                var lowered = LanguageExpressionRewriter.Rewrite(original, expression => Simplify(expression, count, loop));

                if (IsConstant(lowered))
                {
                    var literal = lowered.EvaluateExpression(context);
                    // An evaluated string is data, even when it looks like another ARM expression.
                    value.Replace(literal.Type == JTokenType.String && literal.ToString().StartsWith('[')
                        ? new JValue("[" + literal) : literal);
                }
                else if (lowered != original)
                {
                    value.Replace(new JValue(Serialize(lowered)));
                }
            }
        }

        Rewrite(variables);

        LanguageExpression? RewriteCount(JObject? copy)
        {
            Rewrite(copy?["count"]);
            return copy?["count"]?.Value<string>() is { } text && ExpressionsEngine.IsLanguageExpression(text)
                ? ExpressionsEngine.ParseLanguageExpression(text) : null;
        }

        foreach (var output in (result["outputs"] as JObject)?.Properties() ?? [])
        {
            Rewrite(output.Value["value"]);
            if (output.Value["copy"] is JObject outputCopy)
            {
                Rewrite(outputCopy["input"], RewriteCount(outputCopy));
            }
        }

        var innerTemplates = new HashSet<JToken>();
        var resources = result["resources"] is JObject symbolic ? symbolic.Properties().Select(p => p.Value) : result["resources"]?.Children() ?? [];
        foreach (var resource in resources.OfType<JObject>())
        {
            var count = RewriteCount(resource["copy"] as JObject);
            Rewrite(resource["name"], count);
            Rewrite(resource["scope"], count);
            Rewrite(resource["resourceGroup"], count);
            if (resource["dependsOn"] is JArray dependencies && dependencies.All(d => d.Type == JTokenType.String))
            {
                Rewrite(dependencies, count);
                string NormalizeTarget(string target)
                {
                    if (copies.TryGetValue(target, out var binding))
                    {
                        return binding;
                    }
                    if (copies.Count > 0 && ExpressionsEngine.IsLanguageExpression(target) &&
                        ExpressionsEngine.ParseLanguageExpression(target) is not FunctionExpression
                        { Function: "resourceId" or "subscriptionResourceId" or "tenantResourceId" or "extensionResourceId" or "managementGroupResourceId", Properties: [] })
                    {
                        throw new InvalidOperationException($"Cannot verify a classic copy rename with dynamic dependency '{target}'.");
                    }
                    if (symbols.Count == 0 || !ExpressionsEngine.IsLanguageExpression(target))
                    {
                        return symbols.GetValueOrDefault(target, target);
                    }
                    var expression = RenameTarget(ExpressionsEngine.ParseLanguageExpression(target), symbols);
                    ValidateTarget(expression, result, symbols);
                    return Serialize(expression);
                }

                var targets = dependencies.Select(d => NormalizeTarget(d.ToString())).ToArray();
                resource["dependsOn"] = new JArray(targets.All(IsStableDependency)
                    ? targets.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal) : targets.AsEnumerable());
            }
            if (resource["type"]?.Value<string>() == "Microsoft.Resources/deployments")
            {
                Rewrite(resource["properties"]?["parameters"], count);
                if (resource["properties"]?["expressionEvaluationOptions"]?["scope"]?.Value<string>() == "inner" &&
                    resource["properties"]?["template"] is JObject inner)
                {
                    var normalized = Lower(inner);
                    inner.Replace(normalized);
                    innerTemplates.Add(normalized);
                }
            }
            else
            {
                Rewrite(resource["properties"], count);
            }
        }

        ValidateRenames(result, names, symbols, innerTemplates);
        return result;
    }

    private static Dictionary<string, string> BindClassicCopies(JArray? resources)
    {
        // Classic resources are compared positionally. Bind collection dependencies to that same slot.
        var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (resources is not null)
        {
            for (var i = 0; i < resources.Count; i++)
            {
                if (resources[i]["copy"] is JObject copy && copy["name"]?.Value<string>() is { Length: > 0 } name &&
                    !ExpressionsEngine.IsLanguageExpression(name))
                {
                    var target = $"#resource-copy:{i}";
                    bindings.Add(name, target);
                    copy["name"] = target;
                }
            }
        }
        return bindings;
    }

    private static string? ImportName(string name)
    {
        var separator = name.StartsWith('_') ? name.AsSpan(1).IndexOfAny('.', '_') + 1 : 0;
        return separator > 1 && !name.AsSpan(1, separator - 1).ContainsAnyExceptInRange('0', '9')
            ? $"__import_{name[(separator + 1)..]}" : null;
    }

    private static bool NormalizeImportedDefinitions(JObject template)
    {
        if (template["definitions"] is not JObject definitions)
        {
            return false;
        }
        var hasImports = false;
        var references = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var definition in definitions.Properties().ToArray())
        {
            if (definition.Value["metadata"]?[LanguageConstants.MetadataImportedFromPropertyName] is not JObject)
            {
                continue;
            }
            hasImports = true;
            if (ImportName(definition.Name) is { } target)
            {
                if (definitions.TryGetValue(target, StringComparison.OrdinalIgnoreCase, out _))
                {
                    throw new InvalidOperationException($"Ambiguous imported definition '{target}'.");
                }
                references.Add($"#/definitions/{definition.Name}", $"#/definitions/{target}");
                definition.Replace(new JProperty(target, definition.Value));
            }
        }

        // Only schema positions bind $ref. Defaults, metadata and output values can contain literal $ref keys.
        void RewriteSchema(JObject schema)
        {
            if (schema["$ref"] is JValue { Value: string reference } && references.TryGetValue(reference, out var replacement))
            {
                schema["$ref"] = replacement;
            }
            foreach (var child in new[] { schema["items"], schema["additionalProperties"] }.OfType<JObject>())
            {
                RewriteSchema(child);
            }
            foreach (var child in (schema["properties"] as JObject)?.Values().OfType<JObject>() ?? [])
            {
                RewriteSchema(child);
            }
        }
        foreach (var section in new[] { "definitions", "parameters", "outputs" })
        {
            foreach (var schema in (template[section] as JObject)?.Values().OfType<JObject>() ?? [])
            {
                RewriteSchema(schema);
            }
        }
        return hasImports;
    }

    private static Dictionary<string, string> FlattenSymbols(JObject? resources)
    {
        var symbols = new Dictionary<string, string>(StringComparer.Ordinal);
        if (resources is null)
        {
            return symbols;
        }

        foreach (var declaration in resources.Properties().ToArray())
        {
            var target = declaration.Name.Replace("::", "_");
            if (target == declaration.Name)
            {
                continue;
            }

            if (resources.TryGetValue(target, StringComparison.OrdinalIgnoreCase, out _))
            {
                throw new InvalidOperationException($"Ambiguous flattened resource name '{target}'.");
            }

            symbols.Add(declaration.Name, target);
            if (declaration.Value["copy"] is JObject copy && copy["name"]?.Value<string>() == declaration.Name)
            {
                copy["name"] = target;
            }
            declaration.Replace(new JProperty(target, declaration.Value));
        }

        return symbols;
    }

    private const string IndexSuffix = "[{0}]";

    private static string? IndexedSymbol(LanguageExpression expression) =>
        expression is FunctionExpression { Function: "format", Parameters: [JTokenExpression format, _], Properties: [] } &&
        format.Value.ToString() is { } pattern && pattern.EndsWith(IndexSuffix, StringComparison.Ordinal)
            ? pattern[..^IndexSuffix.Length] : null;

    private static LanguageExpression RenameTarget(LanguageExpression target, Dictionary<string, string> symbols)
    {
        if (target is JTokenExpression literal && symbols.TryGetValue(literal.Value.ToString(), out var name))
        {
            return new JTokenExpression(name);
        }
        if (target is FunctionExpression format && IndexedSymbol(target) is { } symbol && symbols.TryGetValue(symbol, out var collection))
        {
            return new FunctionExpression("format", [new JTokenExpression(collection + IndexSuffix), format.Parameters[1]], []);
        }
        return target;
    }

    private static bool IsStableDependency(string target)
    {
        // Repeating a runtime expression is not necessarily the same as evaluating it once.
        static bool IsStable(LanguageExpression expression) => expression is JTokenExpression ||
            expression is FunctionExpression
            {
                Function: "format" or "resourceId" or "parameters" or "variables" or
                "copyIndex" or "range" or "length" or "add" or "sub" or "mul" or "mod"
            } function &&
            function.Parameters.All(IsStable) && function.Properties.All(IsStable);

        return !ExpressionsEngine.IsLanguageExpression(target) || IsStable(ExpressionsEngine.ParseLanguageExpression(target));
    }

    private static FunctionExpression NormalizeInterpolation(FunctionExpression function, JObject? variables)
    {
        if (function.Properties.Length != 0 || function.Parameters.Length == 0)
        {
            return function;
        }

        var pattern = new StringBuilder();
        var arguments = new List<LanguageExpression>();
        void Append(LanguageExpression argument)
        {
            if (argument is JTokenExpression { Value.Type: JTokenType.String } literal)
            {
                pattern.Append(literal.Value.ToString().Replace("{", "{{").Replace("}", "}}"));
            }
            else
            {
                pattern.Append('{').Append(arguments.Count).Append('}');
                arguments.Add(argument);
            }
        }

        if (function.Function == "concat")
        {
            // concat also concatenates arrays. Only lower known strings and integer loop indices.
            foreach (var argument in function.Parameters)
            {
                if (!IsInterpolationScalar(argument, variables))
                {
                    return function;
                }
                Append(argument);
            }
        }
        else if (function.Parameters[0] is JTokenExpression { Value.Type: JTokenType.String } format)
        {
            // Accept only plain, consecutive holes. Do not discard arguments or formatting directives.
            var remaining = format.Value.ToString().AsSpan();
            for (var i = 1; i < function.Parameters.Length; i++)
            {
                var hole = $"{{{i - 1}}}";
                var offset = remaining.IndexOfAny('{', '}');
                if (offset < 0 || !remaining[offset..].StartsWith(hole, StringComparison.Ordinal))
                {
                    return function;
                }
                pattern.Append(remaining[..offset]);
                Append(function.Parameters[i]);
                remaining = remaining[(offset + hole.Length)..];
            }
            if (remaining.ContainsAny('{', '}'))
            {
                return function;
            }
            pattern.Append(remaining);
        }
        else
        {
            return function;
        }

        return new FunctionExpression("format", [new JTokenExpression(pattern.ToString()), .. arguments], []);
    }

    private static bool IsInterpolationScalar(LanguageExpression expression, JObject? variables)
    {
        static bool IsString(JToken? value) => value is JValue { Value: string text } && !ExpressionsEngine.IsLanguageExpression(text);

        bool HasStringElements(JToken? value)
        {
            if (value is JValue { Value: string text } && ExpressionsEngine.IsLanguageExpression(text) &&
                ExpressionsEngine.ParseLanguageExpression(text) is FunctionExpression
                { Function: "take", Properties: [], Parameters: [FunctionExpression { Function: "variables", Properties: [], Parameters: [JTokenExpression source] }, _] })
            {
                value = variables?[source.Value.ToString()];
            }
            return value is JArray { Count: > 0 } items && items.All(IsString);
        }

        return expression switch
        {
            JTokenExpression { Value.Type: JTokenType.String or JTokenType.Integer } => true,
            FunctionExpression { Function: "resourceId" or "copyIndex" or "string", Properties: [] } => true,
            FunctionExpression { Function: "range", Properties: [FunctionExpression { Function: "copyIndex" }] } => true,
            FunctionExpression { Function: "variables", Parameters: [JTokenExpression name], Properties: [FunctionExpression { Function: "copyIndex" }] }
                => HasStringElements(variables?[name.Value.ToString()]),
            FunctionExpression { Function: "variables", Parameters: [JTokenExpression name], Properties: [FunctionExpression { Function: "copyIndex" or "range" } or JTokenExpression { Value.Type: JTokenType.Integer }, JTokenExpression key] }
                => variables?[name.Value.ToString()] is JArray { Count: > 0 } items && items.All(item => item is JObject obj && IsString(obj[key.Value.ToString()])),
            _ => false,
        };
    }

    private static void ValidateRenames(JObject result, Dictionary<string, string> names, Dictionary<string, string> symbols, HashSet<JToken> innerTemplates)
    {
        if (names.Count > 0 || symbols.Count > 0)
        {
            // Refuse partial renames, including references in keys or unvisited template sections.
            var visitor = new LanguageExpressionDelegatedVisitor
            {
                OnFunctionExpression = function =>
                {
                    if (names.Count > 0 && function.Function.Equals("variables", StringComparison.OrdinalIgnoreCase) &&
                        (function.Parameters is not [JTokenExpression variable] || names.ContainsKey(variable.Value.ToString())))
                    {
                        throw new InvalidOperationException("Cannot verify a generated variable rename with dynamic or unresolved references.");
                    }
                    if (symbols.Count > 0 && function.Function is "reference" or "references")
                    {
                        ValidateTarget(function.Parameters[0], result, symbols);
                    }
                },
            };
            foreach (var token in result.Descendants())
            {
                var text = token switch { JProperty property => property.Name, JValue { Value: string str } => str, _ => null };
                if (text is not null && ExpressionsEngine.IsLanguageExpression(text) && !token.Ancestors().Any(innerTemplates.Contains))
                {
                    ExpressionsEngine.ParseLanguageExpression(text).Accept(visitor);
                }
            }
        }

    }

    private static void ValidateTarget(LanguageExpression target, JObject template, Dictionary<string, string> symbols)
    {
        if (target is JTokenExpression literal && !symbols.ContainsKey(literal.Value.ToString()) ||
            IndexedSymbol(target) is { } symbol && template["resources"]?[symbol]?["copy"] is JObject)
        {
            return;
        }
        if (target is FunctionExpression { Function: "variables", Parameters: [JTokenExpression name], Properties: [] } &&
            template["variables"]?[name.Value.ToString()] is JValue { Value: string text } && ExpressionsEngine.IsLanguageExpression(text))
        {
            target = ExpressionsEngine.ParseLanguageExpression(text);
        }
        if (target is not FunctionExpression { Function: "resourceId", Properties: [] })
        {
            throw new InvalidOperationException("Cannot verify a resource rename with dynamic or unresolved references.");
        }
    }

    private static Dictionary<string, string> RenameGeneratedVariables(JObject? variables, bool hasImports)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (variables is null)
        {
            return names;
        }

        const string prefix = "$fxv#";
        var used = variables.Properties().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copies = (variables["copy"] as JArray)?.OfType<JObject>().ToArray() ?? [];
        foreach (var copy in copies)
        {
            if (copy["name"]?.Value<string>() is { } name && !used.Add(name))
            {
                throw new InvalidOperationException($"Ambiguous variable copy '{name}'.");
            }
        }
        foreach (var copy in copies)
        {
            if (hasImports && copy["name"]?.Value<string>() is { } name && ImportName(name) is { } replacement)
            {
                if (!used.Add(replacement))
                {
                    throw new InvalidOperationException($"Ambiguous import '{name}'.");
                }
                names.Add(name, replacement);
                copy["name"] = replacement;
            }
        }
        foreach (var property in variables.Properties().ToArray())
        {
            var target = property.Name.StartsWith(prefix, StringComparison.Ordinal)
                ? "_fxv_" + property.Name[prefix.Length..] : hasImports ? ImportName(property.Name) : null;
            if (target is not null)
            {
                if (!used.Add(target))
                {
                    throw new InvalidOperationException($"Ambiguous variable '{target}'.");
                }
                names.Add(property.Name, target);
                property.Replace(new JProperty(target, property.Value));
            }
        }

        return names;
    }

    private static LanguageExpression SimplifyRange(FunctionExpression function, LanguageExpression? count, JObject? loop, JObject? variables)
    {
        static bool IsZero(LanguageExpression start) => start is JTokenExpression { Value.Type: JTokenType.Integer } literal && literal.Value.Value<long>() == 0;
        bool IsBoundedArray(FunctionExpression source) => source is { Function: "createArray", Parameters: [] } ||
            (source is { Function: "variables", Parameters: [JTokenExpression name] } &&
                variables?[name.Value.ToString()] is JArray { Count: <= LanguageConstants.MaxResourceCopyIndexValue });

        if (function is { Function: "length", Properties: [], Parameters: [FunctionExpression { Function: "range", Properties: [],
            Parameters: [var zero, FunctionExpression { Function: "length", Properties: [], Parameters: [FunctionExpression { Properties: [] } array] } size] }] }
            && IsZero(zero) && IsBoundedArray(array))
        {
            return size;
        }
        if (function is not
            {
                Function: "range", Parameters: [JTokenExpression start,
            FunctionExpression { Function: "length", Properties: [], Parameters: [FunctionExpression { Properties: [] } source] } length]
            } ||
            !IsZero(start))
        {
            return function;
        }

        // Keep the inner range: it still validates the original count.
        if (source is { Function: "range", Parameters: [var inner, _] } && IsZero(inner))
        {
            if (function.Properties is [])
            {
                return source;
            }
        }
        else if (!IsBoundedArray(source))
        {
            return function;
        }

        if (function.Properties is [FunctionExpression { Function: "copyIndex", Properties: [] } index])
        {
            if (index.Parameters is [] && count is not null && Serialize(length) == Serialize(count))
            {
                return index;
            }
            if (index.Parameters is [JTokenExpression name] && loop?["name"]?.Value<string>() == name.Value.ToString() &&
                loop?["count"]?.Value<string>() == Serialize(length))
            {
                return index;
            }
        }
        return function;
    }

    private static bool IsConstant(LanguageExpression expression) =>
        expression is JTokenExpression ||
        expression is FunctionExpression { Function: "format" or "concat" or "length" or "true" or "false" or "string", Properties: [] } function &&
        function.Parameters.All(IsConstant);

    private static string Serialize(LanguageExpression expression) =>
        ExpressionsEngine.SerializeExpression(expression, new ExpressionSerializerSettings { IncludeOuterSquareBrackets = true });
}
