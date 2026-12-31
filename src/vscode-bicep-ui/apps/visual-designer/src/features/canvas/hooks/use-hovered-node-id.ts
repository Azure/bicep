// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";

import { usePanZoomTransformListener } from "@vscode-bicep-ui/components";
import { useCallback, useEffect, useRef, useState } from "react";
import { NODE_TOOLBAR_SELECTOR } from "../components/NodeToolbar";

const SHOW_DELAY = 150;
const HIDE_DELAY = 300;

function hoverTarget(target: EventTarget | null, current: string | null) {
  if (!(target instanceof Element)) return null;
  if (target.closest(NODE_TOOLBAR_SELECTOR)) return current;
  return target.closest<HTMLElement>("[data-node-id]")?.dataset.nodeId ?? null;
}

/** Wait for hover to settle, and leave time to cross the gap between a node and its toolbar. */
export function useHoveredNodeId(canvas: HTMLElement | null) {
  const [hovered, setHovered] = useState<string | null>(null);
  const onCameraChange = useRef<(() => void) | null>(null);
  const checkHover = useCallback(() => onCameraChange.current?.(), []);
  usePanZoomTransformListener(checkHover);

  useEffect(() => {
    if (!canvas) return;

    let current: string | null = null;
    let pending: string | null = null;
    let pointer: Point | null = null;
    let hoverTimer: ReturnType<typeof setTimeout> | undefined;
    let cameraTimer: ReturnType<typeof setTimeout> | undefined;

    const show = (nodeId: string | null) => {
      current = nodeId;
      setHovered(nodeId);
    };

    const settle = (nodeId: string | null) => {
      clearTimeout(cameraTimer);
      if (nodeId === pending) return;
      pending = nodeId;
      clearTimeout(hoverTimer);
      if (nodeId !== current) {
        hoverTimer = setTimeout(() => show(nodeId), nodeId === null ? HIDE_DELAY : SHOW_DELAY);
      }
    };

    // A pan can move the toolbar away from a stationary pointer. Hit-test once after the camera settles.
    onCameraChange.current = () => {
      if (!pointer || !pending) return;
      clearTimeout(cameraTimer);
      cameraTimer = setTimeout(() => {
        if (!pointer) return;
        const target = document.elementFromPoint(pointer.x, pointer.y);
        if (hoverTarget(target, current) === current) return;
        clearTimeout(hoverTimer);
        pending = null;
        show(null);
      }, HIDE_DELAY);
    };

    const onPointerMove = (event: PointerEvent) => {
      if (event.pointerType === "touch") return;
      pointer = { x: event.clientX, y: event.clientY };
      settle(hoverTarget(event.target, current));
    };
    const onPointerLeave = () => {
      pointer = null;
      settle(null);
    };

    canvas.addEventListener("pointermove", onPointerMove);
    canvas.addEventListener("pointerleave", onPointerLeave);
    return () => {
      clearTimeout(hoverTimer);
      clearTimeout(cameraTimer);
      onCameraChange.current = null;
      canvas.removeEventListener("pointermove", onPointerMove);
      canvas.removeEventListener("pointerleave", onPointerLeave);
    };
  }, [canvas]);

  return hovered;
}
