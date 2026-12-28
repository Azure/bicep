// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";
import type { GraphProjection } from "../graph-projection";
import type { GraphPositions } from "../types";

import { isMostlyNewGraph } from "../graph-projection";
import { getCentroid, getLeafIds } from "../positions";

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
  const provisionalIds = new Set<string>();

  // A hidden node with an explicit position must move with its collapsed ancestor.
  for (const node of projection.source.nodes.values()) {
    if (node.position && !visible.nodes.has(node.id) && !centers.has(node.id)) centers.set(node.id, node.position);
  }

  // A frame becomes a leaf on collapse or when its last child disappears.
  for (const id of new Set([...leaves, ...collapsedNodeIds])) {
    if (!previousContainers.has(id)) continue;
    const center = containerCenter(id);
    if (center) centers.set(id, center);
  }

  const origin = getCentroid(leaves.flatMap((id) => centers.get(id) ?? [])) ?? viewportCenter;
  for (const id of leaves) {
    const node = visible.nodes.get(id);
    if (centers.has(id)) continue;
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
      provisionalIds.add(id);
      centers.set(id, origin);
    }
  }
  const replacing = !previous || (isMostlyNewGraph(previous.visible, visible) && !anchors.size);
  return { centers, anchors, provisionalIds, replacing };
}

export function planLayout(placement: ReturnType<typeof preparePlacement>, reset: boolean): LayoutPlan {
  const { anchors, provisionalIds } = placement;
  if (reset || provisionalIds.size) return { kind: "arrange" };
  return anchors.size ? { kind: "reveal", anchors } : { kind: "preserve" };
}
