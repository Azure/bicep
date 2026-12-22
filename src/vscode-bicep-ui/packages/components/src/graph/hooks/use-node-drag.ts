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

export function useNodeDrag<T>(
  projection: GraphProjection<T>,
  { onDraggingChange, onPositionsChange }: GraphProps<T>,
  layout: LayoutSession<T>,
) {
  const store = useGraphStore();
  const drags = useRef(new Map<string, { before: GraphPositions; ids: string[] }>());
  const start = useCallback(
    (id: string) => {
      const selectedNodeIds = store.get(selectedIdsAtom);
      const roots = selectedNodeIds.has(id) ? selectedNodeIds : [id];
      layout.interrupt(roots);
      store.set(bringToFrontAtom, id);
      const subtree = new Set<string>();
      for (const root of roots) {
        subtree.add(root);
        for (const child of getDescendantIds(projection.visible, root)) subtree.add(child);
      }
      const ids = getLeafIds(projection.visible).filter((key) => subtree.has(key));
      const current = store.get(nodePositionsAtom).centers;
      // A pending reveal may finish elsewhere during the drag. That change isn't part of its undo step.
      const moved = new Set(subtree);
      for (const key of ids) {
        if (projection.collapsedNodeIds.has(key)) {
          for (const child of getDescendantIds(projection.source, key)) moved.add(child);
        }
      }
      const before = new Map([...current].filter(([key]) => moved.has(key)));
      // A grab interrupts the spring at the drawn centers, but undo restores the previous targets.
      const centers = moveNodes(current, getDrawnCenters(store, ids), projection.source, projection.collapsedNodeIds);
      store.set(nodePositionsAtom, { centers, transition: "instant" });
      drags.current.set(id, { before, ids });
      if (drags.current.size === 1) onDraggingChange?.(true);
    },
    [layout, onDraggingChange, projection, store],
  );

  const move = useCallback(
    (id: string, dx: number, dy: number) => {
      const drag = drags.current.get(id);
      if (!drag) return;
      const current = store.get(nodePositionsAtom).centers;
      const centers = moveNodes(
        current,
        translateNodes(current, drag.ids, dx, dy),
        projection.source,
        projection.collapsedNodeIds,
      );
      store.set(nodePositionsAtom, { centers, transition: "instant" });
    },
    [projection, store],
  );

  const end = useCallback(
    (id: string) => {
      const drag = drags.current.get(id);
      if (!drag) return;
      drags.current.delete(id);
      if (!drags.current.size) onDraggingChange?.(false);
      const current = store.get(nodePositionsAtom).centers;
      const after = new Map([...current].filter(([key]) => drag.before.has(key)));
      onPositionsChange?.({ cause: "drag", before: drag.before, after });
    },
    [onDraggingChange, onPositionsChange, store],
  );

  return { onNodeDragStart: start, onNodeDrag: move, onNodeDragEnd: end };
}
