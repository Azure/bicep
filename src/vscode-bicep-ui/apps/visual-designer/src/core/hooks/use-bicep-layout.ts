// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphLayout, LayoutResult, MeasuredGraph } from "@vscode-bicep-ui/components";
import type { Point } from "@vscode-bicep-ui/math";
import type { BicepLayoutGraph, GetGraphResult, LayoutGraphResult } from "../api";
import type { BicepNodeData } from "../atoms";
import type { SourceGraphCoordinator } from "../source-graph-coordinator";

import { hasSameVisibleTopology } from "@vscode-bicep-ui/components";
import { useStore } from "jotai";
import { useCallback } from "react";
import { useGraphApi } from "../api";
import { graphDataAtom, sourceGraphRevisionAtom } from "../atoms";

function toBicepLayoutGraph({ nodes, edges }: MeasuredGraph<BicepNodeData>): BicepLayoutGraph {
  return {
    nodes: nodes.map(({ id, data, parentId, width, height, insets }) => ({
      id,
      kind: data.nodeKind,
      parentId,
      width,
      height,
      insets,
    })),
    edges,
  };
}

function toLayoutResult(graph: BicepLayoutGraph, result: LayoutGraphResult): LayoutResult {
  if (result.status !== "ok") throw new Error("The host could not lay out the graph.");

  // The host positions top-left corners. The graph places leaf centers and fits frames around their children.
  const containers = new Set(graph.nodes.map((node) => node.parentId));
  const corners = new Map(result.positions.map((position) => [position.nodeId, position]));
  const positions = new Map<string, Point>();
  for (const { id, width, height } of graph.nodes) {
    if (containers.has(id)) continue;
    const corner = corners.get(id);
    if (!corner) throw new Error(`The host returned no layout position for '${id}'.`);
    positions.set(id, { x: corner.x + width / 2, y: corner.y + height / 2 });
  }

  if (!result.bounds) return positions;
  const { width, height } = result.bounds;
  return { positions, bounds: { min: { x: 0, y: 0 }, max: { x: width, y: height } } };
}

export function useBicepLayout(coordinator: SourceGraphCoordinator<GetGraphResult>): GraphLayout<BicepNodeData> {
  const store = useStore();
  const { layoutGraph } = useGraphApi();

  return useCallback(
    async (input, signal) => {
      signal.throwIfAborted();
      const submitted = store.get(graphDataAtom);
      const graph = toBicepLayoutGraph(input);
      const requestLayout = () => layoutGraph({ graph, revision: store.get(sourceGraphRevisionAtom) });
      let result = await requestLayout();
      signal.throwIfAborted();
      if (result.status === "graphChanged") {
        await coordinator.requestUpdate();
        signal.throwIfAborted();
        // Hidden changes do not schedule a new layout. Keep the original reset or reveal alive
        // and retry its measured input once, with the refreshed source revision.
        const current = store.get(graphDataAtom);
        if (current !== submitted && !hasSameVisibleTopology(submitted, current)) return null;
        result = await requestLayout();
        signal.throwIfAborted();
      }
      return toLayoutResult(graph, result);
    },
    [coordinator, layoutGraph, store],
  );
}
