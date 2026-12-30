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
  nodePositionsAtom,
  setGraphAtom,
} from "../atoms";
import { getDescendantIds, isDescendant } from "../graph-projection";
import { getLeafIds, moveNodes, retainNodePositions, translateNodes } from "../positions";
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
  private settled?: GraphProjection<T>;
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

  getPositions(): GraphPositions {
    const { centers } = this.store.get(nodePositionsAtom);
    if (this.settled === this.projection || !this.placement?.provisionalIds.size) return centers;
    const placed = new Map(centers);
    for (const id of this.placement.provisionalIds) placed.delete(id);
    return placed;
  }

  present(projection: GraphProjection<T>) {
    const { store } = this;
    const previous = this.projection;
    const positions = retainNodePositions(this.getPositions(), projection.source);
    this.projection = projection;
    const placement = preparePlacement(projection, this.settled, positions, this.viewportCenter(), (id) => {
      const box = getNodeTargetBox(store, id);
      return box ? getBoxCenter(box) : undefined;
    });
    this.placement = placement;
    if ((placement.replacing && placement.provisionalIds.size && !this.active) || !projection.visible.nodes.size)
      store.set(layoutReadyAtom, false);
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
    if (this.settled === projection && !this.reset) return;
    const plan = planLayout(placement, !!this.reset);
    if (plan.kind === "preserve") {
      this.cancel();
      // Hidden edits can change the bounds of a previously laid-out subtree.
      // Translate it as a unit, preserving the user's arrangement inside it.
      for (const id of this.settled?.collapsedNodeIds ?? []) {
        if (projection.collapsedNodeIds.has(id) || !projection.visible.nodes.has(id)) continue;
        const { centers } = store.get(nodePositionsAtom);
        const anchor = centers.get(id);
        const frame = getNodeTargetBox(store, id);
        if (!anchor || !frame) continue;
        const center = getBoxCenter(frame);
        const dx = anchor.x - center.x;
        const dy = anchor.y - center.y;
        if (!dx && !dy) continue;
        const changes = translateNodes(centers, getDescendantIds(projection.source, id), dx, dy);
        store.set(nodePositionsAtom, { centers: new Map([...centers, ...changes]), transition: "instant" });
      }
      this.settled = projection;
      store.set(layoutReadyAtom, true);
      return;
    }
    const measured = measureGraph(store, projection.visible);
    if (this.active && this.active.reset === !!this.reset && hasSameLayoutInputs(this.active.measured, measured)) {
      return;
    }
    this.active?.controller.abort();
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
    this.revealUnplaced();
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

  private revealUnplaced() {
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
    this.settled = projection;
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
      const layout = await executeLayout(plan, measured, this.options.layout, signal, this.viewportCenter);
      if (signal.aborted) return;
      if (!layout) {
        this.revealUnplaced();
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
              new Set(this.settled?.visible.nodes.keys()),
            );
      const after = moveNodes(before, targets, projection.source, projection.collapsedNodeIds);
      store.set(nodePositionsAtom, { centers: after, transition: "animate" });
      this.settled = projection;
      const { options } = this;
      if (opening && layout.bounds) this.fit(layout.bounds, options.reduceMotion ? "instant" : "follow-nodes");
      if (request.reset) options.onPositionsChange?.({ cause: "reset", before, after });
      outcome = "applied";
    } catch (error) {
      if (signal.aborted) return;
      outcome = "failed";
      this.revealUnplaced();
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
