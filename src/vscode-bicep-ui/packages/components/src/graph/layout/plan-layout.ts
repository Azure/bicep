// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";
import type { GraphProjection } from "../graph-projection";
import type { GraphPositions, MeasuredGraph } from "../types";

import { isMostlyNewGraph } from "../graph-projection";
import { getCentroid, getLeafIds } from "../positions";
import { hasSameLayoutInputs } from "./geometry";

export type LayoutPlan = { kind: "preserve" } | { kind: "arrange" } | { kind: "reveal"; anchors: GraphPositions };

/** A leaf needs a starting point, except when it must measure invisibly inside an opening frame. */
export function preparePlacement(
  projection: GraphProjection,
  previous: GraphProjection | undefined,
  positions: GraphPositions,
  viewportCenter: Point,
  containerCenter: (id: string) => Point | undefined,
) {
  const { visible, collapsedNodeIds } = projection;
  const centers = new Map(positions);
  const leaves = getLeafIds(visible);
  const anchors = new Map<string, Point>();
  const previousContainers = new Set([...(previous?.visible.nodes.values() ?? [])].map((node) => node.parentId));
  let needsPlacement = false;

  for (const id of collapsedNodeIds) {
    if (previous?.collapsedNodeIds.has(id)) continue;
    const center = containerCenter(id);
    if (center) centers.set(id, center);
  }

  const origin = getCentroid(leaves.flatMap((id) => centers.get(id) ?? [])) ?? viewportCenter;
  for (const id of leaves) {
    const node = visible.nodes.get(id);
    if (centers.has(id)) {
      // An earlier request may have spawned this node but never finished positioning it.
      if (!node?.position && !previous?.source.nodes.has(id)) needsPlacement = true;
      continue;
    }
    if (node?.position) {
      centers.set(id, { ...node.position });
      continue;
    }
    let root: string | undefined;
    for (let parent = node?.parentId; parent != null; parent = visible.nodes.get(parent)?.parentId) {
      if (centers.has(parent) && previous?.visible.nodes.has(parent) && !previousContainers.has(parent)) root = parent;
    }
    const anchor = root === undefined ? undefined : centers.get(root);
    if (root !== undefined && anchor) anchors.set(root, anchor);
    else {
      needsPlacement = true;
      centers.set(id, origin);
    }
  }
  const replacing = !previous || (isMostlyNewGraph(previous.visible, visible) && !anchors.size);
  return { centers, anchors, needsPlacement, replacing };
}

/** Compare the parts of the graph that a local fold or reveal cannot affect. */
function outsideContainers(graph: MeasuredGraph<unknown>, roots: ReadonlySet<string>): MeasuredGraph<unknown> {
  const parents = new Map(graph.nodes.map((node) => [node.id, node.parentId]));
  const outside = new Set<string>();
  const nodes = graph.nodes.filter((node) => {
    for (let parent = node.parentId; parent !== null; parent = parents.get(parent) ?? null) {
      if (roots.has(parent)) return false;
    }
    outside.add(node.id);
    return true;
  });
  return {
    // Keep the frame's identity and parent, but not its size or projected dependencies.
    nodes: nodes.map((node) => (roots.has(node.id) ? { ...node, width: 0, height: 0 } : node)),
    edges: graph.edges.filter(
      ({ sourceId, targetId }) =>
        outside.has(sourceId) && outside.has(targetId) && !roots.has(sourceId) && !roots.has(targetId),
    ),
  };
}

export function planLayout(
  previous: MeasuredGraph<unknown> | undefined,
  measured: MeasuredGraph<unknown>,
  placement: ReturnType<typeof preparePlacement>,
  reset: boolean,
): LayoutPlan {
  const { anchors, needsPlacement } = placement;
  if (reset || needsPlacement) return { kind: "arrange" };
  if (!previous || hasSameLayoutInputs(previous, measured)) return { kind: "preserve" };

  const oldNodes = new Map(previous.nodes.map((node) => [node.id, node]));
  const changedContainers = new Set(anchors.keys());
  for (const node of measured.nodes) {
    const before = oldNodes.get(node.id);
    if (before && !!before.collapsed !== !!node.collapsed) changedContainers.add(node.id);
  }
  if (changedContainers.size) {
    const before = outsideContainers(previous, changedContainers);
    const after = outsideContainers(measured, changedContainers);
    if (!hasSameLayoutInputs(before, after)) return { kind: "arrange" };
    return anchors.size ? { kind: "reveal", anchors } : { kind: "preserve" };
  }

  // Placing or removing independent, explicitly positioned nodes doesn't disturb their neighbors.
  const currentIds = new Set(measured.nodes.map((node) => node.id));
  const survivors = measured.nodes.filter((node) => oldNodes.has(node.id) || !node.position || node.parentId !== null);
  const remaining = previous.nodes.filter(
    (node) => currentIds.has(node.id) || !node.position || node.parentId !== null,
  );
  return hasSameLayoutInputs({ ...previous, nodes: remaining }, { ...measured, nodes: survivors })
    ? { kind: "preserve" }
    : { kind: "arrange" };
}
