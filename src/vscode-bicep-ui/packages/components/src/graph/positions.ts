// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";
import type { IndexedGraph } from "./graph-projection";
import type { GraphPositions as NodePositions } from "./types";

import { getDescendantIds } from "./graph-projection";

/**
 * Apply `changes` to `positions`.
 *
 * The hidden descendants of a collapsed module move with it, so they are still inside it when it
 * opens, unless `changes` moves them itself. This holds however the module moves: a drag, a layout, or
 * undo. Nested collapsed modules move with the outermost one that moves.
 */
export function moveNodes(
  positions: NodePositions,
  changes: NodePositions,
  graph: IndexedGraph,
  collapsedNodeIds: ReadonlySet<string>,
): NodePositions {
  const next = new Map(positions);

  for (const [nodeId, position] of changes) {
    const previous = positions.get(nodeId);
    next.set(nodeId, position);

    if (!previous || !collapsedNodeIds.has(nodeId)) {
      continue;
    }

    const dx = position.x - previous.x;
    const dy = position.y - previous.y;

    for (const descendantId of getDescendantIds(graph, nodeId)) {
      const descendant = next.get(descendantId);
      if (descendant && !changes.has(descendantId)) {
        next.set(descendantId, { x: descendant.x + dx, y: descendant.y + dy });
      }
    }
  }

  return next;
}

/** The changes that move each of `nodeIds` that has a position by `dx`, `dy`. */
export function translateNodes(
  positions: NodePositions,
  nodeIds: Iterable<string>,
  dx: number,
  dy: number,
): NodePositions {
  const changes = new Map<string, Point>();

  for (const nodeId of nodeIds) {
    const position = positions.get(nodeId);
    if (position) {
      changes.set(nodeId, { x: position.x + dx, y: position.y + dy });
    }
  }

  return changes;
}

/** Drop the positions of nodes that are no longer in the graph. */
export function retainNodePositions(positions: NodePositions, graph: IndexedGraph): NodePositions {
  const kept = [...positions].filter(([nodeId]) => graph.nodes.has(nodeId));
  return kept.length === positions.size ? positions : new Map(kept);
}

/** The visible nodes that are positioned by their own center rather than by their children. */
export function getLeafIds(visible: IndexedGraph): string[] {
  const containerIds = new Set(
    [...visible.nodes.values()].flatMap((node) => (node.parentId === null ? [] : [node.parentId])),
  );
  return [...visible.nodes.keys()].filter((nodeId) => !containerIds.has(nodeId));
}

/** The center of the given positions, or null when there are none. */
export function getCentroid(positions: Iterable<Point>): Point | null {
  let count = 0;
  let x = 0;
  let y = 0;

  for (const position of positions) {
    count++;
    x += position.x;
    y += position.y;
  }

  return count === 0 ? null : { x: x / count, y: y / count };
}
