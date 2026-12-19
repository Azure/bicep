// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@/lib/math";
import type { GraphHandle } from "../types";

import { useGetPanZoomDimensions, useGetPanZoomTransform, usePanZoomControl } from "@vscode-bicep-ui/components";
import { atom } from "jotai";
import { useCallback, useMemo } from "react";
import { getNodeTargetBox, graphBoundsAtom, nodePositionsAtom, viewportElementAtom } from "../atoms";
import { useGraphStore } from "../context/graph-store";
import { useFitView, useFitViewToBounds } from "./use-fit-view";

export const commandsAtom = atom<Pick<GraphHandle, "resetLayout" | "restorePositions"> | null>(null);

export function useGraph(): GraphHandle {
  const store = useGraphStore();
  const fitView = useFitView();
  const fitToBounds = useFitViewToBounds();
  const { zoomIn, zoomOut } = usePanZoomControl();
  const transform = useGetPanZoomTransform();

  return useMemo(() => {
    function commands() {
      const current = store.get(commandsAtom);
      if (!current) throw new Error("No Graph is mounted.");
      return current;
    }
    function viewportRect() {
      const viewport = store.get(viewportElementAtom);
      if (!viewport) throw new Error("No graph viewport is mounted.");
      return viewport.getBoundingClientRect();
    }
    return {
      fitView,
      focusNode(id: string) {
        const box = getNodeTargetBox(store, id);
        if (!box) throw new Error(`Cannot focus unplaced graph node '${id}'.`);
        fitToBounds(box);
      },
      zoomIn,
      zoomOut,
      resetLayout: () => commands().resetLayout(),
      restorePositions: (positions) => commands().restorePositions(positions),
      getPositions: () => store.get(nodePositionsAtom).centers,
      getBounds: () => store.get(graphBoundsAtom),
      clientToGraph(point: Point) {
        const { left, top } = viewportRect();
        const { x, y, scale } = transform();
        const result = { x: (point.x - left - x) / scale, y: (point.y - top - y) / scale };
        if (scale <= 0 || !Number.isFinite(result.x) || !Number.isFinite(result.y)) {
          throw new Error("Cannot map the client point into graph coordinates.");
        }
        return result;
      },
      graphToClient(point: Point) {
        const { left, top } = viewportRect();
        const { x, y, scale } = transform();
        return { x: left + point.x * scale + x, y: top + point.y * scale + y };
      },
    } satisfies GraphHandle;
  }, [fitView, fitToBounds, store, transform, zoomIn, zoomOut]);
}

export function useViewportCenter() {
  const dimensions = useGetPanZoomDimensions();
  const transform = useGetPanZoomTransform();
  return useCallback(() => {
    const { width, height } = dimensions();
    const { x, y, scale } = transform();
    return { x: (width / 2 - x) / scale, y: (height / 2 - y) / scale };
  }, [dimensions, transform]);
}
