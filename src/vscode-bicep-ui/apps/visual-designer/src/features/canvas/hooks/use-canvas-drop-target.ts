// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";
import type { ResourceTypeReference } from "@/core";

import { useGraph } from "@vscode-bicep-ui/components";
import { useAtomValue } from "jotai";
import { useCallback, useMemo } from "react";
import { canvasElementAtom, useGraphActions } from "@/core";

/** The canvas as a drop target for resources dragged from the palette. Points are client coordinates. */
export interface CanvasDropTarget {
  /** Whether a resource dropped at this point would land on the canvas. */
  canDropResourceAt: (clientPoint: Point) => boolean;
  /** Create a resource where it was dropped, converting the point to graph coordinates. */
  dropResourceAt: (resourceType: ResourceTypeReference, clientPoint: Point) => Promise<void>;
}

/** Usable anywhere inside `GraphProvider` and `GraphActionsProvider`; the canvas need not be an ancestor. */
export function useCanvasDropTarget(): CanvasDropTarget {
  const canvasElement = useAtomValue(canvasElementAtom);
  const { clientToGraph } = useGraph();
  const { createResourceAt } = useGraphActions();

  const canDropResourceAt = useCallback(
    ({ x, y }: Point) => {
      if (!canvasElement) {
        return false;
      }

      const bounds = canvasElement.getBoundingClientRect();
      const elementAtPoint = document.elementFromPoint(x, y);

      return (
        !!elementAtPoint &&
        canvasElement.contains(elementAtPoint) &&
        x >= bounds.left &&
        x <= bounds.right &&
        y >= bounds.top &&
        y <= bounds.bottom
      );
    },
    [canvasElement],
  );

  const dropResourceAt = useCallback(
    async (resourceType: ResourceTypeReference, clientPoint: Point) => {
      if (!canvasElement) {
        return;
      }

      await createResourceAt(resourceType, clientToGraph(clientPoint));
    },
    [canvasElement, createResourceAt, clientToGraph],
  );

  return useMemo(() => ({ canDropResourceAt, dropResourceAt }), [canDropResourceAt, dropResourceAt]);
}
