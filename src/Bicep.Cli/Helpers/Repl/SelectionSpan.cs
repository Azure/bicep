// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Cli.Helpers.Repl;

public readonly record struct SelectionSpan(int Start, int Length)
{
    public int End => Start + Length;

    public bool IsEmpty => Length <= 0;

    public static SelectionSpan Between(int start, int end) => new(Math.Min(start, end), Math.Abs(end - start));
}
