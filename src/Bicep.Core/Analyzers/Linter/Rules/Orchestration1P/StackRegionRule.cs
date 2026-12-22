// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;

namespace Bicep.Core.Analyzers.Linter.Rules.Orchestration1P;

public sealed class StackRegionRule : LinterRuleBase
{
    public new const string Code = "stack-region";

    public StackRegionRule() : base(Code, CoreResources.StackRegionRuleDescription, LinterRuleCategory.Orchestration)
    { }

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.Orchestration1pEnabled)
        {
            yield break;
        }

        if (model.SourceFile is BicepFile && model.TargetScope == ResourceScope.Orchestrator)
        {
            foreach (var stack in model.Root.AllStackDeclarations)
            {
                if (stack.DeclaringStack.Value is not ObjectSyntax body ||
                    stack.DeclaringGroup is { Value: not ObjectSyntax })
                {
                    continue;
                }

                var region = body.TryGetPropertyByName("region")?.Value;
                if (region is StringSyntax text && text.TryGetLiteralValue() is { } literal && string.IsNullOrWhiteSpace(literal))
                {
                    yield return CreateDiagnostic(diagnosticLevel, region?.Span ?? stack.NameSource.Span,
                        string.Format(CoreResources.StackRegionRequired, stack.SymbolicName));
                }
            }
        }

        if (model.Root.UsingDeclarationSyntax is not { } usingSyntax || OrchestrationEvaluator.TryGetTopology(model) is not { } topology)
        {
            yield break;
        }

        foreach (var instances in topology.Instances.GroupBy(instance => (instance.Stack, instance.InnerPath)))
        {
            var stack = instances.Key.Stack;
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var instance in instances)
            {
                if (instance.Region is null)
                {
                    continue;
                }
                var span = instance.Input?.Span ?? usingSyntax.Path.Span;
                if (string.IsNullOrWhiteSpace(instance.Region))
                {
                    yield return CreateDiagnostic(diagnosticLevel, span,
                        string.Format(CoreResources.StackRegionRequired, stack.SymbolicName));
                }
                else if (!seen.TryAdd(instance.Region, instance.Index))
                {
                    yield return CreateDiagnostic(diagnosticLevel, span,
                        string.Format(CoreResources.StackRegionDuplicate, stack.SymbolicName, seen[instance.Region], instance.Index));
                }
            }
        }
    }
}
