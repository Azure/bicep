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
export function getModulesWithNewChildren(previous: ClientGraph, next: ClientGraph): string[] {
  return [...next.nodes.values()].flatMap((node) => {
    const before = previous.nodes.get(node.id);
    const wasRemoteLeaf = before?.kind === "module" && !before.hasChildren && before.sourceStatus !== null;

    return wasRemoteLeaf && isCollapsible(node) ? [node.id] : [];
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
      leftNode.hasError !== rightNode.hasError ||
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
