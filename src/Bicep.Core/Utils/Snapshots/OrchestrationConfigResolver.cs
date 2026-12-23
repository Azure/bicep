// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Exceptions;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Utils.Snapshots;

public static class OrchestrationConfigResolver
{
    public sealed record ConfigLayer(
        string Source,
        string Namespace,
        ImmutableDictionary<string, string> Labels,
        JObject Values);

    public static Diagnostic? FindLabelTypo(SemanticModel model, IEnumerable<ConfigLayer> layers,
        IReadOnlyDictionary<string, string> target, string missingKey)
    {
        foreach (var layer in layers)
        {
            if (layer.Namespace.Length != 0 || layer.Values.GetValue(missingKey, StringComparison.OrdinalIgnoreCase) is null)
            {
                continue;
            }
            var unmatched = layer.Labels.Where(pair => !target.TryGetValue(pair.Key, out var value) || value != pair.Value).ToArray();
            if (unmatched is not [var label] || target.ContainsKey(label.Key) ||
                SpellChecker.GetSpellingSuggestion(label.Key, target.Keys) is not { } suggestion ||
                target[suggestion] != label.Value || layer.Labels.ContainsKey(suggestion))
            {
                continue;
            }
            var declaration = model.Root.ConfigDeclarations.FirstOrDefault(c => c.Name == layer.Source.Split('[')[0])?.DeclaringConfig;
            if (declaration is not null)
            {
                var key = SyntaxAggregator.AggregateByType<ObjectPropertySyntax>(declaration.Value)
                    .Where(p => p.TryGetKeyText() == "labels").Select(p => (p.Value as ObjectSyntax)?.TryGetPropertyByName(label.Key)?.Key)
                    .FirstOrDefault(k => k is not null);
                return DiagnosticBuilder.ForPosition(key ?? declaration.Name).OrchestrationNameSuggestion("configuration label", label.Key, suggestion);
            }
        }
        return null;
    }

    public static ImmutableArray<ConfigLayer> ParseLayersFromParametersJson(string parametersJson)
    {
        var root = JObject.Parse(parametersJson);
        if (root[ParametersJsonWriter.ConfigurationsPropertyName] is not JArray array)
        {
            return [];
        }

        var builder = ImmutableArray.CreateBuilder<ConfigLayer>(array.Count);
        foreach (var item in array.OfType<JObject>())
        {
            var source = item["source"]?.Value<string>() ?? "config";
            var ns = item["namespace"]?.Type == JTokenType.String ? item["namespace"]?.Value<string>() ?? string.Empty : string.Empty;
            var labels = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
            if (item["labels"] is JObject labelsObj)
            {
                foreach (var prop in labelsObj.Properties())
                {
                    labels[prop.Name] = prop.Value.Type == JTokenType.String
                        ? prop.Value.Value<string>() ?? string.Empty
                        : prop.Value.ToString(Formatting.None);
                }
            }

            var values = item["values"] as JObject ?? new JObject();
            builder.Add(new ConfigLayer(source, ns, labels.ToImmutable(), values));
        }

        return builder.ToImmutable();
    }

    public static ImmutableDictionary<string, string> ParseLabels(JObject? labelsObj)
    {
        if (labelsObj is null)
        {
            return [];
        }

        return labelsObj.Properties().ToImmutableDictionary(
            p => p.Name,
            p => p.Value.Type == JTokenType.String ? p.Value.Value<string>() ?? string.Empty : p.Value.ToString(Formatting.None),
            StringComparer.OrdinalIgnoreCase);
    }

    public static JObject Resolve(
        IReadOnlyList<ConfigLayer> layers,
        string namespaceName,
        IReadOnlyDictionary<string, string> targetLabels,
        string targetDescription)
        => Resolve(layers, namespaceName, targetLabels, targetDescription, null);

    internal static JObject Resolve(
        IReadOnlyList<ConfigLayer> layers,
        string namespaceName,
        IReadOnlyDictionary<string, string> targetLabels,
        string targetDescription,
        Action<string, string>? recordSource)
    {
        var matching = layers
            .Where(l => string.Equals(l.Namespace, namespaceName, StringComparison.OrdinalIgnoreCase))
            .Where(l => IsSubset(l.Labels, targetLabels))
            .ToList();

        var leavesByPath = new Dictionary<string, List<(ConfigLayer Layer, JToken Value)>>(StringComparer.Ordinal);
        foreach (var layer in matching)
        {
            CollectLeaves(layer.Values, prefix: string.Empty, (path, token) =>
            {
                if (!leavesByPath.TryGetValue(path, out var list))
                {
                    leavesByPath[path] = list = [];
                }

                list.Add((layer, token));
            });
        }

        var result = new JObject();
        var nsDisplay = string.IsNullOrEmpty(namespaceName) ? "top-level 'config'" : $"config namespace '{namespaceName}'";
        foreach (var (path, candidates) in leavesByPath)
        {
            var maximal = candidates
                .Where(c => !candidates.Any(other => IsStrictSubset(c.Layer.Labels, other.Layer.Labels)))
                .ToList();

            if (maximal.Count > 1)
            {
                throw new BicepException(
                    $"Ambiguous config key '{path}' in {nsDisplay} for {targetDescription}: " +
                    $"set by both '{maximal[0].Layer.Source}' ({FormatLabels(maximal[0].Layer.Labels)}) " +
                    $"and '{maximal[1].Layer.Source}' ({FormatLabels(maximal[1].Layer.Labels)}). " +
                    "Add a more specific config layer matching both label sets to resolve.");
            }

            SetPath(result, path, maximal[0].Value.DeepClone());
            recordSource?.Invoke(path, maximal[0].Layer.Source);
        }

        return result;
    }

    public static ImmutableHashSet<string> CollectAllTopLevelKeys(IReadOnlyList<ConfigLayer> layers, string namespaceName = "")
    {
        var keys = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in layers.Where(l => string.Equals(l.Namespace, namespaceName, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var prop in layer.Values.Properties())
            {
                keys.Add(prop.Name);
            }
        }

        return keys.ToImmutable();
    }

    private static bool IsSubset(IReadOnlyDictionary<string, string> candidate, IReadOnlyDictionary<string, string> target)
        => candidate.All(kv => target.TryGetValue(kv.Key, out var value) && string.Equals(value, kv.Value, StringComparison.Ordinal));

    private static bool IsStrictSubset(IReadOnlyDictionary<string, string> smaller, IReadOnlyDictionary<string, string> larger)
        => smaller.Count < larger.Count && IsSubset(smaller, larger);

    private static void CollectLeaves(JObject obj, string prefix, Action<string, JToken> onLeaf)
    {
        foreach (var prop in obj.Properties())
        {
            var path = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
            if (prop.Value is JObject nested && nested.HasValues)
            {
                CollectLeaves(nested, path, onLeaf);
            }
            else
            {
                onLeaf(path, prop.Value);
            }
        }
    }

    private static void SetPath(JObject root, string path, JToken value)
    {
        var segments = path.Split('.');
        var current = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (current[segments[i]] is not JObject next)
            {
                next = new JObject();
                current[segments[i]] = next;
            }

            current = next;
        }

        current[segments[^1]] = value;
    }

    private static string FormatLabels(IReadOnlyDictionary<string, string> labels)
        => labels.Count == 0
            ? "{}"
            : "{ " + string.Join(", ", labels.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: '{kv.Value}'")) + " }";
}
