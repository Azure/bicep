// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Box, Point } from "@vscode-bicep-ui/math";
import type { createStore } from "jotai";
import type { GraphProjection } from "../graph-projection";
import type { FitViewMotion } from "../hooks/use-fit-view";
import type { GraphPositions, GraphProps, MeasuredGraph, ResetOutcome } from "../types";
import type { LayoutPlan } from "./plan-layout";

import { getBoxCenter } from "@vscode-bicep-ui/math";
import {
  bringToFrontAtom,
  getNodeTargetBox,
  graphCommittedAtom,
  layoutReadyAtom,
  nodePaddingAtom,
  nodePositionsAtom,
  setGraphAtom,
} from "../atoms";
import { isDescendant } from "../graph-projection";
import { getLeafIds, moveNodes, retainNodePositions } from "../positions";
import { executeLayout } from "./execute-layout";
import { hasSameLayoutInputs, keepFocusedNodeInPlace, measureGraph } from "./geometry";
import { planLayout, preparePlacement } from "./plan-layout";

type LayoutOptions<T> = Pick<GraphProps<T>, "layout" | "reduceMotion" | "onPositionsChange" | "onLayoutError">;

interface LayoutRequest<T> {
  controller: AbortController;
  measured: MeasuredGraph<T>;
  plan: Exclude<LayoutPlan, { kind: "preserve" }>;
  reset: boolean;
}

/** A submission can change the rendered content without superseding an in-flight layout. */
export class LayoutSession<T> {
  private projection?: GraphProjection<T>;
  private placement?: ReturnType<typeof preparePlacement>;
  private settled?: { projection: GraphProjection<T>; measured: MeasuredGraph<T> };
  private active?: LayoutRequest<T>;
  private reset?: PromiseWithResolvers<ResetOutcome>;

  constructor(
    private readonly store: ReturnType<typeof createStore>,
    private readonly viewportCenter: () => Point,
    private readonly fit: (bounds: Box, motion: FitViewMotion) => void,
    private options: LayoutOptions<T>,
  ) {}

  configure(options: LayoutOptions<T>) {
    this.options = options;
  }

  present(projection: GraphProjection<T>) {
    const { store } = this;
    const previous = this.projection;
    this.projection = projection;
    const positions = retainNodePositions(store.get(nodePositionsAtom).centers, projection.source);
    const placement = preparePlacement(projection, this.settled?.projection, positions, this.viewportCenter(), (id) => {
      const box = getNodeTargetBox(store, id);
      return box ? getBoxCenter(box) : undefined;
    });
    this.placement = placement;
    if ((placement.replacing && !this.active) || !projection.visible.nodes.size) store.set(layoutReadyAtom, false);
    if (!projection.visible.nodes.size) {
      this.cancel();
      this.settled = undefined;
    }
    store.set(nodePositionsAtom, { centers: placement.centers, transition: "instant" });
    store.set(setGraphAtom, {
      nodes: [...projection.visible.nodes.values()],
      edges: [...projection.visible.edges.values()],
    });
    for (const id of previous?.collapsedNodeIds ?? []) {
      if (!projection.collapsedNodeIds.has(id) && projection.visible.nodes.has(id)) store.set(bringToFrontAtom, id);
    }
  }

  measure() {
    const { projection, placement, store } = this;
    if (!projection || !placement || !projection.visible.nodes.size) return;
    const measured = measureGraph(store, projection.visible);
    if (this.active && this.active.reset === !!this.reset && hasSameLayoutInputs(this.active.measured, measured)) {
      return;
    }

    this.active?.controller.abort();
    this.active = undefined;
    const plan = planLayout(this.settled?.measured, measured, placement, !!this.reset);
    if (plan.kind === "preserve") {
      this.settled = { projection, measured };
      store.set(layoutReadyAtom, true);
      return;
    }
    const request = { controller: new AbortController(), plan, measured, reset: !!this.reset };
    this.active = request;
    void this.run(request);
  }

