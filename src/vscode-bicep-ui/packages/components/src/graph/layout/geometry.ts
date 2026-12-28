// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";
import type { createStore } from "jotai";
import type { IndexedGraph } from "../graph-projection";
import type { LayoutResult, MeasuredGraph } from "../types";

import { getBoxHeight, getBoxWidth } from "@vscode-bicep-ui/math";
import { defaultInsets, getNodeSizes, getNodeTargetBoxes, nodesByIdAtom, sameInsets } from "../atoms";

/** The layout supplies relative centers. A reveal is centered on the old container, not the viewport. */
export function anchorLayout(graph: MeasuredGraph<unknown>, layout: LayoutResult, anchor: Point) {
  const positions = "positions" in layout ? layout.positions : layout;
  const parents = new Set(graph.nodes.map((node) => node.parentId));
  const nodes = new Map(graph.nodes.map((node) => [node.id, node]));
  let left = Infinity;
  let top = Infinity;
  let right = -Infinity;
  let bottom = -Infinity;
  const result = new Map<string, Point>();
  for (const { id, width, height, parentId } of graph.nodes) {
    if (parents.has(id)) continue;
    const point = positions.get(id);
    if (!point || !Number.isFinite(point.x) || !Number.isFinite(point.y)) {
      throw new Error(`Layout did not supply a valid center for '${id}'.`);
    }
    // Each ancestor encloses its children with padding, including the frame being opened.
    let x = point.x - width / 2;
    let y = point.y - height / 2;
    let endX = x + width;
    let endY = y + height;
    for (let parent = parentId; parent !== null;) {
      const frame = nodes.get(parent);
      if (!frame) throw new Error(`Unknown graph parent '${parent}'.`);
      const insets = frame.insets ?? defaultInsets;
      x -= insets.left;
      y -= insets.top;
      endX += insets.right;
      endY += insets.bottom;
      parent = frame.parentId;
    }
    left = Math.min(left, x);
    right = Math.max(right, endX);
    top = Math.min(top, y);
    bottom = Math.max(bottom, endY);
    result.set(id, point);
  }
  if ("bounds" in layout) {
    left = layout.bounds.min.x;
    top = layout.bounds.min.y;
    right = layout.bounds.max.x;
    bottom = layout.bounds.max.y;
  }
  const dx = anchor.x - (left + right) / 2;
  const dy = anchor.y - (top + bottom) / 2;
  for (const [id, point] of result) result.set(id, { x: point.x + dx, y: point.y + dy });
  return { positions: result, bounds: { min: { x: left + dx, y: top + dy }, max: { x: right + dx, y: bottom + dy } } };
}

export function measureGraph<T>(store: ReturnType<typeof createStore>, graph: IndexedGraph<T>): MeasuredGraph<T> {
  const boxes = getNodeTargetBoxes(store);
  const sizes = getNodeSizes(store);
  const states = store.get(nodesByIdAtom);
  return {
    nodes: [...graph.nodes.values()].map((node) => {
      const box = boxes.get(node.id);
      const size = box ? { width: getBoxWidth(box), height: getBoxHeight(box) } : sizes.get(node.id);
      const state = states[node.id];
      const insets = state && store.get(state.childIdsAtom).length ? store.get(state.insetsAtom) : undefined;
      return { ...node, width: size?.width ?? 0, height: size?.height ?? 0, insets };
    }),
    edges: [...graph.edges.values()],
  };
}

/** Container boxes change on drag. Only their insets and the measured leaf sizes are intrinsic. */
export function hasSameLayoutInputs(left: MeasuredGraph<unknown> | undefined, right: MeasuredGraph<unknown>): boolean {
  if (!left || left.nodes.length !== right.nodes.length || left.edges.length !== right.edges.length) return false;
  const nodes = new Map(left.nodes.map((node) => [node.id, node]));
  const parents = new Set(right.nodes.map((node) => node.parentId));
  const edges = new Map(left.edges.map((edge) => [edge.id, edge]));
  return (
    right.nodes.every((node) => {
      const previous = nodes.get(node.id);
      return (
        previous?.parentId === node.parentId &&
        (parents.has(node.id)
          ? sameInsets(previous.insets, node.insets)
          : previous.width === node.width && previous.height === node.height)
      );
    }) &&
    right.edges.every((edge) => {
      const previous = edges.get(edge.id);
      return previous?.sourceId === edge.sourceId && previous.targetId === edge.targetId;
    })
  );
}

/**
 * `layoutCenters` moved as a whole so the node nearest `focus` that has a position in `currentCenters` stays where it
 * is. A reset lays out a graph the user is looking at, perhaps after opening or closing a container changed its
 * size; centering the new layout's box would shift every node by half that change, which reads as the camera moving.
 * Only `anchorNodeIds` qualify, when given: a node still waiting at its spawn point would drag the layout to it.
 * With no node qualifying, the layout is returned as is.
 */
export function keepFocusedNodeInPlace(
  layoutCenters: ReadonlyMap<string, Point>,
  currentCenters: ReadonlyMap<string, Point>,
  focus: Point,
  anchorNodeIds?: ReadonlySet<string>,
): Map<string, Point> {
  let anchor: { from: Point; to: Point; distance: number } | null = null;

  for (const [nodeId, to] of currentCenters) {
    if (anchorNodeIds && !anchorNodeIds.has(nodeId)) {
      continue;
    }

    const from = layoutCenters.get(nodeId);
    const distance = Math.hypot(to.x - focus.x, to.y - focus.y);

    if (from && (!anchor || distance < anchor.distance)) {
      anchor = { from, to, distance };
    }
  }

  if (!anchor) {
    return new Map(layoutCenters);
  }

  const dx = anchor.to.x - anchor.from.x;
  const dy = anchor.to.y - anchor.from.y;

  return new Map([...layoutCenters].map(([nodeId, { x, y }]) => [nodeId, { x: x + dx, y: y + dy }]));
}

/**
 * The subgraph rooted at `rootId`, to lay out on its own: the root as the only top-level node, with everything inside
 * it and the dependencies between them. The host lays it out as it does a whole graph, so the bounds it returns are
 * the root's box.
 */
export function getSubgraph<T>(graph: MeasuredGraph<T>, rootId: string): MeasuredGraph<T> {
  const parentById = new Map(graph.nodes.map((node) => [node.id, node.parentId]));
  const isInRoot = (nodeId: string) => {
    for (let id = parentById.get(nodeId) ?? null; id !== null; id = parentById.get(id) ?? null) {
      if (id === rootId) {
        return true;
      }
    }

    return false;
  };

  return {
    nodes: graph.nodes.flatMap((node) =>
      node.id === rootId ? [{ ...node, parentId: null }] : isInRoot(node.id) ? [node] : [],
    ),
    edges: graph.edges.filter((edge) => isInRoot(edge.sourceId) && isInRoot(edge.targetId)),
  };
}
