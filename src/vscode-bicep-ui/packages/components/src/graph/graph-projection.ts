// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphData, GraphEdge, GraphNode } from "./types";

export type IndexedNode<T> = GraphNode<T> & { parentId: string | null };

export interface IndexedGraph<T = unknown> {
  nodes: ReadonlyMap<string, IndexedNode<T>>;
  edges: ReadonlyMap<string, GraphEdge>;
}

export interface GraphProjection<T = unknown> {
  source: IndexedGraph<T>;
  visible: IndexedGraph<T>;
  collapsedNodeIds: ReadonlySet<string>;
}

export function projectGraph<T>(input: GraphData<T>): GraphProjection<T> {
  const source = indexGraph(input);
  const parents = new Set(input.nodes.map((node) => node.parentId));
  const collapsedNodeIds = new Set(
    input.nodes.filter((node) => node.collapsed && parents.has(node.id)).map((node) => node.id),
  );
  return { source, collapsedNodeIds, visible: projectVisibleGraph(source, collapsedNodeIds) };
}

/** A changed source revision can leave the entire visible graph unchanged, including any layout subtree. */
export function hasSameVisibleTopology(before: GraphData<unknown>, after: GraphData<unknown>): boolean {
  const left = projectGraph(before).visible;
  const right = projectGraph(after).visible;
  if (left.nodes.size !== right.nodes.size || left.edges.size !== right.edges.size) return false;
  for (const node of left.nodes.values()) {
    if (right.nodes.get(node.id)?.parentId !== node.parentId) return false;
  }
  for (const edge of left.edges.values()) {
    const other = right.edges.get(edge.id);
    if (other?.sourceId !== edge.sourceId || other.targetId !== edge.targetId) return false;
  }
  return true;
}

export function indexGraph<T>(input: GraphData<T>): IndexedGraph<T> {
  const nodes = new Map(input.nodes.map((node) => [node.id, { ...node, parentId: node.parentId ?? null }]));
  const edges = new Map(input.edges.map((edge) => [edge.id, edge]));
  if (nodes.size !== input.nodes.length || edges.size !== input.edges.length) {
    throw new Error("Graph node IDs and edge IDs must each be unique.");
  }

  const checked = new Set<string>();
  for (const node of nodes.values()) {
    const path = new Set<string>();
    for (let id: string | null = node.id; id !== null && !checked.has(id);) {
      if (path.has(id)) throw new Error(`Graph containment cycle at '${id}'.`);
      const current = nodes.get(id);
      if (!current) throw new Error(`Unknown graph parent '${id}'.`);
      path.add(id);
      id = current.parentId;
    }
    for (const id of path) checked.add(id);
  }
  for (const edge of edges.values()) {
    if (!nodes.has(edge.sourceId) || !nodes.has(edge.targetId)) {
      throw new Error(`Unknown endpoint for edge '${edge.id}'.`);
    }
  }
  return { nodes, edges };
}

/** Keep the source for undo and movement, but draw only the outermost collapsed ancestor. */
function projectVisibleGraph<T>(source: IndexedGraph<T>, collapsedNodeIds: ReadonlySet<string>): IndexedGraph<T> {
  if (!collapsedNodeIds.size) return source;
  const nodes = new Map<string, IndexedNode<T>>();
  const endpoints = new Map<string, string>();
  for (const node of source.nodes.values()) {
    let visible = node.id;
    for (let id = node.parentId; id !== null; id = source.nodes.get(id)?.parentId ?? null) {
      if (collapsedNodeIds.has(id)) visible = id;
    }
    endpoints.set(node.id, visible);
    if (visible === node.id) nodes.set(visible, node);
  }

  const edges = new Map<string, GraphEdge>();
  for (const edge of source.edges.values()) {
    const sourceId = endpoints.get(edge.sourceId) ?? edge.sourceId;
    const targetId = endpoints.get(edge.targetId) ?? edge.targetId;
    if (sourceId === targetId) continue;
    const id = sourceId === edge.sourceId && targetId === edge.targetId ? edge.id : `${sourceId}->${targetId}`;
    edges.set(id, { id, sourceId, targetId });
  }
  return { nodes, edges };
}

/** The IDs of the nodes inside `ancestorId`, at any depth. */
export function getDescendantIds(graph: IndexedGraph, ancestorId: string): string[] {
  return [...graph.nodes.keys()].filter((nodeId) => isDescendant(graph, nodeId, ancestorId));
}

/** Whether `nodeId` is inside `ancestorId`, at any depth. */
export function isDescendant(graph: IndexedGraph, nodeId: string, ancestorId: string): boolean {
  for (let id = graph.nodes.get(nodeId)?.parentId ?? null; id !== null; id = graph.nodes.get(id)?.parentId ?? null) {
    if (id === ancestorId) {
      return true;
    }
  }

  return false;
}

/** Whether most visible nodes are new, as when switching documents. */
export function isMostlyNewGraph(previous: IndexedGraph, next: IndexedGraph): boolean {
  const survivingCount = [...next.nodes.keys()].filter((nodeId) => previous.nodes.has(nodeId)).length;
  return survivingCount / next.nodes.size < 0.5;
}
