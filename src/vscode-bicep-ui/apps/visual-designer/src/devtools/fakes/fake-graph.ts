// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { BicepLayoutGraph, Graph, GraphBounds, GraphNode, LayoutGraphResult, NodePosition } from "@/core";
import type { SampleGraph, SampleGraphNode } from "./sample-graphs";

/**
 * Dev-only stand-ins for the language server's graph and layout requests, so the dev playground can run
 * the graph loop (`documentDidChange` → `graph/get` → `graph/layout`) without an extension or language server.
 */

/** Matches the edge identity the language server builds. */
function edgeId(sourceId: string, targetId: string): string {
  return `${sourceId}->${targetId}`;
}

/** Containment is encoded in the `::`-delimited id; the parent is everything before the last segment. */
function getParentId(id: string): string | null {
  const index = id.lastIndexOf("::");
  return index === -1 ? null : id.slice(0, index);
}

function toGraphNode(node: SampleGraphNode): GraphNode {
  return {
    id: node.id,
    kind: node.type === "<module>" ? "module" : "resource",
    parentId: node.parentId !== undefined ? node.parentId : getParentId(node.id),
    type: node.type,
    symbolName: node.id.split("::").pop() ?? node.id,
    isCollection: node.isCollection,
    hasChildren: node.hasChildren,
    errorCount: node.errorCount ?? 0,
    warningCount: node.warningCount ?? 0,
    sourceStatus: node.sourceStatus ?? null,
    sourceError: node.sourceError ?? null,
    isRemote: node.isRemote ?? false,
  };
}

/** The graph the language server would build for a sample. */
export function toGraph(sample: SampleGraph | null): Graph {
  return {
    nodes: (sample?.nodes ?? []).map(toGraphNode),
    edges: (sample?.edges ?? []).map(({ sourceId, targetId }) => ({
      id: edgeId(sourceId, targetId),
      sourceId,
      targetId,
    })),
  };
}

/** Like the language server's revision: identifies the topology, ignoring metadata and order. */
export function getGraphRevision({ nodes, edges }: Graph): string {
  return JSON.stringify([
    nodes.map(({ id, kind, parentId }) => [id, kind, parentId]).sort(),
    edges.map(({ id, sourceId, targetId }) => [id, sourceId, targetId]).sort(),
  ]);
}

type LayoutNode = BicepLayoutGraph["nodes"][number];

// Match VisualGraphLayoutOptions.Default.LayerSeparation in the language server.
const LAYER_SEPARATION = 50;

/** Stack each scope's children vertically, sizing containers from their children. */
function buildFakeLayout(nodes: LayoutNode[]): { positions: NodePosition[]; bounds: GraphBounds } {
  const nodesByParent = new Map<string | null, LayoutNode[]>();

  for (const node of nodes) {
    const siblings = nodesByParent.get(node.parentId) ?? [];
    siblings.push(node);
    nodesByParent.set(node.parentId, siblings);
  }

  for (const siblings of nodesByParent.values()) {
    siblings.sort((a, b) => a.id.localeCompare(b.id));
  }

  function layoutScope(parentId: string | null): { positions: NodePosition[]; bounds: GraphBounds } {
    const siblings = nodesByParent.get(parentId) ?? [];
    const layers = siblings.map((node) => {
      if (!nodesByParent.has(node.id)) {
        return { id: node.id, width: node.width, height: node.height, children: [] };
      }
      if (!node.insets) throw new Error(`Missing measured insets for container '${node.id}'.`);
      const { left, top, right, bottom } = node.insets;
      const { positions, bounds } = layoutScope(node.id);
      return {
        id: node.id,
        width: bounds.width + left + right,
        height: bounds.height + top + bottom,
        children: positions.map(({ nodeId, x, y }) => ({ nodeId, x: x + left, y: y + top })),
      };
    });

    const width = Math.max(0, ...layers.map((layer) => layer.width));
    const positions: NodePosition[] = [];
    let height = 0;
    for (const layer of layers) {
      if (positions.length) height += LAYER_SEPARATION;
      const x = (width - layer.width) / 2;
      positions.push({ nodeId: layer.id, x, y: height });
      for (const child of layer.children) {
        positions.push({ nodeId: child.nodeId, x: x + child.x, y: height + child.y });
      }
      height += layer.height;
    }
    return { positions, bounds: { width, height } };
  }

  return layoutScope(null);
}

/** Like the language server, refuse a stale revision and otherwise lay out the measured graph as sent. */
export function layoutGraph(
  measured: BicepLayoutGraph,
  revision: string | null,
  sample: SampleGraph | null,
): LayoutGraphResult {
  if (revision !== getGraphRevision(toGraph(sample))) {
    return { status: "graphChanged", positions: [], bounds: null };
  }

  const layout = buildFakeLayout(measured.nodes);
  const fixed = new Map((sample?.nodes ?? []).flatMap((node) => (node.position ? [[node.id, node.position]] : [])));
  if (fixed.size === 0) {
    return { status: "ok", ...layout };
  }

  const positions = layout.positions.map((position) => {
    const override = fixed.get(position.nodeId);
    return override ? { nodeId: position.nodeId, ...override } : position;
  });
  // Fixed coordinates need not start at (0, 0). Let the graph fit the actual leaves and enclosing frames.
  return { status: "ok", positions, bounds: null };
}
