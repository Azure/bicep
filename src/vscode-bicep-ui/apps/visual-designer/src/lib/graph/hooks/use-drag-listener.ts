// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { D3DragEvent, SubjectPosition } from "d3-drag";
import type { RefObject } from "react";

import { useGetPanZoomTransform } from "@vscode-bicep-ui/components";
import { drag } from "d3-drag";
import { select } from "d3-selection";
import { useEffect, useEffectEvent } from "react";
import { isGraphInteractiveTarget } from "../interactive";

export interface DragListeners {
  /** Called once, on the first movement. A press that is released without moving is a click. */
  onDragStart: () => void;
  /** Called on every movement with the distance moved in graph coordinates. */
  onDrag: (dx: number, dy: number) => void;
  /** Called when a drag that started moving is released, or its element goes away mid-drag. */
  onDragEnd: () => void;
}

/**
 * Reports drags of an element, except those that start on interactive content inside it, or that `canStart`
 * declines when the press begins or turns into a drag.
 */
export function useDragListener(
  ref: RefObject<HTMLDivElement | null>,
  listeners: DragListeners,
  canStart: (event: MouseEvent) => boolean = () => true,
) {
  const getPanZoomTransform = useGetPanZoomTransform();
  const onDragStart = useEffectEvent(listeners.onDragStart);
  const onDrag = useEffectEvent(listeners.onDrag);
  const onDragEnd = useEffectEvent(listeners.onDragEnd);
  const isStartAllowed = useEffectEvent(canStart);

  useEffect(() => {
    if (!ref.current) {
      return;
    }

    const selection = select(ref.current);
    let phase: "pressed" | "dragging" | "idle" = "idle";
    const dragBehavior = drag<HTMLDivElement, unknown>()
      .filter(
        (event: MouseEvent) =>
          isStartAllowed(event) && !event.ctrlKey && !event.button && !isGraphInteractiveTarget(event.target),
      )
      .on("start", () => {
        phase = "pressed";
      })
      .on("drag", ({ dx, dy, sourceEvent }: D3DragEvent<HTMLDivElement, unknown, SubjectPosition>) => {
        if (phase === "idle" || (dx === 0 && dy === 0)) {
          return;
        }

        if (phase === "pressed") {
          // An edit or history replay may have started since pointer-down. Reject the entire gesture.
          if (!isStartAllowed(sourceEvent)) {
            phase = "idle";
            return;
          }
          phase = "dragging";
          onDragStart();
        }

        const { scale } = getPanZoomTransform();

        onDrag(dx / scale, dy / scale);
      })
      .on("end", () => {
        if (phase === "dragging") onDragEnd();
        phase = "idle";
      });

    selection.call(dragBehavior);

    return () => {
      selection.on(".drag", null);

      // A node removed mid-drag never sees the release, so end the drag here for whoever tracks it.
      if (phase === "dragging") onDragEnd();
      phase = "idle";
    };
  }, [ref, getPanZoomTransform]);
}