  resetLayout() {
    if (this.reset) return this.reset.promise;
    if (!this.projection?.visible.nodes.size) return Promise.resolve<ResetOutcome>("cancelled");
    const pending = Promise.withResolvers<ResetOutcome>();
    this.reset = pending;
    if (this.store.get(graphCommittedAtom)) this.measure();
    return pending.promise;
  }

  restorePositions(changes: GraphPositions) {
    if (!this.projection) return;
    const { source, collapsedNodeIds } = this.projection;
    const valid = new Map([...changes].filter(([id]) => source.nodes.has(id)).map(([id, p]) => [id, { ...p }]));
    if (!valid.size) return;
    this.interrupt(valid.keys());
    const centers = moveNodes(this.store.get(nodePositionsAtom).centers, valid, source, collapsedNodeIds);
    this.store.set(nodePositionsAtom, { centers, transition: "animate" });
  }

  /** A drag elsewhere must not strand unmeasured children inside an opening frame. */
  interrupt(ids: Iterable<string>) {
    const request = this.active;
    const projection = this.projection;
    if (!request || !projection) return;
    if (request.plan.kind === "reveal") {
      const moved = [...ids];
      const overlaps = [...request.plan.anchors.keys()].some((root) =>
        moved.some(
          (id) =>
            id === root || isDescendant(projection.visible, id, root) || isDescendant(projection.visible, root, id),
        ),
      );
      if (!overlaps) return;
    }
    this.revealUnplaced(request);
    this.cancel();
  }

  cancel() {
    this.active?.controller.abort();
    this.active = undefined;
    this.finishReset("cancelled");
  }

  private finishReset(outcome: ResetOutcome) {
    this.reset?.resolve(outcome);
    this.reset = undefined;
  }

  private revealUnplaced(request: LayoutRequest<T>) {
    const { store, projection, placement } = this;
    if (!projection || !placement) return;
    const centers = new Map(store.get(nodePositionsAtom).centers);
    for (const [root, anchor] of placement.anchors) {
      for (const id of getLeafIds(projection.visible)) {
        if (!centers.has(id) && isDescendant(projection.visible, id, root)) centers.set(id, anchor);
      }
    }
    store.set(nodePositionsAtom, { centers, transition: "instant" });
    store.set(layoutReadyAtom, true);
    this.settled = { projection, measured: request.measured };
  }

  private async run(request: LayoutRequest<T>) {
    const {
      controller: { signal },
      measured,
      plan,
    } = request;
    const { store } = this;
    let outcome: ResetOutcome = "cancelled";
    try {
      const layout = await executeLayout(
        plan,
        measured,
        this.options.layout,
        signal,
        store.get(nodePaddingAtom),
        this.viewportCenter,
      );
      if (signal.aborted) return;
      if (!layout) {
        this.revealUnplaced(request);
        return;
      }
      const opening = !store.get(layoutReadyAtom);
      if (opening) {
        await new Promise(requestAnimationFrame);
        if (signal.aborted) return;
        store.set(layoutReadyAtom, true);
        await new Promise(requestAnimationFrame);
        if (signal.aborted) return;
      }
      const projection = this.projection;
      if (!projection) return;
      const before = store.get(nodePositionsAtom).centers;
      const targets =
        opening || plan.kind === "reveal"
          ? layout.positions
          : keepFocusedNodeInPlace(
              layout.positions,
              before,
              this.viewportCenter(),
              new Set(this.settled?.projection.visible.nodes.keys()),
            );
      const after = moveNodes(before, targets, projection.source, projection.collapsedNodeIds);
      store.set(nodePositionsAtom, { centers: after, transition: "animate" });
      this.settled = { projection, measured };
      const { options } = this;
      if (opening && layout.bounds) this.fit(layout.bounds, options.reduceMotion ? "instant" : "follow-nodes");
      if (request.reset) options.onPositionsChange?.({ cause: "reset", before, after });
      outcome = "applied";
    } catch (error) {
      if (signal.aborted) return;
      outcome = "failed";
      this.revealUnplaced(request);
      const { onLayoutError } = this.options;
      if (onLayoutError) onLayoutError(error);
      else console.error("Graph layout failed:", error);
    } finally {
      if (this.active === request) {
        this.active = undefined;
        this.finishReset(outcome);
      }
    }
  }
}
