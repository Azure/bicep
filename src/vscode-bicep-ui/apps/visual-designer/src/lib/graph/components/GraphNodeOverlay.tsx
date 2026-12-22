// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { PropsWithChildren } from "react";

import { useGetPanZoomTransform, usePanZoomTransformListener } from "@vscode-bicep-ui/components";
import { atom } from "jotai";
import { useCallback, useLayoutEffect, useMemo, useRef } from "react";
import { styled } from "styled-components";
import { nodesByIdAtom, viewportElementAtom } from "../atoms";
import { useGraphStore, useGraphValue } from "../context/graph-store";

const $Overlay = styled.div`
  position: absolute;
  left: 0;
  top: 0;
  width: max-content;
  visibility: hidden;
  z-index: 300;
`;

type GraphNodeOverlayProps = PropsWithChildren<{
  nodeId: string;
  /** Distance from the node and minimum clearance at viewport edges, in pixels. */
  gap?: number;
  margin?: number;
  /** In graph units, inset the anchor and constrain it to a container's header. */
  inset?: number;
  headerHeight?: number;
}>;

/** A screen-sized overlay aligned to the visible part of a moving node's upper right corner. */
export function GraphNodeOverlay({
  nodeId,
  gap = 12,
  margin = 4,
  inset = 0,
  headerHeight,
  children,
}: GraphNodeOverlayProps) {
  const ref = useRef<HTMLDivElement>(null);
  const store = useGraphStore();
  const viewport = useGraphValue(viewportElementAtom);
  const getTransform = useGetPanZoomTransform();
  const anchor = useMemo(
    () =>
      atom((get) => {
        const node = get(nodesByIdAtom)[nodeId];
        if (!node) return null;
        const box = get(node.boxAtom);
        if (!box) return null;
        return { box, isContainer: get(node.childIdsAtom).length > 0 && get(node.isPlacedAtom) };
      }),
    [nodeId],
  );

  const place = useCallback(() => {
    const element = ref.current;
    if (!element || !viewport) return;
    const snapshot = store.get(anchor);
    if (!snapshot) {
      element.style.visibility = "hidden";
      return;
    }
    const { box, isContainer } = snapshot;
    const { x, y, scale } = getTransform();
    const left = (box.min.x + inset) * scale + x;
    const right = (box.max.x - inset) * scale + x;
    const top = (box.min.y + inset) * scale + y;
    const bottom = (box.max.y - inset) * scale + y;
    const anchorBottom =
      isContainer && headerHeight !== undefined ? Math.min(bottom, top + headerHeight * scale) : bottom;
    const { clientWidth: width, clientHeight: height } = viewport;
    const above = top - gap - element.offsetHeight;
    const preferred = above >= margin ? above : anchorBottom + gap;
    const offsetX = Math.min(
      Math.max(Math.min(right, width) - element.offsetWidth, margin),
      width - element.offsetWidth - margin,
    );
    const offsetY = Math.min(Math.max(preferred, margin), height - element.offsetHeight - margin);
    element.style.transform = `translate(${Math.round(offsetX)}px, ${Math.round(offsetY)}px)`;
    element.style.visibility = right > 0 && left < width && bottom > 0 && top < height ? "visible" : "hidden";
  }, [anchor, gap, getTransform, headerHeight, inset, margin, store, viewport]);

  useLayoutEffect(() => {
    if (!viewport || !ref.current) return;
    place();
    const unsubscribe = store.sub(anchor, place);
    const observer = new ResizeObserver(place);
    observer.observe(viewport);
    observer.observe(ref.current);
    return () => {
      unsubscribe();
      observer.disconnect();
    };
  }, [anchor, place, store, viewport]);
  usePanZoomTransformListener(place);

  return <$Overlay ref={ref}>{children}</$Overlay>;
}
