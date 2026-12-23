// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Abstractions;
using System.Text;
using Bicep.Cli.Helpers.Repl;
using Bicep.Core;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.PrettyPrint;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.Text;
using Bicep.IO.Abstraction;
using Newtonsoft.Json.Linq;

namespace Bicep.Cli.Services;

public class ReplEnvironment
{
    private readonly BicepCompiler compiler;
    private readonly IFileExplorer fileExplorer;
    private readonly ReplEvaluator evaluator;

    // The session isn't saved to disk, but it's placed in the current directory, so that configuration is discovered and
    // load functions resolve paths as they would for a Bicep file in that directory.
    private readonly IOUri replFileUri;
    private readonly List<string> history = [];
    private int lastHistoryIndex = -1;

    public ReplEnvironment(
        BicepCompiler compiler,
        IFileSystem fileSystem,
        IFileExplorer fileExplorer)
    {
        this.compiler = compiler;
        this.fileExplorer = fileExplorer;
        this.replFileUri = IOUri.FromFilePath(fileSystem.Path.Combine(fileSystem.Directory.GetCurrentDirectory(), "session.biceprepl"));
        this.evaluator = new(CompileInternal);
    }

    public string HighlightInputLine(
        string prefix,
        string prevLines,
        IReadOnlyList<Rune> lineBuffer,
        int cursorOffset,
        bool printPrevLines,
        int terminalWidth = int.MaxValue,
        int? previousCursorOffset = null,
        SelectionSpan? selection = null)
    {
        var currentLine = string.Concat(lineBuffer);
        var fullContent = $"{prevLines}{currentLine}";
        var lineStart = prevLines.Length;

        var compilation = CompileInternal(fullContent);
        var model = compilation.GetEntrypointSemanticModel();
        var width = lineBuffer.Take(cursorOffset).Sum(r => r.Utf16SequenceLength);
        var contentSelection = GetContentSelection(lineStart, lineBuffer, selection);

        if (printPrevLines)
        {
            var historyHighlighted = PrintHelper.PrintWithSyntaxHighlighting(model, fullContent, 0, contentSelection);

            return PrintHelper.PrintInputLine(prefix, historyHighlighted, width, terminalWidth, previousCursorOffset);
        }

        var highlighted = PrintHelper.PrintWithSyntaxHighlighting(model, fullContent, lineStart, contentSelection);

        return PrintHelper.PrintInputLine(prefix, highlighted, width, terminalWidth, previousCursorOffset);
    }

    private static SelectionSpan? GetContentSelection(int lineStart, IReadOnlyList<Rune> lineBuffer, SelectionSpan? selection)
    {
        if (selection is not { IsEmpty: false } span)
        {
            return null;
        }

        var clampedStart = Math.Clamp(span.Start, 0, lineBuffer.Count);
        var clampedEnd = Math.Clamp(span.End, clampedStart, lineBuffer.Count);
        if (clampedStart == clampedEnd)
        {
            return null;
        }

        var utf16Start = lineStart + lineBuffer.Take(clampedStart).Sum(r => r.Utf16SequenceLength);
        var utf16Length = lineBuffer.Skip(clampedStart).Take(clampedEnd - clampedStart).Sum(r => r.Utf16SequenceLength);

        return new SelectionSpan(utf16Start, utf16Length);
    }

    public string HighlightSyntax(SyntaxBase syntax)
    {
        var context = PrettyPrinterContext.Create(FormattingConfiguration.Default, EmptyDiagnosticLookup.Instance, EmptyDiagnosticLookup.Instance);
        var content = PrettyPrinter.Print(syntax, context);

        return HighlightSyntax(content);
    }

    public string HighlightSyntax(string content)
    {
        var compilation = CompileInternal(content);
        var model = compilation.GetEntrypointSemanticModel();

        return PrintHelper.PrintWithSyntaxHighlighting(model, content);
    }

    public string EvaluateAndGetOutput(string input)
    {
        var result = EvaluateInput(input);

        if (result.Value is { } value)
        {
            return HighlightSyntax(value) + '\n';
        }
        else if (result.AnnotatedDiagnostics.Any())
        {
            return PrintHelper.PrintWithAnnotations(input, result.AnnotatedDiagnostics, HighlightSyntax(input));
        }

        return string.Empty;
    }

    public AnnotatedReplResult EvaluateInput(string input)
    {
        history.Add(input);
        lastHistoryIndex = -1;

        var result = evaluator.Evaluate(input);
        return new(ParseJToken(result.Value), CreateAnnotatedDiagnostics(result.Diagnostics, result.UserText, result.CompiledTextLength));
    }

    public ReplCompletions GetCompletions(string textBeforeCursor)
        => ReplCompletionProvider.GetCompletions(textBeforeCursor, evaluator.CompileWithDeclarations);

