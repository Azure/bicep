// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphProjection } from "../graph-projection";
import type { GraphProps, NodeClickModifiers } from "../types";

import { useCallback, useLayoutEffect, useRef } from "react";
import { bringToFrontAtom, selectedIdsAtom } from "../atoms";
import { useGraphStore } from "../context/graph-store";

export function useGraphSelection<T>(
  projection: GraphProjection,
  { selectedNodeIds, onSelectionChange, onNodeClick, mode }: GraphProps<T>,
) {
  const store = useGraphStore();
  const marqueeBase = useRef<ReadonlySet<string>>(new Set());
  const select = useCallback(
    (next: ReadonlySet<string>) => {
      const current = store.get(selectedIdsAtom);
      if (next.size === current.size && [...next].every((id) => current.has(id))) return;
      if (!selectedNodeIds) store.set(selectedIdsAtom, next);
      onSelectionChange?.(next);
    },
    [onSelectionChange, selectedNodeIds, store],
  );

  useLayoutEffect(() => {
    const selected = selectedNodeIds ?? store.get(selectedIdsAtom);
    const visible = new Set([...selected].filter((id) => projection.visible.nodes.has(id)));
    if (visible.size !== selected.size) {
      store.set(selectedIdsAtom, visible);
      onSelectionChange?.(visible);
    } else if (selectedNodeIds) store.set(selectedIdsAtom, selectedNodeIds);
  }, [projection, onSelectionChange, selectedNodeIds, store]);

  const click = useCallback(
    (id: string | null, modifiers: NodeClickModifiers) => {
      if (mode === "select") {
        const next = new Set(modifiers.additive ? store.get(selectedIdsAtom) : []);
        if (id !== null && !next.delete(id)) {
          next.add(id);
          store.set(bringToFrontAtom, id);
        }
        select(next);
      }
      onNodeClick?.(id, modifiers);
    },
    [mode, onNodeClick, select, store],
  );
  const start = useCallback(
    ({ additive }: NodeClickModifiers) => {
      marqueeBase.current = additive ? store.get(selectedIdsAtom) : new Set();
    },
    [store],
  );
  const change = useCallback((ids: string[]) => select(new Set([...marqueeBase.current, ...ids])), [select]);

  return { onNodeClick: click, onMarqueeStart: start, onMarqueeChange: change };
}
