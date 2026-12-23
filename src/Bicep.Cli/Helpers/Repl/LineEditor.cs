// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text;

namespace Bicep.Cli.Helpers.Repl;

/// <summary>
/// Mutable single-line edit buffer: owns the runes on the current line and the cursor position, and
/// exposes the small set of edit/navigation operations that the REPL key handler dispatches to. This is
/// the extension point - add a new operation here (e.g. word jump, delete-to-end) and wire it to a key
/// in the console command's key handler.
/// </summary>
public sealed class LineEditor
{
    private readonly record struct Snapshot(ImmutableArray<Rune> Runes, int Cursor);
    private readonly List<Rune> buffer = [];
    private readonly List<Snapshot> history = [new([], 0)];
    private int historyIndex;
    private int? selectionAnchor;

    public IReadOnlyList<Rune> Buffer => buffer;

    public int Cursor { get; private set; }

    public SelectionSpan? Selection => selectionAnchor is { } anchor && anchor != Cursor
        ? SelectionSpan.Between(anchor, Cursor)
        : null;

    public void MoveLeft(bool extendSelection = false)
    {
        var target = !extendSelection && Selection is { } selection
            ? selection.Start
            : Math.Max(Cursor - 1, 0);

        MoveCursor(target, extendSelection);
    }

    public void MoveRight(bool extendSelection = false)
    {
        var target = !extendSelection && Selection is { } selection
            ? selection.End
            : Math.Min(Cursor + 1, buffer.Count);

        MoveCursor(target, extendSelection);
    }

    public void MoveToStart(bool extendSelection = false) => MoveCursor(0, extendSelection);

    public void MoveToEnd(bool extendSelection = false) => MoveCursor(buffer.Count, extendSelection);

    public void MoveToWordBoundary(int direction, bool extendSelection = false)
        => MoveCursor(FindWordBoundary(direction), extendSelection);

    private int FindWordBoundary(int direction)
    {
        direction = Math.Sign(direction);
        if (direction == 0)
        {
            return Cursor;
        }

        if (direction > 0)
        {
            for (var i = Cursor; i < buffer.Count - 1; i++)
            {
                if (IsWordBoundary(i, i + 1))
                {
                    return i + 1;
                }
            }

            return buffer.Count;
        }

        for (var i = Math.Min(Cursor, buffer.Count) - 1; i > 0; i--)
        {
            if (IsWordBoundary(i - 1, i))
            {
                return i;
            }
        }

        return 0;

        bool IsWordBoundary(int index1, int index2)
        {
            if (index2 >= buffer.Count)
            {
                return false;
            }

            var r1 = buffer[index1];
            var r2 = buffer[index2];

            var isWhitespace1 = Rune.IsWhiteSpace(r1);
            var isWhitespace2 = Rune.IsWhiteSpace(r2);
            if (isWhitespace1 && !isWhitespace2)
            {
                return true;
            }
            if (isWhitespace1 || isWhitespace2)
            {
                return false;
            }

            return Rune.IsLetterOrDigit(r1) != Rune.IsLetterOrDigit(r2);
        }
    }

    public void Insert(Rune rune)
    {
        DeleteSelection();
        buffer.Insert(Cursor, rune);
        Cursor++;
    }

    /// <summary>
    /// Replaces the given number of runes before the cursor with the text, leaving the cursor after it.
    /// </summary>
    public void ReplaceBeforeCursor(int count, string text)
    {
        ClearSelection();

        var start = Math.Max(Cursor - count, 0);
        buffer.RemoveRange(start, Cursor - start);
        Cursor = start;

        foreach (var rune in text.EnumerateRunes())
        {
            Insert(rune);
        }
    }

    public void Backspace()
    {
        if (DeleteSelection())
        {
            return;
        }

        if (Cursor > 0 && Cursor <= buffer.Count)
        {
            buffer.RemoveAt(Cursor - 1);
            Cursor = Math.Max(Cursor - 1, 0);
        }
    }

    public void Delete()
    {
        if (DeleteSelection())
        {
            return;
        }

        if (Cursor < buffer.Count)
        {
            buffer.RemoveAt(Cursor);
        }
    }

    public void SelectAll()
    {
        MoveToStart();
        MoveToEnd(extendSelection: true);
    }

    public string? CopySelection()
        => Selection is { } selection
            ? string.Concat(buffer.Skip(selection.Start).Take(selection.Length))
            : null;

    public async Task<bool> TryCutSelectionAsync(Func<string, Task<bool>> setClipboardAsync)
    {
        if (CopySelection() is not { } selectedText ||
            !await setClipboardAsync(selectedText))
        {
            return false;
        }

        DeleteSelection();
        return true;
    }

    public void ClearSelection() => selectionAnchor = null;

    public void Reset(IEnumerable<Rune> runes)
    {
        ClearSelection();
        buffer.Clear();
        buffer.AddRange(runes);
        Cursor = buffer.Count;
        // we commit a snapshot here so that the user is able to undo back to the original state of the line
        // even if they haven't typed anything yet.
        Track();
    }

    /// <summary>
    /// Commits the current buffer/cursor to the undo history. If the text is unchanged since the last
    /// commit, such as when only the caret moves, only the cursor position is updated in place; otherwise a new snapshot is appended and any redo
    /// tail is discarded. Call after every edit/navigation.
    /// </summary>
    public void Track()
    {
        var current = history[historyIndex];
        if (MatchesCurrentBuffer(current.Runes))
        {
            if (Cursor != current.Cursor)
            {
                history[historyIndex] = current with { Cursor = Cursor };
            }
            return;
        }

        // are there snapshots ahead of us? (i.e. we undid, then typed)
        // if so, remove them, since they are no longer reachable from the current state.
        if (historyIndex < history.Count - 1)
        {
            history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
        }

        history.Add(new Snapshot([.. buffer], Cursor));
        historyIndex = history.Count - 1;
    }

    public void Undo()
    {
        if (historyIndex > 0)
        {
            Restore(history[--historyIndex]);
        }
    }

    public void Redo()
    {
        if (historyIndex < history.Count - 1)
        {
            Restore(history[++historyIndex]);
        }
    }

    private void Restore(Snapshot snapshot)
    {
        ClearSelection();
        buffer.Clear();
        buffer.AddRange(snapshot.Runes);
        Cursor = snapshot.Cursor;
    }

    private void MoveCursor(int target, bool extendSelection)
    {
        var anchor = extendSelection ? selectionAnchor ?? Cursor : target;

        Cursor = target;
        // An anchor left at the cursor would turn into a selection on the next edit, so drop it once the selection is empty.
        selectionAnchor = anchor == target ? null : anchor;
    }

    private bool DeleteSelection()
    {
        if (Selection is not { } selection)
        {
            return false;
        }

        buffer.RemoveRange(selection.Start, selection.Length);
        Cursor = selection.Start;
        ClearSelection();
        return true;
    }

    private bool MatchesCurrentBuffer(ImmutableArray<Rune> runes)
    {
        if (buffer.Count != runes.Length)
        {
            return false;
        }

        for (var i = 0; i < buffer.Count; i++)
        {
            if (buffer[i] != runes[i])
            {
                return false;
            }
        }

        return true;
    }
}
