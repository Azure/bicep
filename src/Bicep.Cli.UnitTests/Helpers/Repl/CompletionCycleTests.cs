// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Cli.Helpers.Repl;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Cli.UnitTests.Helpers.Repl;

[TestClass]
public class CompletionCycleTests
{
    private static LineEditor CreateEditor(string text)
    {
        var editor = new LineEditor();
        foreach (var rune in text.EnumerateRunes())
        {
            editor.Insert(rune);
            editor.Track();
        }

        return editor;
    }

    private static string GetText(LineEditor editor) => string.Concat(editor.Buffer);

    [TestMethod]
    public void Moves_through_candidates_in_both_directions_and_wraps()
    {
        var editor = CreateEditor("(fo)");
        editor.MoveLeft();
        editor.Track();
        var cycle = new CompletionCycle(editor, new("fo", ["foo", "fooBar", "forest"]));

        cycle.MoveNext();
        GetText(editor).Should().Be("(foo)");
        editor.Cursor.Should().Be(4);

        cycle.MoveNext();
        GetText(editor).Should().Be("(fooBar)");
        cycle.MoveNext();
        GetText(editor).Should().Be("(forest)");
        cycle.MoveNext();
        GetText(editor).Should().Be("(foo)");
        cycle.MovePrevious();
        GetText(editor).Should().Be("(forest)");
        editor.Cursor.Should().Be(7);
    }

    [TestMethod]
    public void MovePrevious_starts_with_the_last_candidate()
    {
        var editor = CreateEditor("fo");

        new CompletionCycle(editor, new("fo", ["foo", "forest"])).MovePrevious();

        GetText(editor).Should().Be("forest");
    }

    [TestMethod]
    public void Starts_after_the_name_that_is_already_typed_but_returns_to_it()
    {
        var editor = CreateEditor("foo");
        var cycle = new CompletionCycle(editor, new("foo", ["foo", "fooBar"]));

        cycle.MoveNext();
        GetText(editor).Should().Be("fooBar");
        cycle.MoveNext();
        GetText(editor).Should().Be("foo");
        cycle.MoveNext();
        GetText(editor).Should().Be("fooBar");

        editor.Undo();
        GetText(editor).Should().Be("foo");
        editor.Undo();
        GetText(editor).Should().Be("fo");
    }

    [TestMethod]
    public void Whole_cycle_is_a_single_undo_step()
    {
        var editor = CreateEditor("FO");
        var cycle = new CompletionCycle(editor, new("FO", ["foo", "forest"]));
        cycle.MoveNext();
        cycle.MoveNext();

        editor.Undo();

        GetText(editor).Should().Be("FO");
        editor.Cursor.Should().Be(2);
    }

    [TestMethod]
    public void Does_nothing_without_candidates()
    {
        var editor = CreateEditor("fo");

        new CompletionCycle(editor, ReplCompletions.None).MoveNext();

        GetText(editor).Should().Be("fo");
    }
}
