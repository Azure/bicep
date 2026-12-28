// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { D3ZoomEvent } from "d3-zoom";
import type { PropsWithChildren, ReactElement } from "react";

import { select } from "d3-selection";
import { zoom, zoomIdentity } from "d3-zoom";
import { useEffect, useLayoutEffect, useRef } from "react";
import { panZoomControlAtom, panZoomDimensionsAtom, panZoomTransformAtom, useSetAtom } from "./atoms";

import "d3-transition";

import useResizeObserver from "@react-hook/resize-observer";

/**
 * Props for the PanZoom component.
 */
type PanZoomProps = PropsWithChildren<{
  /**
   * The minimum scale value.
   */
  minimumScale?: number;

  /**
   * The maximum scale value.
   */
  maximumScale?: number;

  /**
   * The factor by which to zoom in or out when triggered programmatically.
   */
  defaultScaleFactor?: number;

  /**
   * The zoom transition settings to use when triggered programmatically.
   */
  transition?: {
    /**
     * The duration of the transition.
     */
    duration: number;
  };

  /**
   * Decides which input events start a pan or zoom. Defaults to d3-zoom's filter.
   */
  filter?: (event: Event) => boolean;

  /**
   * The class name for styling the component.
   */
  className?: string;
}>;

function defaultFilter(event: Event) {
  const { ctrlKey, button } = event as MouseEvent;
  return (!ctrlKey || event.type === "wheel") && !button;
}

/**
 * Component for panning and zooming gestures.
 *
 * @component
 * @param {PanZoomProps} props - The component props.
 * @param {number} [props.minimumScale=1/4] - The minimum scale value.
 * @param {number} [props.maximumScale=4] - The maximum scale value.
 * @param {number} [props.scaleFactor=1.4] - The factor by which to zoom in or out when triggered programmatically.
 * @param {Object} [props.transition={ duration: 400 }] - The zoom transition settings to use when triggered programmatically.
 * @param {number} [props.transition.duration=400] - The duration of the transition.
 * @param {string} [props.className] - The CSS class name for the component.
 * @param {ReactNode} props.children - The child components.
 * @returns {ReactElement} The rendered component.
 */
export function PanZoom({
  minimumScale = 1 / 4,
  maximumScale = 4,
  defaultScaleFactor = 1.15,
  transition = { duration: 400 },
  filter = defaultFilter,
  className,
  children,
}: PanZoomProps): ReactElement {
  const ref = useRef<HTMLDivElement>(null);
  const filterRef = useRef(filter);

  useLayoutEffect(() => {
    filterRef.current = filter;
  });
  const setPanZoomTransform = useSetAtom(panZoomTransformAtom);
  const setPanZoomDimensions = useSetAtom(panZoomDimensionsAtom);
  const setPanZoomControl = useSetAtom(panZoomControlAtom);

  useLayoutEffect(() => {
    if (!ref.current) {
      return;
    }

    const { width, height } = ref.current.getBoundingClientRect();
    setPanZoomDimensions({ width, height });
  });

  useResizeObserver(ref, (entry) => {
    const { width, height } = entry.contentRect;
    setPanZoomDimensions({ width, height });
  });

  useEffect(() => {
    if (!ref.current) {
      return;
    }

    const panZoomBehavior = zoom<HTMLDivElement, unknown>()
      .scaleExtent([minimumScale, maximumScale])
      .filter((event: Event) => filterRef.current(event))
      .on("zoom", ({ transform }: D3ZoomEvent<HTMLDivElement, unknown>) => {
        // Not deferred to the next frame: the canvas would trail the pointer, and the cursor, by a frame.
        const { x, y, k: scale } = transform;
        setPanZoomTransform({ x, y, scale });
      });

    // D3's zoom interpolator zooms out and back in even for a pure pan.
    const interpolateZoom = panZoomBehavior.interpolate();
    panZoomBehavior.interpolate((from, to) => {
      if (from[2] !== to[2]) return interpolateZoom(from, to);
      return (t) => [from[0] + (to[0] - from[0]) * t, from[1] + (to[1] - from[1]) * t, from[2]];
    });

    const selection = select(ref.current).call(panZoomBehavior);

    setPanZoomControl({
      reset: () => selection.transition().duration(transition.duration).call(panZoomBehavior.transform, zoomIdentity),
      zoomIn: (scaleFactor?: number) =>
        selection
          .transition()
          .duration(transition.duration)
          .call(panZoomBehavior.scaleBy, scaleFactor ?? defaultScaleFactor),
      zoomOut: (scaleFactor?: number) =>
        selection
          .transition()
          .duration(transition.duration)
          .call(panZoomBehavior.scaleBy, 1 / (scaleFactor ?? defaultScaleFactor)),
      transform: (x: number, y: number, scale: number, animate = true) => {
        const clammpedScale = Math.min(Math.max(scale, minimumScale), maximumScale);
        const transform = zoomIdentity.translate(x, y).scale(clammpedScale);
        if (animate && transition.duration > 0) {
          selection.interrupt().transition().duration(transition.duration).call(panZoomBehavior.transform, transform);
        } else {
          selection.interrupt().call(panZoomBehavior.transform, transform);
        }
      },
    });

    return () => {
      panZoomBehavior.on("zoom", null);
      setPanZoomControl(null);
    };
  }, [maximumScale, minimumScale, defaultScaleFactor, setPanZoomControl, setPanZoomTransform, transition.duration]);

  return (
    <div className={className} ref={ref} data-testid="pan-zoom">
      {children}
    </div>
  );
}
