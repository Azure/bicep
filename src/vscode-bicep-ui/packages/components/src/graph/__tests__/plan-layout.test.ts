// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { MeasuredGraph } from "../types";

import { expect, it } from "vitest";
import { projectGraph } from "../graph-projection";
import { planLayout, preparePlacement } from "../layout/plan-layout";

const center = { x: 25, y: 50 };
const node = (id: string) => ({ id, parentId: null, data: id, width: 120, height: 80 });

it.each([true, false])("uses the last frame center after losing its only child (previously folded: %s)", (folded) => {
  const previous = projectGraph({
    nodes: [node("group"), { ...node("child"), parentId: "group" }, node("other")],
    edges: [],
  });
  const next = projectGraph({ nodes: [node("group"), node("other")], edges: [] });
  const positions = new Map([["other", center]]);
  if (folded) positions.set("group", { x: 1, y: 2 });
  const frame = { x: 125, y: 150 };
  const placement = preparePlacement(next, previous, positions, center, () => frame);
  expect(placement.centers.get("group")).toEqual(frame);
  expect(planLayout(placement, false).kind).toBe("preserve");
});

it("keeps placed nodes in place after a removal, resize and edge change until reset", () => {
  const previous = { nodes: [node("a"), node("b"), node("removed")], edges: [] };
  const next = { nodes: [node("a"), { ...node("b"), width: 240 }], edges: [{ id: "e", sourceId: "a", targetId: "b" }] };
  const placement = preparePlacement(
    projectGraph(next),
    projectGraph(previous),
    new Map([
      ["a", center],
      ["b", center],
    ]),
    center,
    () => undefined,
  );
  expect(planLayout(placement, false).kind).toBe("preserve");
  expect(planLayout(placement, true).kind).toBe("arrange");
});

it("does not move unrelated nodes when a container folds or opens and dependencies change", () => {
  const previous = { nodes: [node("group"), node("a"), node("b")], edges: [] };
  const positions = new Map(previous.nodes.map((n) => [n.id, center]));
  const edge = { id: "a->b", sourceId: "a", targetId: "b" };
  for (const collapsed of [true, false]) {
    const next = {
      nodes: [{ ...node("group"), collapsed }, { ...node("child"), parentId: "group" }, node("a"), node("b")],
      edges: [edge],
    };
    const projection = projectGraph(next);
    const placement = preparePlacement(projection, projectGraph(previous), positions, center, () => center);
    expect(planLayout(placement, false).kind).toBe(collapsed ? "preserve" : "reveal");
  }
});

it("prioritizes whole-graph layout over laying out an opening subtree", () => {
  const previous = { nodes: [node("group")], edges: [] };
  const revealed: MeasuredGraph<string> = {
    nodes: [node("group"), { ...node("child"), parentId: "group" }],
    edges: [],
  };
  const plan = (next: MeasuredGraph<string>, reset = false) => {
    const placement = preparePlacement(
      projectGraph(next),
      projectGraph(previous),
      new Map([["group", center]]),
      center,
      () => undefined,
    );
    return planLayout(placement, reset);
  };
  expect(plan(revealed)).toEqual({ kind: "reveal", anchors: new Map([["group", center]]) });
  expect(plan(revealed, true).kind).toBe("arrange");
  expect(plan({ ...revealed, nodes: [...revealed.nodes, node("outside")] }).kind).toBe("arrange");
});
