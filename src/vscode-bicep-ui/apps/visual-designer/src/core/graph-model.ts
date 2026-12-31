// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Graph, GraphEdge, GraphNode } from "./api";

/**
 * The latest graph from the host, indexed by id. Each graph update replaces it whole, so it is never
 * mutated and two updates can be compared by holding on to the previous one.
 */
export interface ClientGraph {
  readonly nodes: ReadonlyMap<string, GraphNode>;
  readonly edges: ReadonlyMap<string, GraphEdge>;
}

export const EMPTY_CLIENT_GRAPH: ClientGraph = { nodes: new Map(), edges: new Map() };

export function indexGraph({ nodes, edges }: Graph): ClientGraph {
  return {
    nodes: new Map(nodes.map((node) => [node.id, node])),
    edges: new Map(edges.map((edge) => [edge.id, edge])),
  };
}

/** Best-effort visual continuity only. The host's current IDs remain authoritative for source operations. */
export function findRenames(
  previous: ClientGraph,
  next: ClientGraph,
  pending: ReadonlyMap<string, unknown>,
): ReadonlyMap<string, string> {
  const renames = new Map<string, string>();
  const removed = [...previous.nodes.values()].filter((node) => !next.nodes.has(node.id));
  if (!removed.length) return renames;
  const added = [...next.nodes.values()].filter((node) => !previous.nodes.has(node.id) && !pending.has(node.id));
  const before = Map.groupBy(removed, (node) => node.parentId);
  const after = Map.groupBy(added, (node) => node.parentId);

  const byType = (node: GraphNode) => `${node.kind}:${node.type}`;

  function match(from: GraphNode, to: GraphNode) {
    renames.set(from.id, to.id);
    matchChildren(from.id, to.id);
  }

  function matchChildren(oldParent: string | null, newParent: string | null) {
    const oldChildren = before.get(oldParent);
    const newChildren = after.get(newParent);
    if (!oldChildren || !newChildren) return;

    const candidates = Map.groupBy(newChildren, byType);
    for (const [type, siblings] of Map.groupBy(oldChildren, byType)) {
      const replacements = candidates.get(type);
      if (!replacements) continue;

      // Renaming a module also changes its descendants' qualified IDs, even for unchanged siblings.
      const byName = new Map(replacements.map((node) => [node.symbolName, node]));
      const unmatched: GraphNode[] = [];
      for (const sibling of siblings) {
        const sameName = byName.get(sibling.symbolName);
        if (!sameName) {
          unmatched.push(sibling);
          continue;
        }
        byName.delete(sibling.symbolName);
        match(sibling, sameName);
      }
      const [from] = unmatched;
      const [to] = byName.values();
      if (from && to && unmatched.length === 1 && byName.size === 1) match(from, to);
    }
  }

  for (const parent of before.keys()) {
    if (parent === null || next.nodes.has(parent)) matchChildren(parent, parent);
  }
  return renames;
}

/** Whether `nodeId` is inside `ancestorId`, at any depth. */
export function isDescendant(graph: ClientGraph, nodeId: string, ancestorId: string): boolean {
  for (let id = graph.nodes.get(nodeId)?.parentId ?? null; id !== null; id = graph.nodes.get(id)?.parentId ?? null) {
    if (id === ancestorId) {
      return true;
    }
  }

  return false;
}

/** Whether `node` is a module or resource with children to hide: the one rule for what can be collapsed. */
export function isCollapsible(node: GraphNode | undefined): boolean {
  return node?.hasChildren === true;
}

/** Whether expanding `node` restores its registry module: it is not restored yet, or restoring it failed. */
export function isRestorable(node: GraphNode | undefined): boolean {
  return node?.sourceStatus === "unrestored" || node?.sourceStatus === "error";
}

/**
 * The modules in `next` that gained children since `previous`: remote modules that showed none, because they were
 * not restored or their source could not be loaded, and now have some. However their children arrive, the user has
 * not seen them, so the designer shows such a module collapsed: its node stays as it was, and nothing moves.
 */
export function getModulesWithNewChildren(
  previous: ClientGraph,
  next: ClientGraph,
  renames: ReadonlyMap<string, string>,
): string[] {
  return [...previous.nodes.values()].flatMap((before) => {
    if (before.kind !== "module" || before.hasChildren || before.sourceStatus === null) return [];
    const id = renames.get(before.id) ?? before.id;
    const node = next.nodes.get(id);
    return node?.kind === "module" && isCollapsible(node) ? [id] : [];
  });
}

/**
 * Whether two graphs would produce the same canvas.
 *
 * Compares exactly the fields the canvas renders. Nodes and edges are keyed by id, so ordering is
 * irrelevant.
 */
export function clientGraphsRenderEqually(left: ClientGraph, right: ClientGraph): boolean {
  if (left === right) {
    return true;
  }

  if (left.nodes.size !== right.nodes.size || left.edges.size !== right.edges.size) {
    return false;
  }

  for (const [nodeId, rightNode] of right.nodes) {
    const leftNode = left.nodes.get(nodeId);

    if (
      !leftNode ||
      leftNode.kind !== rightNode.kind ||
      leftNode.parentId !== rightNode.parentId ||
      leftNode.type !== rightNode.type ||
      leftNode.symbolName !== rightNode.symbolName ||
      leftNode.isCollection !== rightNode.isCollection ||
      leftNode.hasChildren !== rightNode.hasChildren ||
      leftNode.errorCount !== rightNode.errorCount ||
      leftNode.warningCount !== rightNode.warningCount ||
      leftNode.sourceStatus !== rightNode.sourceStatus ||
      leftNode.sourceError !== rightNode.sourceError ||
      leftNode.isRemote !== rightNode.isRemote
    ) {
      return false;
    }
  }

  for (const [edgeId, rightEdge] of right.edges) {
    const leftEdge = left.edges.get(edgeId);

    if (!leftEdge || leftEdge.sourceId !== rightEdge.sourceId || leftEdge.targetId !== rightEdge.targetId) {
      return false;
    }
  }

  return true;
}
