// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Newtonsoft.Json.Linq;
using static Bicep.Core.Emit.OrchestrationEvaluator;

namespace Bicep.Core.Analyzers.Linter.Rules.Orchestration1P;

public sealed class RegionalRolloutRule : LinterRuleBase
{
    public new const string Code = "regional-rollout";

    public RegionalRolloutRule() : base(Code, CoreResources.RegionalRolloutDescription, LinterRuleCategory.Orchestration)
    { }

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.Orchestration1pEnabled || TryGetTopology(model) is not { Graph: { } graph, Groups: not null } topology)
        {
            yield break;
        }

        if (topology.Groups is not JArray groups)
        {
            yield return CreateDiagnostic(diagnosticLevel, topology.StageInput.Span, CoreResources.RegionalRolloutInvalidGroups);
            yield break;
        }

        var regional = graph.Regional;
        var assignments = new Dictionary<string, long>(StringComparer.Ordinal);
        var firstStage = new Dictionary<string, int>(StringComparer.Ordinal);
        var overlaps = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i] is not JObject group || !TryGetMatches(group, regional, out var matches))
            {
                yield return CreateDiagnostic(diagnosticLevel, topology.StageInput.Span, CoreResources.RegionalRolloutInvalidGroups);
                yield break;
            }
            var order = group["order"] is JValue { Type: JTokenType.Integer } number &&
                int.TryParse(number.ToString(), out var explicitOrder) ? explicitOrder : i;
            foreach (var stack in regional.Where(stack => matches.Contains(stack.Name)))
            {
                if (firstStage.TryAdd(stack.Name, i))
                {
                    assignments.Add(stack.Name, order);
                }
                else if (overlaps.Add(stack.Name))
                {
                    yield return CreateDiagnostic(diagnosticLevel, topology.StageInput.Span,
                        string.Format(CoreResources.RegionalRolloutOverlap, stack.Name, firstStage[stack.Name], i));
                }
            }
        }

        foreach (var stack in regional.Where(stack => !assignments.ContainsKey(stack.Name)))
        {
            yield return CreateDiagnostic(diagnosticLevel, topology.StageInput.Span,
                string.Format(CoreResources.RegionalRolloutUnmatched, stack.Name));
        }
        if (assignments.Count != regional.Length || overlaps.Count > 0)
        {
            yield break;
        }

        // A dependent cannot run earlier than any of its prerequisites.
        var firstByRegion = new Dictionary<string, Instance>(StringComparer.OrdinalIgnoreCase);
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stack in regional)
        {
            var order = assignments[stack.Name];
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

    private static bool TryGetMatches(JObject group, IReadOnlyList<Instance> regional, out HashSet<string> matches)
    {
        matches = new(StringComparer.Ordinal);
        if (group["selector"] is JArray selected)
        {
            // A lambda selects instances, not every component in each selected region.
            foreach (var item in selected)
            {
                if (item is not JObject obj || obj["name"] is not JValue { Value: string name })
                {
                    return false;
                }
                matches.Add(name);
            }
            return true;
        }
        if (group["selector"] is JObject selector)
        {
            var filters = selector.Properties().Select(p => (p.Name, Values: GetStrings(p.Value))).ToArray();
            if (filters.Length == 0 || filters.Any(p => p.Values.Count == 0))
            {
                return false;
            }
            matches.UnionWith(regional.Where(stack => filters.All(p =>
                stack.Labels?[p.Name] is JValue { Value: string value } && p.Values.Contains(value))).Select(s => s.Name));
        }
        else if (group["selector"] is not null || (group["stacks"] is not JArray && group["regions"] is not JArray))
        {
            return false;
        }
        if (group["stacks"] is JArray stacks)
        {
            matches.UnionWith(GetStrings(stacks));
        }
        if (group["regions"] is JArray regions)
        {
            var names = GetStrings(regions).ToHashSet(StringComparer.OrdinalIgnoreCase);
            matches.UnionWith(regional.Where(s => s.Region is { } region && names.Contains(region)).Select(s => s.Name));
        }
        return true;
    }

    private static HashSet<string> GetStrings(JToken token) =>
        token is JArray array ? array.OfType<JValue>().Select(v => v.Value).OfType<string>().ToHashSet(StringComparer.Ordinal)
        : token is JValue { Value: string value } ? [value] : [];
}
