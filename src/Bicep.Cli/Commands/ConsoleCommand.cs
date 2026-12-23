// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text;
using Bicep.Cli.Arguments;
using Bicep.Cli.Constants;
using Bicep.Cli.Helpers.Repl;
using Bicep.Cli.Helpers.WhatIf;
using Bicep.Cli.Services;
using Bicep.Core;
using Bicep.Core.Diagnostics;
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.Syntax;
using Bicep.Core.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Spectre.Console;
using static System.ConsoleKey;
using Color = Bicep.Cli.Helpers.WhatIf.Color;

namespace Bicep.Cli.Commands;

/// <summary>
/// Minimal interactive console
/// Supports multi-line input: enter expressions or variable declarations.
/// Input is submitted automatically when structurally complete, or by entering a blank line once complete.
/// </summary>
public class ConsoleCommand(
    IOContext io,
    BicepVersionInfo bicepVersion,
    ReplEnvironment replEnvironment,
    ClipboardHelper clipboard) : ICommand
{
    private const string FirstLinePrefix = "> ";
    private const string Indentation = "  ";

    private Rune ReadRune(char firstChar)
        => ReadRune(firstChar, () => Console.ReadKey(intercept: true).KeyChar);

    internal static Command CreateCommand(CommandLineBuilderContext context)
    {
        var configOption = CommonOptions.Config();
        var command = new Command(CommandNames.Console, "Opens an interactive Bicep console.")
        {
            configOption,
        };

        command.SetAction((result, ct) => context.RunCommandAsync(
            result.GetValue(configOption),
            () => context.GetCommand<ConsoleCommand>().RunAsync(new ConsoleArguments())));

        return command;
    }

    private Rune ReadRune(char firstChar, Func<char> readNextChar)
    {
        if (char.IsHighSurrogate(firstChar))
        {
            var secondChar = readNextChar();
            return new Rune(char.ConvertToUtf32(firstChar, secondChar));
        }

        return new Rune(firstChar);
    }

    private IEnumerable<Rune> GetRunes(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            yield return ReadRune(text[i], () => text[++i]);
        }
    }

    public async Task<int> RunAsync(ConsoleArguments args)
    {
        if (io.Input.IsRedirected)
        {
            // Read all input from stdin if redirected (via pipe or file redirection)
            var input = await io.Input.Reader.ReadToEndAsync();

            if (string.IsNullOrWhiteSpace(input))
            {
                return 0;
            }

            // Handle input line by line (to support multi-line strings)
            var outputBuilder = new StringBuilder();
            var inputBuffer = new StringBuilder();
            var pendingTypeContinuationRedirected = false;

            using var reader = new StringReader(input);
            while (await reader.ReadLineAsync() is { } line)
            {
                if (pendingTypeContinuationRedirected && !IsTypeContinuationLine(line))
                {
                    outputBuilder.Append(EvaluateAndClearBuffer(inputBuffer));
                    pendingTypeContinuationRedirected = false;

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }
                }

                inputBuffer.Append(line);
                inputBuffer.Append('\n');

                var current = inputBuffer.ToString();
                var bufferState = ReplEnvironment.GetBufferState(current, line);
                if (bufferState.ShouldSubmit)
                {
                    if (bufferState.IsTypeDeclaration)
                    {
                        pendingTypeContinuationRedirected = true;
                    }
                    else
                    {
                        outputBuilder.Append(EvaluateAndClearBuffer(inputBuffer));
                        pendingTypeContinuationRedirected = false;
                    }
                }
            }

            if (inputBuffer.Length > 0)
            {
                outputBuilder.Append(EvaluateAndClearBuffer(inputBuffer));
            }

            var output = outputBuilder.ToString();
            if (io.Output.IsRedirected)
            {
                output = AnsiHelper.RemoveCodes(output);
            }
            await io.Output.Writer.WriteAsync(output);
            return 0;
        }

        await io.Output.Writer.WriteLineAsync($"Bicep Console version {bicepVersion}");
        await io.Output.Writer.WriteLineAsync("Type 'help' for available commands, press ESC or CTRL+C to quit.");
        await io.Output.Writer.WriteLineAsync("Multi-line input supported.");
        await io.Output.Writer.WriteLineAsync(string.Empty);

        Console.TreatControlCAsInput = true;

        var buffer = new StringBuilder();
        var pendingTypeContinuation = false;

        while (true)
        {
            if (await ReadLine(buffer) is not { } inputLine)
            {
                break;
            }

            var rawLine = inputLine.Text;
            if (pendingTypeContinuation && !IsTypeContinuationLine(rawLine))
            {
                await io.Output.Writer.WriteAsync(EvaluateAndClearBuffer(buffer));
                pendingTypeContinuation = false;

                if (string.IsNullOrWhiteSpace(rawLine))
                {
                    continue;
                }
            }

            if (buffer.Length == 0)
            {
                if (rawLine.Equals("exit", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (rawLine.Equals("clear", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Clear();
                    continue;
                }

                if (rawLine.Equals("help", StringComparison.OrdinalIgnoreCase))
                {
                    await io.Output.Writer.WriteLineAsync("Enter expressions or 'var name = <expr>'. Multi-line supported until structure closes.");
                    await io.Output.Writer.WriteLineAsync("Press TAB to complete a name, and TAB or SHIFT+TAB to cycle through the matches.");
                    await io.Output.Writer.WriteLineAsync("Commands: exit, clear");
                    continue;
                }
            }

            buffer.Append(rawLine);
            buffer.Append('\n');

            var current = buffer.ToString();

            var bufferState = ReplEnvironment.GetBufferState(current, rawLine);
            if (bufferState.ShouldSubmit)
            {
                if (bufferState.IsTypeDeclaration && ShouldWaitForTypeContinuation(inputLine))
                {
                    pendingTypeContinuation = true;
                }
                else
                {
                    pendingTypeContinuation = false;
                    await io.Output.Writer.WriteAsync(EvaluateAndClearBuffer(buffer));
                }
            }
        }

        return 0;
    }

    private string EvaluateAndClearBuffer(StringBuilder buffer)
    {
        var current = buffer.ToString();
        buffer.Clear();

        return replEnvironment.EvaluateAndGetOutput(current);
    }

    private static bool IsTypeContinuationLine(string line)
        => line.TrimStart().StartsWith('|');

    private static bool ShouldWaitForTypeContinuation(InputLine inputLine)
        => inputLine.HasBufferedInputAfterEnter ||
            (IsTypeContinuationLine(inputLine.Text) && !inputLine.StartedWithBufferedInput);

    private readonly record struct InputLine(string Text, bool StartedWithBufferedInput, bool HasBufferedInputAfterEnter);

    private async Task<bool> PrintHistory(StringBuilder buffer, LineEditor editor, bool backwards, int previousCursorOffset)
    {
        if (replEnvironment.TryGetHistory(backwards) is not { } history)
        {
            return false;
        }

        var prevBufferLineCount = buffer.ToString().Count(x => x == '\n');
        buffer.Clear();

        var finalNewline = history.LastIndexOf('\n');
        var lineStart = finalNewline > -1 ? finalNewline + 1 : 0;

        buffer.Append(history[..lineStart]);
        editor.Reset(GetRunes(history[lineStart..]));

        var output = replEnvironment.HighlightInputLine(FirstLinePrefix, buffer.ToString(), editor.Buffer, editor.Cursor, printPrevLines: true, Console.WindowWidth, previousCursorOffset);
        await io.Output.Writer.WriteAsync(PrintHelper.MoveCursorUp(prevBufferLineCount));
        await io.Output.Writer.WriteAsync(output);
        return true;
    }

    /// <summary>
    /// Prints a warning below the current input, then repeats the input underneath it so that editing can continue.
    /// </summary>
    private async Task PrintWarning(string message, StringBuilder buffer, LineEditor editor, int previousCursorOffset)
    {
        var prevLines = buffer.ToString();

        // Leave the existing input on screen without the highlight, with the cursor after its last wrapped row.
        await io.Output.Writer.WriteAsync(
            replEnvironment.HighlightInputLine(GetPrefix(buffer), prevLines, editor.Buffer, editor.Buffer.Count, printPrevLines: false, Console.WindowWidth, previousCursorOffset));
        await io.Output.Writer.WriteAsync($"\n{ColoredStringBuilder.Colorize(message, Color.DarkYellow)}\n");

        if (prevLines.Length > 0)
        {
            // History navigation expects the previous lines to be directly above the current one.
            await io.Output.Writer.WriteAsync(
                replEnvironment.HighlightInputLine(FirstLinePrefix, prevLines, [], 0, printPrevLines: true, Console.WindowWidth));
        }

        await io.Output.Writer.WriteAsync(
            replEnvironment.HighlightInputLine(GetPrefix(buffer), prevLines, editor.Buffer, editor.Cursor, printPrevLines: false, Console.WindowWidth, previousCursorOffset: 0, editor.Selection));
    }

    /// <summary>
    /// Starts completing the name before the cursor, or handles a tab that isn't a request for completions.
    /// </summary>
    private CompletionCycle? StartCompletion(StringBuilder buffer, LineEditor editor, bool backwards)
    {
        editor.ClearSelection();

        var lineBeforeCursor = string.Concat(editor.Buffer.Take(editor.Cursor));
        if (string.IsNullOrWhiteSpace(lineBeforeCursor))
        {
            if (!backwards)
            {
                editor.ReplaceBeforeCursor(0, Indentation);
            }
            return null;
        }

        return new(editor, replEnvironment.GetCompletions(buffer.ToString() + lineBeforeCursor));
    }

    private string GetPrefix(StringBuilder buffer)
        => buffer.Length == 0 ? FirstLinePrefix : "";

    private async Task<InputLine?> ReadLine(StringBuilder buffer)
    {
        await io.Output.Writer.WriteAsync(GetPrefix(buffer));

        var editor = new LineEditor();
        var startedWithBufferedInput = Console.KeyAvailable;
        CompletionCycle? completionCycle = null;

        while (true)
        {
            var keyInfo = Console.ReadKey(intercept: true);
            var previousCursorOffset = editor.Buffer.Take(editor.Cursor).Sum(rune => rune.Utf16SequenceLength);

            if (keyInfo.Key != Tab)
            {
                completionCycle = null;
            }

            switch ((keyInfo.Modifiers, keyInfo.Key))
            {
                case (_, UpArrow) or (_, DownArrow):
                    // History navigation re-renders the whole line itself, so skip the redraw below when it handled the key.
                    if (await PrintHistory(buffer, editor, backwards: keyInfo.Key == UpArrow, previousCursorOffset))
                    {
                        continue;
                    }
                    break;

                case (ConsoleModifiers.Control | ConsoleModifiers.Shift, LeftArrow)
                    or (ConsoleModifiers.Alt | ConsoleModifiers.Shift, LeftArrow)
                    or (ConsoleModifiers.Alt | ConsoleModifiers.Shift, B):
                    editor.MoveToWordBoundary(-1, extendSelection: true);
                    break;

                // referenced from how NodeJS REPL handles jumping between words for MacOS:
                // https://github.com/nodejs/node/blob/0e2126d8b1c0eb93b105ac53c0939908392cbb42/lib/internal/readline/interface.js#L1435-L1445
                // Option key in MacOS maps to Alt
                case (ConsoleModifiers.Control, LeftArrow) or (ConsoleModifiers.Alt, B):
                    editor.MoveToWordBoundary(-1);
                    break;

                case (ConsoleModifiers.Shift, LeftArrow):
                    editor.MoveLeft(extendSelection: true);
                    break;

                case (_, LeftArrow):
                    editor.MoveLeft();
                    break;

                case (ConsoleModifiers.Control | ConsoleModifiers.Shift, RightArrow)
                    or (ConsoleModifiers.Alt | ConsoleModifiers.Shift, RightArrow)
                    or (ConsoleModifiers.Alt | ConsoleModifiers.Shift, F):
                    editor.MoveToWordBoundary(+1, extendSelection: true);
                    break;

                // referenced from how NodeJS REPL handles jumping between words for MacOS:
                // https://github.com/nodejs/node/blob/0e2126d8b1c0eb93b105ac53c0939908392cbb42/lib/internal/readline/interface.js#L1435-L1445
                // Option key in MacOS maps to Alt
                case (ConsoleModifiers.Control, RightArrow) or (ConsoleModifiers.Alt, F):
                    editor.MoveToWordBoundary(+1);
                    break;

                case (ConsoleModifiers.Shift, RightArrow):
                    editor.MoveRight(extendSelection: true);
                    break;

                case (_, RightArrow):
                    editor.MoveRight();
                    break;

                case (ConsoleModifiers.Shift, Home):
                    editor.MoveToStart(extendSelection: true);
                    break;

                case (_, Home):
                    editor.MoveToStart();
                    break;

                case (ConsoleModifiers.Shift, End):
                    editor.MoveToEnd(extendSelection: true);
                    break;

                case (_, End):
                    editor.MoveToEnd();
                    break;

                case (ConsoleModifiers.Control, A):
                    editor.SelectAll();
                    break;

                case (_, Enter):
                    if (editor.Selection is not null)
                    {
                        editor.MoveToEnd();
                        await io.Output.Writer.WriteAsync(
                            replEnvironment.HighlightInputLine(GetPrefix(buffer), buffer.ToString(), editor.Buffer, editor.Cursor, printPrevLines: false, Console.WindowWidth, previousCursorOffset));
                    }
                    await io.Output.Writer.FlushAsync();
                    await io.Output.Writer.WriteAsync("\n");
                    return new(string.Concat(editor.Buffer), startedWithBufferedInput, Console.KeyAvailable);

                // A tab followed by more input was most likely pasted, so keep it as is.
                case (0, Tab) when completionCycle is null && Console.KeyAvailable:
                    editor.Insert(new Rune('\t'));
                    break;

                case (_, Tab):
                    var backwards = keyInfo.Modifiers.HasFlag(ConsoleModifiers.Shift);
                    completionCycle ??= StartCompletion(buffer, editor, backwards);
                    if (backwards)
                    {
                        completionCycle?.MovePrevious();
                    }
                    else
                    {
                        completionCycle?.MoveNext();
                    }
                    break;

                case (_, Backspace):
                    editor.Backspace();
                    break;

                case (_, Delete):
                    editor.Delete();
                    break;

                case (ConsoleModifiers.Control, Z):
                    editor.Undo();
                    break;

                case (ConsoleModifiers.Control, Y):
                    editor.Redo();
                    break;

                case (_, Escape):
                    if (editor.Selection is null)
                    {
                        return null;
                    }
                    editor.ClearSelection();
                    break;

                case (ConsoleModifiers.Control, X):
                    if (editor.Selection is null)
                    {
                        continue;
                    }
                    if (!await editor.TryCutSelectionAsync(text => clipboard.TrySetTextAsync(text)))
                    {
                        await PrintWarning("Failed to write to the clipboard. The selected text was not cut.", buffer, editor, previousCursorOffset);
                        continue;
                    }
                    break;

                case (ConsoleModifiers.Control, C):
                    if (editor.CopySelection() is { } copiedText)
                    {
                        if (!await clipboard.TrySetTextAsync(copiedText))
                        {
                            await PrintWarning("Failed to write to the clipboard. The selected text was not copied.", buffer, editor, previousCursorOffset);
                        }
                        continue;
                    }
                    return null;

                default:
                    if (keyInfo.KeyChar != 0)
                    {
                        editor.Insert(ReadRune(keyInfo.KeyChar));
                    }
                    break;
            }

            editor.Track();

            await io.Output.Writer.WriteAsync(
                replEnvironment.HighlightInputLine(GetPrefix(buffer), buffer.ToString(), editor.Buffer, editor.Cursor, printPrevLines: false, Console.WindowWidth, previousCursorOffset, editor.Selection));
        }
    }
}
