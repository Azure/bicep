// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphProjection } from "../graph-projection";
import type { LayoutSession } from "../layout/layout-session";
import type { GraphPositions, GraphProps } from "../types";

import { useCallback, useRef } from "react";
import { bringToFrontAtom, getDrawnCenters, nodePositionsAtom, selectedIdsAtom } from "../atoms";
import { useGraphStore } from "../context/graph-store";
import { getDescendantIds } from "../graph-projection";
import { getLeafIds, moveNodes, translateNodes } from "../positions";

type DragSession = {
  initialPositions: GraphPositions;
  movingNodeIds: string[];
  draggedNodeCount: number;
};

export function useNodeDrag<T>(
  projection: GraphProjection<T>,
  { onDraggingChange, onPositionsChange }: GraphProps<T>,
  layout: LayoutSession<T>,
) {
  const store = useGraphStore();
  const activeDrags = useRef(new Map<string, DragSession>());

  const start = useCallback(
    (id: string) => {
      const selectedNodeIds = store.get(selectedIdsAtom);
      const draggedNodeIds = selectedNodeIds.has(id) ? selectedNodeIds : new Set([id]);
      layout.interrupt(draggedNodeIds);
      store.set(bringToFrontAtom, id);

      // Expanded containers follow their children; only visible leaves move directly.
      const affectedIds = new Set(draggedNodeIds);
      for (const root of draggedNodeIds) {
        for (const child of getDescendantIds(projection.visible, root)) affectedIds.add(child);
      }
      const movingNodeIds = getLeafIds(projection.visible).filter((nodeId) => affectedIds.has(nodeId));

      // Undo also needs the hidden descendants that move with a collapsed container.
      for (const nodeId of movingNodeIds) {
        if (projection.collapsedNodeIds.has(nodeId)) {
          for (const child of getDescendantIds(projection.source, nodeId)) affectedIds.add(child);
        }
      }
      const current = store.get(nodePositionsAtom).centers;
      const initialPositions = new Map([...current].filter(([nodeId]) => affectedIds.has(nodeId)));
      // A grab interrupts the spring at the drawn centers, but undo restores the previous targets.
      const centers = moveNodes(
        current,
        getDrawnCenters(store, movingNodeIds),
        projection.source,
        projection.collapsedNodeIds,
      );
      store.set(nodePositionsAtom, { centers, transition: "instant" });
      activeDrags.current.set(id, { initialPositions, movingNodeIds, draggedNodeCount: draggedNodeIds.size });
      if (activeDrags.current.size === 1) onDraggingChange?.(true);
    },
    [layout, onDraggingChange, projection, store],
  );

  const move = useCallback(
    (id: string, dx: number, dy: number) => {
      const drag = activeDrags.current.get(id);
      if (!drag) return;
      const current = store.get(nodePositionsAtom).centers;
      const centers = moveNodes(
        current,
        translateNodes(current, drag.movingNodeIds, dx, dy),
        projection.source,
        projection.collapsedNodeIds,
      );
      store.set(nodePositionsAtom, { centers, transition: "instant" });
    },
    [projection, store],
  );

  const end = useCallback(
    (id: string) => {
      const drag = activeDrags.current.get(id);
      if (!drag) return;
      activeDrags.current.delete(id);
      if (activeDrags.current.size === 0) onDraggingChange?.(false);
      const current = store.get(nodePositionsAtom).centers;
      const after = new Map([...current].filter(([nodeId]) => drag.initialPositions.has(nodeId)));
      onPositionsChange?.({
        cause: "drag",
        nodeId: id,
        draggedNodeCount: drag.draggedNodeCount,
        before: drag.initialPositions,
        after,
      });
    },
    [onDraggingChange, onPositionsChange, store],
  );

  return { onNodeDragStart: start, onNodeDrag: move, onNodeDragEnd: end };
}
