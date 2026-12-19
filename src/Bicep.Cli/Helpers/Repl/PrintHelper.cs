// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text;
using Bicep.Cli.Helpers.WhatIf; // TODO: Move the usages (namely colorization helpers) to a common namespace
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Highlighting;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Newtonsoft.Json.Linq;

namespace Bicep.Cli.Helpers.Repl;

public class PrintHelper
{
    public const string MoveCursorToLineStart = "\r";
    public const string ClearToEndOfScreen = "\u001b[0J";
    public const string HideCursor = "\u001b[?25l";
    public const string ShowCursor = "\u001b[?25h";
    public const string Inverse = "\u001b[7m";
    public const string ResetInverse = "\u001b[27m";
    public static string MoveCursorRight(int count) => count > 0 ? $"\u001b[{count}C" : string.Empty;
    public static string MoveCursorUp(int count) => count > 0 ? $"\u001b[{count}A" : string.Empty;

    public class AnnotatedDiagnostic : IPositionable
    {
        // TODO: Rethink this
        public AnnotatedDiagnostic(IDiagnostic diagnostic, Func<TextSpan>? narrowSpan = null)
        {
            Span = narrowSpan?.Invoke() ?? diagnostic.Span;
            Diagnostic = diagnostic;
        }

        public TextSpan Span { get; }
        public IDiagnostic Diagnostic { get; }
    }

    public static string PrintWithAnnotations(string text, IEnumerable<AnnotatedDiagnostic> annotations, string? fileTextToPrint = null)
        => PrintWithAnnotations(text, TextCoordinateConverter.GetLineStarts(text), annotations, fileTextToPrint);

    public static string PrintWithAnnotations(string fileText, ImmutableArray<int> lineStarts, IEnumerable<AnnotatedDiagnostic> annotations, string? fileTextToPrint = null)
    {
        var annotationPositions = annotations.ToDictionary(
            x => x,
            x => TextCoordinateConverter.GetPosition(lineStarts, x.Span.Position));

        if (annotationPositions.Count == 0)
        {
            return string.Empty;
        }

        var outputBuilder = new ColoredStringBuilder();

        var linesToPrint = StringUtils.SplitOnNewLine(fileTextToPrint ?? fileText).ToArray();

        var annotationsByLine = annotationPositions.ToLookup(x => x.Value.line, x => x.Key);

        var minLine = annotationPositions.Values.Aggregate(int.MaxValue, (min, curr) => Math.Min(curr.line, min));
        var maxLine = annotationPositions.Values.Aggregate(0, (max, curr) => Math.Max(curr.line, max)) + 1;

        minLine = Math.Max(0, minLine);
        maxLine = Math.Min(lineStarts.Length, maxLine);

        for (var i = minLine; i < maxLine; i++)
        {
            var gutterOffset = 0;
            outputBuilder.Append(linesToPrint[i]);
            outputBuilder.Append('\n');

            var annotationsToDisplay = annotationsByLine[i].OrderBy(x => annotationPositions[x].character);
            foreach (var annotation in annotationsToDisplay)
            {
                var color = annotation.Diagnostic.Level switch
                {
                    DiagnosticLevel.Error => Color.Red,
                    DiagnosticLevel.Warning => Color.DarkYellow,
                    _ => Color.Reset,
                };

                var position = annotationPositions[annotation];
                outputBuilder.Append(new string(' ', gutterOffset + position.character));

                using (outputBuilder.NewColorScope(color))
                {
                    switch (annotation.Span.Length)
                    {
                        case 0:
                            outputBuilder.Append('^');
                            break;
                        case int x:
                            outputBuilder.Append(new string('~', x));
                            break;
                    }

                    outputBuilder.Append(' ');
                    outputBuilder.Append(annotation.Diagnostic.Message);
                }
                outputBuilder.Append('\n');
            }
        }

        return outputBuilder.ToString();
    }

    public static string PrintWithSyntaxHighlighting(SemanticModel model, string fullContent, int startPosition = 0, SelectionSpan? selection = null)
    {
        var tokens = SemanticTokenVisitor.Build(model);
        var overlapping = tokens
            .Where(x => x.Positionable.IsOverlapping(startPosition) || x.Positionable.IsOnOrAfter(startPosition))
            .OrderBy(x => x.Positionable.GetPosition());

        var normalizedSelection = NormalizeSelection(selection, startPosition, fullContent.Length);

        var outputSb = new StringBuilder();
        var cursor = startPosition;
        foreach (var token in overlapping)
        {
            var tokenPosition = token.Positionable.GetPosition();
            if (cursor < tokenPosition)
            {
                AppendSegment(outputSb, fullContent, cursor, tokenPosition, color: null, normalizedSelection);
            }

            var tokenStart = Math.Max(cursor, tokenPosition);
            var tokenEnd = token.Positionable.GetEndPosition();

            AppendSegment(outputSb, fullContent, tokenStart, tokenEnd, GetSyntaxColor(token), normalizedSelection);
            cursor = tokenEnd;
        }

        if (cursor < fullContent.Length)
        {
            AppendSegment(outputSb, fullContent, cursor, fullContent.Length, color: null, normalizedSelection);
        }

        return outputSb.ToString();
    }

