// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { RefObject } from "react";

import { useEffect, useEffectEvent } from "react";
import { useNodeInteractions } from "../context/node-interactions";
import { isGraphInteractiveTarget } from "../interactive";
import { useDragListener } from "./use-drag-listener";

const INTERACTIVE_PRESS_EVENTS = ["pointerdown", "mousedown", "touchstart"] as const;

/**
 * Reports a node's drags and double-clicks through the graph's events.
 *
 * A press on interactive content inside the node stops at the node, so the canvas neither focuses the
 * node nor pans. Double-clicks never reach the canvas, which would otherwise zoom.
 */
export function useNodeGestures(ref: RefObject<HTMLDivElement | null>, id: string) {
  const events = useNodeInteractions();
  const onDoubleClick = useEffectEvent(() => {
    if (events.mode !== "hand") events.onNodeDoubleClick?.(id);
  });

  useDragListener(
    ref,
    {
      onDragStart: () => events.onNodeDragStart(id),
      onDrag: (dx, dy) => events.onNodeDrag(id, dx, dy),
      onDragEnd: () => events.onNodeDragEnd(id),
    },
    // A press that pans, or a modified press that draws a marquee, leaves the node where it is.
    (event) =>
      events.draggable &&
      events.mode !== "hand" &&
      !(events.mode === "select" && (event.altKey || event.ctrlKey || event.metaKey)),
  );

  useEffect(() => {
    const element = ref.current;
    if (!element) {
      return;
    }

    const stopInteractivePress = (event: Event) => {
      if (isGraphInteractiveTarget(event.target)) {
        event.stopPropagation();
      }
    };
    const handleDoubleClick = (event: MouseEvent) => {
      event.stopPropagation();
      if (!isGraphInteractiveTarget(event.target)) {
        onDoubleClick();
      }
    };

    for (const type of INTERACTIVE_PRESS_EVENTS) {
      element.addEventListener(type, stopInteractivePress);
    }
    element.addEventListener("dblclick", handleDoubleClick);

    return () => {
      for (const type of INTERACTIVE_PRESS_EVENTS) {
        element.removeEventListener(type, stopInteractivePress);
      }
      element.removeEventListener("dblclick", handleDoubleClick);
    };
  }, [ref]);
}
