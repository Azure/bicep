// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics;
using Bicep.Core.TypeSystem;

namespace Bicep.Core.Emit;

internal static class OrchestrationSyntaxValidator
{
    public static void Validate(SemanticModel model, IDiagnosticWriter diagnostics)
    {
        if (!model.Features.OrchestrationEnabled || model.TargetScope != ResourceScope.Orchestrator)
        {
            return;
        }

        IEnumerable<Token> blockedKeywords = [
            ..model.Root.OutputDeclarations.Select(output => output.DeclaringOutput.Keyword),
            ..model.Root.ResourceDeclarations.Select(resource => resource.DeclaringResource.Keyword),
            ..model.Root.ModuleDeclarations.Select(module => module.DeclaringModule.Keyword),
        ];

        foreach (var keyword in blockedKeywords)
        {
            diagnostics.Write(DiagnosticBuilder.ForPosition(keyword)
                .SyntaxBlockedWithTargetScopeOrchestrator(keyword.Text));
        }
    }
}
