// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Newtonsoft.Json.Linq;
using static Bicep.Core.Analyzers.Linter.Rules.Orchestration1P.OrchestrationEvaluator;

namespace Bicep.Core.Analyzers.Linter.Rules.Orchestration1P;

public sealed class RegionalRolloutRule : LinterRuleBase
{
    public new const string Code = "regional-rollout";

    public RegionalRolloutRule() : base(Code, CoreResources.RegionalRolloutDescription, LinterRuleCategory.Orchestration)
    { }

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.Orchestration1pEnabled || TryGetTopology(model) is not { Graph: { } graph, Groups: { Count: > 0 } groups } topology)
        {
            yield break;
        }

        var regional = graph.Regional;
        var assignments = GetAssignments(groups, regional);
        if (assignments.Count == 0)
        {
            yield break;
        }

        // Unassigned prerequisites inherit the earliest wave that needs them.
        var finalWave = assignments.Values.Max() + 1;
        var explicitAssignments = assignments.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var stack in regional.AsEnumerable().Reverse())
        {
            if (!assignments.TryGetValue(stack.Name, out var order))
            {
                continue;
            }
            foreach (var dependency in stack.Dependencies.Where(d => !explicitAssignments.Contains(d)))
            {
                assignments[dependency] = Math.Min(order, assignments.GetValueOrDefault(dependency, finalWave));
            }
        }

        // A dependent cannot run earlier than any of its prerequisites.
        var firstByRegion = new Dictionary<string, Instance>(StringComparer.OrdinalIgnoreCase);
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stack in regional)
        {
            var order = assignments.GetValueOrDefault(stack.Name, finalWave);
            foreach (var dependency in stack.Dependencies)
            {
                order = Math.Max(order, assignments[dependency]);
            }
            assignments[stack.Name] = order;

            if (stack.Region is { } region && !firstByRegion.TryAdd(region, stack) &&
                assignments[firstByRegion[region].Name] != order && reported.Add(region))
            {
                yield return CreateDiagnostic(diagnosticLevel, topology.StageInput.Span,
                    string.Format(CoreResources.RegionalRolloutSplit, firstByRegion[region].Name, stack.Name, region));
            }
        }
    }

    private static Dictionary<string, long> GetAssignments(JArray groups, IReadOnlyList<Instance> regional)
    {
        var byName = new Dictionary<string, long>(StringComparer.Ordinal);
        var byRegion = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var byLabels = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i] is not JObject group)
            {
                continue;
            }
            var order = group["order"] is JValue { Type: JTokenType.Integer } number &&
                int.TryParse(number.ToString(), out var explicitOrder) ? explicitOrder : i;
            if (group["selector"] is JArray matches)
            {
                foreach (var match in matches.OfType<JObject>())
                {
                    if (match["name"]?.Value<string>() is { } name && match["region"]?.Value<string>() is { } region)
                    {
                        byName.TryAdd(name, order);
                        byRegion.TryAdd(region, order);
                    }
                }
                continue;
            }
            if (group["stacks"] is JArray stacks)
            {
                foreach (var name in stacks.OfType<JValue>().Select(v => v.Value).OfType<string>())
                {
                    byName.TryAdd(name, order);
                }
            }
            if (group["regions"] is JArray regions)
            {
                foreach (var region in regions.OfType<JValue>().Select(v => v.Value).OfType<string>())
                {
                    byRegion.TryAdd(region, order);
                }
            }
            if (group["selector"] is JObject selector)
            {
                var filters = selector.Properties().Select(p => (p.Name, Values: GetStrings(p.Value)))
                    .Where(p => p.Values.Count > 0).ToArray();
                foreach (var stack in regional)
                {
                    if (filters.Length > 0 && filters.All(p => stack.Labels?[p.Name] is JValue { Value: string value } && p.Values.Contains(value)))
                    {
                        byLabels.TryAdd(stack.Name, order);
                    }
                }
            }
        }

        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var stack in regional)
        {
            if (byName.TryGetValue(stack.Name, out var order) ||
                (stack.Region is { } region && byRegion.TryGetValue(region, out order)) ||
                byLabels.TryGetValue(stack.Name, out order))
            {
                result.Add(stack.Name, order);
            }
        }
        return result;
    }

    private static HashSet<string> GetStrings(JToken token) =>
        token is JArray array ? array.OfType<JValue>().Select(v => v.Value).OfType<string>().ToHashSet(StringComparer.Ordinal)
        : token is JValue { Value: string value } ? [value] : [];
}