    public string? TryGetHistory(bool backwards)
    {
        if (backwards)
        {
            if (lastHistoryIndex <= -1)
            {
                lastHistoryIndex = history.Count - 1;
            }
            else if (lastHistoryIndex > 0)
            {
                lastHistoryIndex--;
            }
            else
            {
                // remain at oldest entry
            }
        }
        else
        {
            if (lastHistoryIndex > -1 && lastHistoryIndex < history.Count - 1)
            {
                lastHistoryIndex++;
            }
            else
            {
                // remain at newest entry
            }
        }

        if (lastHistoryIndex == -1)
        {
            return null;
        }

        return history[lastHistoryIndex].TrimEnd('\n');
    }

    private Compilation CompileInternal(string fullContent)
    {
        var fileHandle = this.fileExplorer.GetFile(this.replFileUri);
        var sourceFile = compiler.SourceFileFactory.CreateBicepReplFile(fileHandle, fullContent);
        var workspace = new ActiveSourceFileSet();
        workspace.UpsertSourceFile(sourceFile);

        return compiler.CreateCompilationWithoutRestore(this.replFileUri, workspace);
    }

    // TODO: There's probably a better way to do this...
    private static IEnumerable<PrintHelper.AnnotatedDiagnostic> CreateAnnotatedDiagnostics(IEnumerable<IDiagnostic> diagnostics, string userText, int compiledTextLength)
    {
        // Calculate the offset where user's text starts in the compiled content
        // User's text is always at the end, so: totalLength - userTextLength = startOffset
        var textOffset = compiledTextLength - userText.Length;

        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Span.Position >= textOffset && diagnostic.Span.Position <= compiledTextLength)
            {
                // A diagnostic that overlaps with the user's text.
                yield return new(diagnostic, () => new TextSpan(diagnostic.Span.Position - textOffset, diagnostic.Span.Length));
            }
            else if (diagnostic.IsError())
            {
                // An error the user didn't type, such as an invalid configuration file, still prevents evaluation, so it's
                // shown at the start of the input.
                yield return new(diagnostic, () => new TextSpan(0, 0));
            }
        }
    }

    [return: NotNullIfNotNull(nameof(value))]
    private static SyntaxBase? ParseJToken(JToken? value)
        => value switch
        {
            JObject jObject => ParseJObject(jObject),
            JArray jArray => ParseJArray(jArray),
            JValue jValue => ParseJValue(jValue),
            null => null,
            _ => throw new NotImplementedException($"Unrecognized token type {value.Type}"),
        };

    private static SyntaxBase ParseJValue(JValue value)
        => value.Type switch
        {
            JTokenType.Integer => SyntaxFactory.CreatePositiveOrNegativeInteger(value.Value<long>()),
            JTokenType.String => SyntaxFactory.CreateStringLiteral(value.ToString()),
            JTokenType.Boolean => SyntaxFactory.CreateBooleanLiteral(value.Value<bool>()),
            // Floats are currently not supported in Bicep, so fallback to string syntax
            JTokenType.Float => SyntaxFactory.CreateStringLiteral(value.ToString(CultureInfo.InvariantCulture)),
            JTokenType.Null => SyntaxFactory.CreateNullLiteral(),
            _ => throw new NotImplementedException($"Unrecognized token type {value.Type}"),
        };

    private static SyntaxBase ParseJArray(JArray jArray)
        => SyntaxFactory.CreateArray(
            jArray.Select(ParseJToken).WhereNotNull());

    private static SyntaxBase ParseJObject(JObject jObject)
        => SyntaxFactory.CreateObject(
            jObject.Properties()
                .Select(x => SyntaxFactory.CreateObjectProperty(x.Name, ParseJToken(x.Value))));

    /// <summary>
    /// Heuristic structural completeness check: ensures bracket/brace/paren balance
    /// and not inside (multi-line) string or interpolation expression.
    /// Not a full parse; parse errors still reported by real parser.
    /// </summary>
    public static ReplBufferState GetBufferState(string text, string currentLine)
    {
        // If line is blank, submit - even if structurally incomplete.
        // This avoids trapping the user in a state where they cannot recover.
        if (string.IsNullOrWhiteSpace(currentLine))
        {
            return new ReplBufferState(
                ShouldSubmit: true,
                IsTypeDeclaration: false);
        }

        var program = new ReplParser(text).Program();

        // Use the existence of skipped trivia to determine whether we have a complete structure.
        var allNodes = SyntaxAggregator.Aggregate(program, x => x is not Token, useCst: true);
        var shouldSubmit = allNodes.Last() is not SkippedTriviaSyntax;

        var finalExpression = program.Children
            .Where(x => x is not Token { Type: TokenType.NewLine })
            .LastOrDefault();

        return new ReplBufferState(
            ShouldSubmit: shouldSubmit,
            IsTypeDeclaration: finalExpression is TypeDeclarationSyntax);
    }

    public static bool ShouldSubmitBuffer(string text, string currentLine)
        => GetBufferState(text, currentLine).ShouldSubmit;
}

public record AnnotatedReplResult(SyntaxBase? Value, IEnumerable<PrintHelper.AnnotatedDiagnostic> AnnotatedDiagnostics);

public record ReplBufferState(bool ShouldSubmit, bool IsTypeDeclaration);
