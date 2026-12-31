// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Drawing;
using System.Text;
using System.Web.Services.Description;
using Bicep.Cli.Helpers.Repl;
using Bicep.Cli.Services;
using Bicep.Core;
using Bicep.Core.Parsing;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using PrintHelper = Bicep.Cli.Helpers.Repl.PrintHelper;

namespace Bicep.Cli.UnitTests.Helpers.Repl;

[TestClass]
public class PrintHelperTests
{
    [TestMethod]
    public void PrintInputLine_returns_expected_output()
    {
        var input = "var test = 'foo'";

        var result = PrintHelper.PrintInputLine("> ", input, input.Length);
        AnsiHelper.ReplaceCodes(result).Should().Be(string.Concat(
            "[HideCursor]",
            "[MoveCursorToLineStart]",
            "[ClearToEndOfScreen]",
            "[Gray]> [Reset]var test = 'foo'",
            "[MoveCursorToLineStart]",
            "[MoveCursorRight(2)]",
            "[MoveCursorRight(16)]",
            "[ShowCursor]"));
    }

    [TestMethod]
    public void PrintInputLine_repositions_cursor_across_wrapped_rows()
    {
        var input = "012345678901234567890123456789";

        var result = PrintHelper.PrintInputLine("> ", input, 10, terminalWidth: 20, previousCursorOffset: input.Length);

        AnsiHelper.ReplaceCodes(result).Should().Be(string.Concat(
            "[HideCursor]",
            "[MoveCursorUp(1)]",
            "[MoveCursorToLineStart]",
            "[ClearToEndOfScreen]",
            "[Gray]> [Reset]012345678901234567890123456789",
            "[MoveCursorToLineStart]",
            "[MoveCursorUp(1)]",
            "[MoveCursorRight(12)]",
            "[ShowCursor]"));
    }

    [TestMethod]
    public void PrintWithSyntaxHighlighting_returns_expected_output()
    {
        var compilation = CompilationHelper.Compile("""
            var foo = {
              abc: 'def'
              ghi: 123
            }
            """).Compilation;

        var model = compilation.GetEntrypointSemanticModel();

        var result = PrintHelper.PrintWithSyntaxHighlighting(model, model.SourceFile.ProgramSyntax.ToString());
        AnsiHelper.ReplaceCodes(result).Should().Be("""
            [Gray]var[Reset] [Blue]foo[Reset] = {
              [DarkYellow]abc[Reset]: [Orange]'def'[Reset]
              [DarkYellow]ghi[Reset]: [Orange]123[Reset]
            }
            """);
    }

    [TestMethod]
    public void PrintWithSyntaxHighlighting_highlights_selection_across_tokens_and_plain_text()
    {
        const string sourceText = "var foo = '${bar}123'";
        var compilation = CompilationHelper.Compile(sourceText).Compilation;
        var model = compilation.GetEntrypointSemanticModel();

        // Select "foo = '${b" ([4..14)), spanning a Variable token, plain text, a String token, an Operator token (${), and part of a Variable token.
        var result = PrintHelper.PrintWithSyntaxHighlighting(model, sourceText, selection: new SelectionSpan(4, 10));

        AnsiHelper.ReplaceCodes(result).Should().Be(
            "[Gray]var[Reset] [Blue][Inverse]foo[ResetInverse][Reset][Inverse] = [ResetInverse][Orange][Inverse]'[ResetInverse][Reset][Reset][Inverse]${[ResetInverse][Reset][Blue][Inverse]b[ResetInverse]ar[Reset][Reset]}[Reset][Orange]123'[Reset]");
    }

    [TestMethod]
    public void PrintInputLine_repositions_cursor_correctly_when_content_has_selection_codes()
    {
        var input = $"0123456789{PrintHelper.Inverse}0123456789{PrintHelper.ResetInverse}0123456789";

        var result = PrintHelper.PrintInputLine("> ", input, 10, terminalWidth: 20, previousCursorOffset: 30);

        AnsiHelper.ReplaceCodes(result).Should().Be(string.Concat(
            "[HideCursor]",
            "[MoveCursorUp(1)]",
            "[MoveCursorToLineStart]",
            "[ClearToEndOfScreen]",
            "[Gray]> [Reset]0123456789[Inverse]0123456789[ResetInverse]0123456789",
            "[MoveCursorToLineStart]",
            "[MoveCursorUp(1)]",
            "[MoveCursorRight(12)]",
            "[ShowCursor]"));
    }

    [TestMethod]
    public void PrintWithAnnotations_allows_annotating_highlighted_syntax()
    {
        var sourceText = """
            var foo = {
              abc: def
              ghi: 123,
            }
            """;
        var compilation = CompilationHelper.Compile(sourceText).Compilation;

        var model = compilation.GetEntrypointSemanticModel();
        var highlighted = PrintHelper.PrintWithSyntaxHighlighting(model, model.SourceFile.ProgramSyntax.ToString());

        var result = PrintHelper.PrintWithAnnotations(
            sourceText,
            model.GetAllDiagnostics().Select(x => new PrintHelper.AnnotatedDiagnostic(x)),
            highlighted);

        result = AnsiHelper.ReplaceCodes(result);

        AnsiHelper.ReplaceCodes(result).Should().Be("""
            [Gray]var[Reset] [Blue]foo[Reset] = {
                [DarkYellow]~~~ Variable "foo" is declared but never used.[Reset]
              [DarkYellow]abc[Reset]: [Blue]def[Reset]
                   [Red]~~~ The name "def" does not exist in the current context.[Reset]
              [DarkYellow]ghi[Reset]: [Orange]123[Reset][Reset],[Reset]
                       [Red]^ Unexpected new line character after a comma.[Reset]
            
            """);
    }
}
