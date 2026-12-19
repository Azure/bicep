// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { usePanZoomTransformListener } from "@vscode-bicep-ui/components";
import { useId, useRef } from "react";
import { styled } from "styled-components";
import { useGraphTheme } from "../theme";

const defaultSpacing = 16;
const defaultDotRadius = 1;
const minScale = 0.95;

/**
 * How far the background reaches past each edge of the viewport, in pixels. Panning shifts it by less
 * than one dot spacing, which stays below this at every zoom, so it always covers the viewport.
 */
const overscan = 128;

/*
 * Panning moves the background with a transform on its own compositor layer, as it does the graph, so the
 * dots are drawn again only when the zoom changes their spacing.
 */
const $Svg = styled.svg<{ $background: string; $dotColor: string }>`
  overflow: visible;
  background-color: ${({ $background }) => $background};
  color: ${({ $dotColor }) => $dotColor};
  position: absolute;
  left: -${overscan}px;
  top: -${overscan}px;
  width: calc(100% + ${overscan * 2}px);
  height: calc(100% + ${overscan * 2}px);
  pointer-events: none;
  will-change: transform;
`;

function getEffectiveScale(actualScale: number): number {
  // This creates the looping effect where dots get dense, then suddenly sparse again
  if (actualScale <= minScale) {
    const scaleFactor = Math.floor(Math.log2(minScale / actualScale));
    return actualScale * Math.pow(2, scaleFactor);
  }

  return actualScale;
}

export function ViewportBackground() {
  const patternId = useId();
  const { viewport } = useGraphTheme();
  const svgRef = useRef<SVGSVGElement | null>(null);
  const patternRef = useRef<SVGPatternElement | null>(null);
  const circleRef = useRef<SVGCircleElement | null>(null);
  const spacingRef = useRef(defaultSpacing);

  usePanZoomTransformListener((x, y, scale) => {
    if (!svgRef.current || !patternRef.current || !circleRef.current) {
      return;
    }

    const effectiveScale = getEffectiveScale(scale);
    const spacing = defaultSpacing * effectiveScale;

    if (spacing !== spacingRef.current) {
      spacingRef.current = spacing;

      // The SVG starts `overscan` pixels before the viewport: offset the tiles so they still line up with it.
      const origin = (overscan % spacing).toString();
      patternRef.current.setAttribute("x", origin);
      patternRef.current.setAttribute("y", origin);

      const width = spacing.toString();
      const height = width;
      patternRef.current.setAttribute("width", width);
      patternRef.current.setAttribute("height", height);

      const offset = (-spacing / 2).toString();
      const patternTransform = `translate(${offset},${offset})`;
      patternRef.current.setAttribute("patternTransform", patternTransform);

      const dotRadius = defaultDotRadius * effectiveScale;
      const clampedDotRadius = Math.max(dotRadius, 0.5).toString();
      circleRef.current.setAttribute("cx", clampedDotRadius);
      circleRef.current.setAttribute("cy", clampedDotRadius);
      circleRef.current.setAttribute("r", clampedDotRadius);
    }

    svgRef.current.style.transform = `translate(${x % spacing}px, ${y % spacing}px)`;
  });

  return (
    <$Svg ref={svgRef} $background={viewport.background} $dotColor={viewport.dotColor}>
      <defs>
        <pattern
          ref={patternRef}
          id={patternId}
          x={overscan % defaultSpacing}
          y={overscan % defaultSpacing}
          width={defaultSpacing}
          height={defaultSpacing}
          patternUnits="userSpaceOnUse"
          patternTransform={`translate(-${defaultSpacing / 2},-${defaultSpacing / 2})`}
        >
          <circle ref={circleRef} cx="1" cy="1" r="1" fill="currentColor" />
        </pattern>
      </defs>
      <rect x="0" y="0" width="100%" height="100%" fill={`url(#${patternId})`} />
    </$Svg>
  );
}
