// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Syntax;

namespace Bicep.Core.Semantics;

public static class BinderExtensions
{
    /// <summary>
    /// Returns each ternary that the syntax is nested within a branch of (as opposed to its condition), innermost first.
    /// </summary>
    public static IEnumerable<(TernaryOperationSyntax ternary, SyntaxBase branch)> GetEnclosingTernaryBranches(this IBinder binder, SyntaxBase syntax)
    {
        var current = syntax;
        while (binder.GetParent(current) is { } parent)
        {
            if (parent is TernaryOperationSyntax ternary &&
                (ReferenceEquals(current, ternary.TrueExpression) || ReferenceEquals(current, ternary.FalseExpression)))
            {
                yield return (ternary, current);
            }
            current = parent;
        }
    }

    public static bool IsWithinTernaryBranch(this IBinder binder, SyntaxBase syntax)
        => binder.GetEnclosingTernaryBranches(syntax).Any();
}
