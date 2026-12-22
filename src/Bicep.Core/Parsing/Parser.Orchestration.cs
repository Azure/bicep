// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Syntax;

namespace Bicep.Core.Parsing;

public partial class Parser
{
    private StackDeclarationSyntax StackDeclaration(IEnumerable<SyntaxBase> leadingNodes)
    {
        var keyword = ExpectKeyword(LanguageConstants.ComponentKeyword);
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

    private ConfigDeclarationSyntax ConfigDeclaration(IEnumerable<SyntaxBase> leadingNodes)
    {
        var keyword = ExpectKeyword(LanguageConstants.ConfigKeyword);
        var name = IdentifierWithRecovery(b => b.ExpectedOrchestrationIdentifier(keyword.Text), RecoveryFlags.None,
            TokenType.StringComplete, TokenType.StringLeftPiece, TokenType.Assignment, TokenType.NewLine);
        SyntaxBase? provider = null;
        if (!name.IsSkipped && reader.Peek().Type is TokenType.StringComplete or TokenType.StringLeftPiece)
        {
            provider = WithRecovery(
                () => ThrowIfSkipped(InterpolableString, b => b.ExpectedRuleTypeString()),
                RecoveryFlags.None, TokenType.Assignment, TokenType.NewLine);
        }
        var assignment = WithRecovery(Assignment, GetSuppressionFlag(provider ?? name), TokenType.LeftBrace, TokenType.NewLine);
        var newlines = !assignment.IsSkipped && reader.Peek(skipNewlines: true).IsKeyword(LanguageConstants.IfKeyword)
            ? NewLines().ToImmutableArray()
            : [];
        var value = WithRecovery(() =>
        {
            if (reader.Peek().IsKeyword(LanguageConstants.IfKeyword))
            {
                return IfCondition(ExpressionFlags.AllowComplexLiterals, insideForExpression: false);
            }

            if (reader.Peek().Type == TokenType.LeftSquare &&
                reader.PeekAhead(skipNewlines: true) is { } next &&
                next.IsKeyword(LanguageConstants.ForKeyword))
            {
                return ForExpression(ExpressionFlags.AllowComplexLiterals, isResourceOrModuleContext: true);
            }

            return Expression(ExpressionFlags.AllowComplexLiterals);
        }, GetSuppressionFlag(assignment), TokenType.NewLine);

        return new(leadingNodes, keyword, name, provider, assignment, newlines, value);
    }
}
