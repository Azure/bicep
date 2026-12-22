// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { usePanZoomTransform } from "@vscode-bicep-ui/components";
import { atom } from "jotai";
import { useMemo } from "react";
import { gestureInProgressAtom, graphBoundsAtom, nodesByIdAtom } from "../atoms";
import { useGraphValue } from "../context/graph-store";

export function useGraphBounds() {
  return useGraphValue(graphBoundsAtom);
}

export function useGraphZoom() {
  return usePanZoomTransform().scale;
}

/** Project the padded graph bounds to viewport pixels, without exposing the camera transform. */
export function useGraphBoundsInViewport(padding = 0) {
  const bounds = useGraphBounds();
  const { x, y, scale } = usePanZoomTransform();
  if (!bounds) return null;
  return {
    x: (bounds.min.x - padding) * scale + x,
    y: (bounds.min.y - padding) * scale + y,
    width: (bounds.max.x - bounds.min.x + 2 * padding) * scale,
    height: (bounds.max.y - bounds.min.y + 2 * padding) * scale,
  };
}

export function useIsNodeVisible(id: string | null) {
  return useGraphValue(useMemo(() => atom((get) => id !== null && !!get(nodesByIdAtom)[id]), [id]));
}

export function useIsGraphInteracting() {
  return useGraphValue(gestureInProgressAtom);
}