    private static SelectionSpan? NormalizeSelection(SelectionSpan? selection, int minPosition, int maxPosition)
    {
        if (selection is not { IsEmpty: false } span)
        {
            return null;
        }

        var start = Math.Clamp(span.Start, minPosition, maxPosition);
        var end = Math.Clamp(span.End, start, maxPosition);

        return start < end ? new SelectionSpan(start, end - start) : null;
    }

    private static void AppendSegment(
        StringBuilder outputSb,
        string fullContent,
        int segmentStart,
        int segmentEnd,
        Color? color,
        SelectionSpan? selection)
    {
        if (color is not null)
        {
            outputSb.Append(color);
        }

        if (segmentStart < segmentEnd)
        {
            if (selection is { } span && segmentStart < span.End && span.Start < segmentEnd)
            {
                var selectedStart = Math.Max(segmentStart, span.Start);
                var selectedEnd = Math.Min(segmentEnd, span.End);

                if (segmentStart < selectedStart)
                {
                    outputSb.Append(fullContent, segmentStart, selectedStart - segmentStart);
                }

                outputSb.Append(Inverse);
                outputSb.Append(fullContent, selectedStart, selectedEnd - selectedStart);
                outputSb.Append(ResetInverse);

                if (selectedEnd < segmentEnd)
                {
                    outputSb.Append(fullContent, selectedEnd, segmentEnd - selectedEnd);
                }
            }
            else
            {
                outputSb.Append(fullContent, segmentStart, segmentEnd - segmentStart);
            }
        }

        if (color is not null)
        {
            outputSb.Append(Color.Reset);
        }
    }

    public static string PrintInputLine(string prefix, string content, int cursorOffset, int terminalWidth = int.MaxValue, int? previousCursorOffset = null)
    {
        var output = new StringBuilder();

        output.Append(HideCursor);

        // Return to the first physical row occupied by the previous rendering before clearing and repainting.
        var previousCursorPosition = prefix.Length + (previousCursorOffset ?? cursorOffset);
        output.Append(MoveCursorUp(previousCursorPosition / terminalWidth));
        output.Append(MoveCursorToLineStart);
        output.Append(ClearToEndOfScreen);

        output.Append(ColoredStringBuilder.Colorize(prefix, Color.Gray));
        output.Append(content);

        output.Append(MoveCursorToLineStart);
        if (!content.Contains('\n'))
        {
            // Repainting leaves the cursor on the final wrapped row, so move up before restoring an earlier cursor position.
            var contentLength = AnsiHelper.RemoveCodes(content).Length;
            var endRow = (prefix.Length + contentLength) / terminalWidth;
            var cursorPosition = prefix.Length + cursorOffset;
            var cursorRow = cursorPosition / terminalWidth;

            if (endRow == 0)
            {
                output.Append(MoveCursorRight(prefix.Length));
                output.Append(MoveCursorRight(cursorOffset));
            }
            else
            {
                output.Append(MoveCursorUp(endRow - cursorRow));
                output.Append(MoveCursorRight(cursorPosition % terminalWidth));
            }
        }
        else
        {
            output.Append(MoveCursorRight(cursorOffset));
        }

        output.Append(ShowCursor);

        return output.ToString();
    }

    private static Color GetSyntaxColor(SemanticToken token) => token.TokenType switch
    {
        SemanticTokenType.Operator => Color.Reset,
        SemanticTokenType.Comment => Color.Green,
        SemanticTokenType.Keyword => Color.Gray,
        SemanticTokenType.Variable => Color.Blue,
        SemanticTokenType.Function => Color.Blue,
        SemanticTokenType.Type => Color.Purple,
        SemanticTokenType.Property => Color.DarkYellow,
        SemanticTokenType.TypeParameter => Color.DarkYellow,
        SemanticTokenType.String => Color.Orange,
        SemanticTokenType.Number => Color.Orange,
        _ => Color.Reset,
    };
}
