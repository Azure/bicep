// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { NodeState, Size } from "../atoms";
import type { ContainerInsets } from "../types";

import { useCallback, useLayoutEffect, useRef } from "react";
import { defaultInsets, intrinsicSizeRevisionAtom, sameInsets } from "../atoms";
import { useGraphStore } from "../context/graph-store";
import { cancelWrite, scheduleWrite } from "./batched-writes";

// Measure both boxes in the same coordinate system, then undo the camera's uniform scale.
function measureInsets(frame: HTMLElement, region: HTMLElement): ContainerInsets | null {
  const outer = frame.getBoundingClientRect();
  if (!outer.width || !outer.height) return null;
  const inner = region.getBoundingClientRect();
  const scale = frame.offsetWidth / outer.width;
  const pixels = (distance: number) => Math.max(0, Math.round(distance * scale));
  return {
    top: pixels(inner.top - outer.top),
    left: pixels(inner.left - outer.left),
    right: pixels(outer.right - inner.right),
    bottom: pixels(outer.bottom - inner.bottom),
  };
}

// Run observer-driven reads together, before the microtask that flushes graph writes.
const pendingMeasurements = new Set<() => void>();

function flushMeasurements() {
  for (const measure of pendingMeasurements) measure();
  pendingMeasurements.clear();
}

function observeInsets(frame: HTMLElement, region: HTMLElement, measure: () => void) {
  let outer: ResizeObserverSize | undefined;
  let inner: ResizeObserverSize | undefined;
  const observer = new ResizeObserver((entries) => {
    const previousOuter = outer;
    const previousInner = inner;
    for (const entry of entries) {
      if (entry.target === frame) outer = entry.borderBoxSize[0];
      if (entry.target === region) inner = entry.borderBoxSize[0];
    }
    // When only the child bounds change, the frame and region grow by the same amount.
    if (!outer || !inner) return;
    if (
      previousOuter &&
      previousInner &&
      outer.inlineSize - inner.inlineSize === previousOuter.inlineSize - previousInner.inlineSize &&
      outer.blockSize - inner.blockSize === previousOuter.blockSize - previousInner.blockSize
    ) {
      return;
    }

    // Publishing geometry inside ResizeObserver would resize its own targets during delivery.
    if (!pendingMeasurements.size) requestAnimationFrame(flushMeasurements);
    pendingMeasurements.add(measure);
  });
  observer.observe(frame, { box: "border-box" });
  observer.observe(region, { box: "border-box" });
  return () => {
    observer.disconnect();
    pendingMeasurements.delete(measure);
    cancelWrite(region);
  };
}

export function useContainerInsets(node: NodeState, enabled: boolean) {
  const store = useGraphStore();
  const regionRef = useRef<HTMLElement | null>(null);
  const regionSizeRef = useRef<Size | null>(null);
  const measureRef = useRef<(() => void) | null>(null);
  const attachRegion = useCallback(
    (region: HTMLDivElement | null) => {
      if (!region || !enabled) return;
      const frame = region.closest<HTMLElement>("[data-graph-frame]");
      if (!frame) throw new Error("The child region must be inside its graph frame.");
      regionRef.current = region;
      const size = regionSizeRef.current;
      if (size && frame.dataset.nodeKind === "compound") {
        region.style.width = `${size.width}px`;
        region.style.height = `${size.height}px`;
      }
      const measure = () => {
        // The real child nodes are siblings of the frame and don't inherit the renderer's CSS zoom.
        const parent = region.parentElement;
        if (parent && parent.currentCSSZoom && region.currentCSSZoom !== frame.currentCSSZoom) {
          const zoom = frame.currentCSSZoom / parent.currentCSSZoom;
          scheduleWrite(region, () => {
            region.style.zoom = String(zoom);
          });
        }
        const next = measureInsets(frame, region);
        if (!next || sameInsets(store.get(node.insetsAtom), next)) return;
        store.set(node.insetsAtom, next);
        store.set(intrinsicSizeRevisionAtom, (revision) => revision + 1);
      };
      measureRef.current = measure;
      const disconnect = observeInsets(frame, region, measure);
      return () => {
        disconnect();
        regionRef.current = null;
        measureRef.current = null;
      };
    },
    [enabled, node, store],
  );

  // NodeLayer needs current measurements before it commits this graph version.
  useLayoutEffect(() => {
    if (!enabled) return;
    if (measureRef.current) measureRef.current();
    else store.set(node.insetsAtom, defaultInsets);
  });
  return { attachRegion, regionRef, regionSizeRef };
}
