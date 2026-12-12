// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;

namespace Bicep.Core.Emit;

internal static class OrchestrationSyntaxValidator
{
    public static void Validate(SemanticModel model, IDiagnosticWriter diagnostics)
    {
        if (!model.Features.OrchestrationEnabled)
        {
            return;
        }

        new DeclarationValidator(model.TargetScope, diagnostics).Visit(model.Root.Syntax);

        if (model.TargetScope != ResourceScope.Orchestrator)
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

    private sealed class DeclarationValidator(ResourceScope scope, IDiagnosticWriter diagnostics) : AstVisitor
    {
        public override void VisitStackDeclarationSyntax(StackDeclarationSyntax syntax)
        {
            WriteDiagnostic(syntax.Keyword);
        }

        public override void VisitGroupDeclarationSyntax(GroupDeclarationSyntax syntax)
        {
            WriteDiagnostic(syntax.Keyword);
            base.VisitGroupDeclarationSyntax(syntax);
        }

        public override void VisitRuleDeclarationSyntax(RuleDeclarationSyntax syntax)
        {
            WriteDiagnostic(syntax.Keyword);
        }

        public override void VisitVariableDeclarationSyntax(VariableDeclarationSyntax syntax)
        {
            if (syntax.Keyword.Text == LanguageConstants.ConfigurationKeyword)
            {
                WriteDiagnostic(syntax.Keyword);
            }
        }

        private void WriteDiagnostic(Token keyword) => diagnostics.Write(
            scope == ResourceScope.Orchestrator
                ? DiagnosticBuilder.ForPosition(keyword).OrchestrationDeclarationNotSupported(keyword.Text)
                : DiagnosticBuilder.ForPosition(keyword).SyntaxBlockedWithoutTargetScopeOrchestrator(keyword.Text));
    }
}
