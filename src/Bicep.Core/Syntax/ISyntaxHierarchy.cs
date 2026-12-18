// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.Syntax
{
    public interface ISyntaxHierarchy
    {
        /// <summary>
        /// Gets the parent of the specified node. Returns null for root nodes. Throws an exception for nodes that have not been indexed.
        /// </summary>
        /// <param name="node">The node</param>
        SyntaxBase? GetParent(SyntaxBase node);

        /// <summary>
        /// Gets the parent of the specified node. Returns false for nodes that have not been indexed (e.g. syntax synthesized during emit).
        /// </summary>
        /// <param name="node">The node</param>
        /// <param name="parent">The parent, or null for root nodes</param>
        bool TryGetParent(SyntaxBase node, out SyntaxBase? parent);

        bool IsDescendant(SyntaxBase node, SyntaxBase potentialAncestor);
    }
}
