// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using static Bicep.Core.Emit.OrchestrationEvaluator;

namespace Bicep.Core.Analyzers.Linter.Rules.Orchestration1P;

public sealed class StackDependenciesRule : LinterRuleBase
{
    public new const string Code = "stack-dependencies";

    public StackDependenciesRule() : base(Code, CoreResources.StackDependenciesDescription, LinterRuleCategory.Orchestration)
    { }

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.Orchestration1pEnabled || TryGetTopology(model) is not { Graph: { } graph })
        {
            yield break;
        }

        TextSpan Location(Instance instance) => model.Root.UsingDeclarationSyntax is { } usingSyntax
            ? instance.Input?.Span ?? usingSyntax.Path.Span
            : instance.Stack.DeclaringStack.TryGetBody()?.TryGetPropertyByName("requires")?.Value.Span ?? instance.Stack.NameSource.Span;

        var postRegional = graph.PostRegional.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var byName = graph.Regional.Concat(graph.PostRegional).ToDictionary(s => s.Name, StringComparer.Ordinal);

        if (graph.PostRegional.FirstOrDefault() is { } first)
        {
            var regions = new HashSet<string?>(StringComparer.OrdinalIgnoreCase) { first.Region };
            foreach (var other in graph.PostRegional)
            {
                if (regions.Add(other.Region))
                {
                    yield return CreateDiagnostic(diagnosticLevel, Location(other),
                        string.Format(CoreResources.StackDependenciesRegions, first.Name, first.Region, other.Name, other.Region));
                }
            }
        }

        HashSet<string> Prerequisites(Instance instance) => instance.Dependencies
            .Where(name => postRegional.Contains(name) == postRegional.Contains(instance.Name))
            .Select(name => byName[name].Stack.SymbolicName)
            .Concat(instance.LocalCollections)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var declaration in graph.Regional.Concat(graph.PostRegional).GroupBy(s => s.Stack))
        {
            if (declaration.Count() < 2)
            {
                continue;
            }

            var regional = declaration.First();
            if (!postRegional.Contains(regional.Name) && declaration.FirstOrDefault(s => postRegional.Contains(s.Name)) is { } later)
            {
                yield return CreateDiagnostic(diagnosticLevel, Location(later),
                    string.Format(CoreResources.StackDependenciesPhases, regional.Name, later.Name));
                continue;
            }

            // A skipped prerequisite can move a later instance ahead of the first in dependency order.
            var instances = declaration.OrderBy(s => s.Index).ToArray();
            var baseline = instances[0];
            var expected = Prerequisites(baseline);
            foreach (var instance in instances.Skip(1))
            {
                var actual = Prerequisites(instance);
                if (!expected.SetEquals(actual))
                {
                    var difference = expected.Except(actual).Concat(actual.Except(expected)).Order(StringComparer.Ordinal);
                    yield return CreateDiagnostic(diagnosticLevel, Location(instance),
                        string.Format(CoreResources.StackDependenciesMismatch, baseline.Name, instance.Name, string.Join(", ", difference)));
                }
            }
        }
    }
}
