// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";
import type { Padding } from "../atoms";
import type { GraphLayout, MeasuredGraph } from "../types";
import type { LayoutPlan } from "./plan-layout";

import { anchorLayout, getSubgraph } from "./geometry";

/** Run only the requested scopes. Never publish half of a multi-container layout. */
export async function executeLayout<T>(
  plan: Exclude<LayoutPlan, { kind: "preserve" }>,
  measured: MeasuredGraph<T>,
  layout: GraphLayout<T>,
  signal: AbortSignal,
  padding: Padding,
  viewportCenter: () => Point,
) {
  if (plan.kind === "arrange") {
    const result = await layout(measured, signal);
    signal.throwIfAborted();
    return result && anchorLayout(measured, result, viewportCenter(), padding);
  }

  const positions = new Map<string, Point>();
  for (const [id, anchor] of plan.anchors) {
    const subtree = getSubgraph(measured, id);
    const result = await layout(subtree, signal);
    signal.throwIfAborted();
    if (!result) return null;
    for (const [key, point] of anchorLayout(subtree, result, anchor, padding).positions) {
      positions.set(key, point);
    }
  }
  return { positions, bounds: null };
}
