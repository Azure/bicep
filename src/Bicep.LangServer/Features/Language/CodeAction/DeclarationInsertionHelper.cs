// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Extensions;
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;

namespace Bicep.LanguageServer.Features.Language.CodeAction;

internal static class DeclarationInsertionHelper
{
    public static (int offset, bool insertNewlineBefore, bool insertNewlineAfter) FindOffsetToInsertNewDeclaration(
        BicepSourceFile sourceFile,
        StatementSyntax extractionStatement,
        int extractionOffset,
        Type declarationSyntaxType)
    {
        var lineStarts = sourceFile.LineStarts;
        var extractionLine = TextCoordinateConverter.GetPosition(lineStarts, extractionOffset).line;

        var existingDeclarationStatement = sourceFile.ProgramSyntax.Children.OfType<StatementSyntax>()
            .Where(s => s.GetType() == declarationSyntaxType)
            .Where(s => s.Span.Position < extractionOffset)
            .OrderByDescending(s => s.Span.Position)
            .FirstOrDefault();

        if (existingDeclarationStatement is { })
        {
            int existingDeclarationLine = TextCoordinateConverter.GetPosition(lineStarts, existingDeclarationStatement.GetEndPosition()).line;
            var insertionLine = existingDeclarationLine + 1;
            var (addBlankBefore, addBlankAfter) = ShouldAddBlankLines(sourceFile, existingDeclarationStatement);
            return (TextCoordinateConverter.GetOffset(lineStarts, insertionLine, 0), addBlankBefore, addBlankAfter);
        }

        var extractionStatementFirstLine = GetFirstLineOfStatementIncludingComments(lineStarts, sourceFile.ProgramSyntax, extractionStatement);
        var extractionLineHasNewlineBefore = IsFirstLine(extractionStatementFirstLine) ||
            CheckLineContent(lineStarts, sourceFile.ProgramSyntax, extractionStatementFirstLine - 1) is (false, false);

        return (TextCoordinateConverter.GetOffset(lineStarts, extractionLine, 0), false, extractionLineHasNewlineBefore);
    }

    public static (bool hasContent, bool hasComments) CheckLineContent(
        IReadOnlyList<int> lineStarts,
        SyntaxBase programSyntax,
        int line)
    {
        var lineSpan = TextCoordinateConverter.GetLineSpan(lineStarts, programSyntax.GetEndPosition(), line);
        var visitor = new CheckContentVisitor(lineSpan);
        programSyntax.Accept(visitor);
        return (visitor.HasContent, visitor.HasComments);
    }

    public static int GetFirstLineOfStatementIncludingComments(
        IReadOnlyList<int> lineStarts,
        ProgramSyntax programSyntax,
        StatementSyntax statementSyntax)
    {
        var statementStartLine = TextCoordinateConverter.GetPosition(lineStarts, statementSyntax.Span.Position).line;

        for (int line = statementStartLine; line >= 1; --line)
        {
            var (hasContent, hasComments) = CheckLineContent(lineStarts, programSyntax, line - 1);
            if (hasComments && !hasContent)
            {
                continue;
            }

            return line;
        }

        return 0;
    }

    private static bool IsFirstLine(int line) => line == 0;

    private static bool IsLastLine(IReadOnlyList<int> lineStarts, int line) => line >= lineStarts.Count - 1;

    private static bool IsLineEmpty(IReadOnlyList<int> lineStarts, SyntaxBase programSyntax, int line) =>
        CheckLineContent(lineStarts, programSyntax, line) is (false, false);

    private static (bool addBefore, bool addAfter) ShouldAddBlankLines(BicepSourceFile sourceFile, StatementSyntax statementSyntax)
    {
        var lineStarts = sourceFile.LineStarts;
        var startingLine = GetFirstLineOfStatementIncludingComments(lineStarts, sourceFile.ProgramSyntax, statementSyntax);
        var endingLine = TextCoordinateConverter.GetPosition(lineStarts, statementSyntax.GetEndPosition()).line;

        bool? hasBlankLineBefore = IsFirstLine(startingLine) ? null : IsLineEmpty(lineStarts, sourceFile.ProgramSyntax, startingLine - 1);
        bool? hasBlankLineAfter = IsLastLine(lineStarts, endingLine) ? null : IsLineEmpty(lineStarts, sourceFile.ProgramSyntax, endingLine + 1);

        bool addBefore = hasBlankLineBefore ?? hasBlankLineAfter ?? true;
        bool addAfter = hasBlankLineAfter is null;

        return (addBefore, addAfter);
    }

    private sealed class CheckContentVisitor(TextSpan span) : CstVisitor
    {
        public bool HasContent { get; private set; }
        public bool HasComments { get; private set; }

        public override void VisitSyntaxTrivia(SyntaxTrivia syntaxTrivia)
        {
            if (!HasComments &&
                TextSpan.AreOverlapping(span, syntaxTrivia.Span) &&
                syntaxTrivia.Type is SyntaxTriviaType.SingleLineComment or SyntaxTriviaType.MultiLineComment)
            {
                HasComments = true;
            }
        }

        protected override void VisitInternal(SyntaxBase node)
        {
            if ((HasComments && HasContent) || !TextSpan.AreOverlapping(span, node.GetSpanIncludingTrivia()))
            {
                return;
            }

            if (!HasContent && node is Token token && token.Text.Trim().Length > 0)
            {
                HasContent = true;
            }

            base.VisitInternal(node);
        }
    }
}
