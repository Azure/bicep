// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;

namespace Bicep.Core.Analyzers.Linter.Rules.Orchestration1P;

public sealed class MaxStagedRolloutsRule : LinterRuleBase
{
    public new const string Code = "max-staged-rollout-rules";

    public MaxStagedRolloutsRule() : base(
        code: Code,
        description: CoreResources.MaxStagedRolloutsRuleDescription,
        category: LinterRuleCategory.Orchestration)
    { }

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.Orchestration1pEnabled || model.TargetScope != ResourceScope.Orchestrator)
        {
            yield break;
        }

        var declarations = model.Root.RuleDeclarations
            .Where(rule => rule.DeclaringRule.TypeString?.TryGetLiteralValue() == "StagedRollout");

        var targets = declarations.GroupBy(rule => rule.DeclaringRule.RolloutTarget is { } target
            ? model.GetSymbolInfo(target) as GroupSymbol : null);
        foreach (var duplicate in targets.SelectMany(group => group.Skip(1)))
        {
            yield return CreateDiagnosticForSpan(diagnosticLevel, duplicate.NameSource.Span);
        }
    }
}
