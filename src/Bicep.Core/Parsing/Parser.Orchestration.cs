// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Syntax;

namespace Bicep.Core.Parsing;

public partial class Parser
{
    private StackDeclarationSyntax StackDeclaration(IEnumerable<SyntaxBase> leadingNodes)
    {
        var keyword = ExpectKeyword(LanguageConstants.StackKeyword);
        var name = IdentifierWithRecovery(b => b.ExpectedOrchestrationIdentifier(keyword.Text), RecoveryFlags.None,
            TokenType.StringComplete, TokenType.StringLeftPiece, TokenType.NewLine);
        var path = WithRecovery(
            () => ThrowIfSkipped(InterpolableString, b => b.ExpectedFilePathString()),
            GetSuppressionFlag(name), TokenType.Assignment, TokenType.NewLine);
        var assignment = WithRecovery(Assignment, GetSuppressionFlag(path), TokenType.LeftBrace, TokenType.NewLine);
        var (newlines, value) = OrchestrationBody(assignment, ExpressionFlags.AllowComplexLiterals);

        return new(leadingNodes, keyword, name, path, assignment, newlines, value);
    }

    private GroupDeclarationSyntax GroupDeclaration(IEnumerable<SyntaxBase> leadingNodes)
    {
        var keyword = ExpectKeyword(LanguageConstants.GroupKeyword);
        var name = IdentifierWithRecovery(b => b.ExpectedOrchestrationIdentifier(keyword.Text), RecoveryFlags.None,
            TokenType.Assignment, TokenType.NewLine);
        var assignment = WithRecovery(Assignment, GetSuppressionFlag(name), TokenType.LeftBrace, TokenType.NewLine);
        var (newlines, value) = OrchestrationBody(assignment,
            ExpressionFlags.AllowComplexLiterals | ExpressionFlags.AllowStackDeclarations);

        return new(leadingNodes, keyword, name, assignment, newlines, value);
    }

    private (ImmutableArray<Token> newlines, SyntaxBase value) OrchestrationBody(SyntaxBase assignment, ExpressionFlags flags)
    {
        var newlines = !assignment.IsSkipped && reader.Peek(skipNewlines: true).IsKeyword(LanguageConstants.IfKeyword)
            ? NewLines().ToImmutableArray()
            : [];
        var value = WithRecovery(() => reader.Peek().Type switch
        {
            TokenType.Identifier when reader.Peek().Text == LanguageConstants.IfKeyword => IfCondition(flags, insideForExpression: false),
            TokenType.LeftBrace => Object(flags),
            TokenType.LeftSquare => ForExpression(flags, isResourceOrModuleContext: true),
            _ => throw new ExpectedTokenException(reader.Peek(), b => b.ExpectBodyStartOrIfOrLoopStart()),
        }, GetSuppressionFlag(assignment), TokenType.NewLine);

        return (newlines, value);
    }

    private RuleDeclarationSyntax RuleDeclaration(IEnumerable<SyntaxBase> leadingNodes)
    {
        var keyword = ExpectKeyword(LanguageConstants.RuleKeyword);
        var name = IdentifierWithRecovery(b => b.ExpectedOrchestrationIdentifier(keyword.Text), RecoveryFlags.None,
            TokenType.StringComplete, TokenType.StringLeftPiece, TokenType.NewLine);
        var type = WithRecovery(
            () => ThrowIfSkipped(InterpolableString, b => b.ExpectedRuleTypeString()),
            GetSuppressionFlag(name), TokenType.Assignment, TokenType.NewLine);
        var assignment = WithRecovery(Assignment, GetSuppressionFlag(type), TokenType.LeftBrace, TokenType.NewLine);
        var value = WithRecovery(() => reader.Peek().IsKeyword(LanguageConstants.IfKeyword)
            ? IfCondition(ExpressionFlags.AllowComplexLiterals, insideForExpression: false)
            : Expression(ExpressionFlags.AllowComplexLiterals), GetSuppressionFlag(assignment), TokenType.NewLine);

        return new(leadingNodes, keyword, name, type, assignment, value);
    }

    private VariableDeclarationSyntax ConfigurationDeclaration(IEnumerable<SyntaxBase> leadingNodes)
    {
        var keyword = ExpectKeyword(LanguageConstants.ConfigurationKeyword);
        var name = IdentifierWithRecovery(b => b.ExpectedOrchestrationIdentifier(keyword.Text), RecoveryFlags.None,
            TokenType.Assignment, TokenType.NewLine);
        var assignment = WithRecovery(Assignment, GetSuppressionFlag(name), TokenType.NewLine);
        var value = WithRecovery(() => Expression(ExpressionFlags.AllowComplexLiterals), GetSuppressionFlag(assignment), TokenType.NewLine);

        return new(leadingNodes, keyword, name, null, assignment, value);
    }
}
