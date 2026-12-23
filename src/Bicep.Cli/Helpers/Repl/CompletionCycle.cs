// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Cli.Helpers.Repl;

/// <summary>
/// Steps through completions in place, replacing the name before the cursor with each candidate in turn.
/// Only valid until the editor is changed by something else.
/// </summary>
public sealed class CompletionCycle(LineEditor editor, ReplCompletions completions)
{
    private string current = completions.Prefix;
    private int? index;

    public void MoveNext() => Move(1);

    public void MovePrevious() => Move(-1);

    private void Move(int direction)
    {
        var candidates = completions.Candidates;
        if (candidates.IsEmpty)
        {
            return;
        }

        var isFirstMove = index is null;
        var next = Wrap(index + direction ?? (direction > 0 ? 0 : -1));
        if (isFirstMove && candidates[next] == completions.Prefix)
        {
            // Starting with the name that's already there would look as if nothing happened.
            next = Wrap(next + direction);
        }

        if (current != completions.Prefix)
        {
            // Go back to what was typed, so that the whole cycle is undone in a single step.
            editor.Undo();
        }

        index = next;
        current = candidates[next];
        editor.ReplaceBeforeCursor(completions.Prefix.Length, current);
        editor.Track();

        int Wrap(int value) => (value + candidates.Length) % candidates.Length;
    }
}
