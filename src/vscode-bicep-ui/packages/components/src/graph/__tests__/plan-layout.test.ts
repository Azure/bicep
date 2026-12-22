// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { MeasuredGraph } from "../types";

import { expect, it } from "vitest";
import { projectGraph } from "../graph-projection";
import { planLayout, preparePlacement } from "../layout/plan-layout";

const center = { x: 25, y: 50 };
const node = (id: string) => ({ id, parentId: null, data: id, width: 120, height: 80 });

it("keeps neighbors in place when removing a dropped node unless other geometry changed", () => {
  const previous = { nodes: [node("a"), node("b"), { ...node("drop"), position: center }], edges: [] };
  const next = { nodes: [node("a"), node("b")], edges: [] };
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
  expect(planLayout(previous, next, placement, false).kind).toBe("preserve");
  expect(planLayout(previous, next, placement, true).kind).toBe("arrange");
  expect(
    planLayout(previous, { ...next, nodes: [node("a"), { ...node("b"), width: 240 }] }, placement, false).kind,
  ).toBe("arrange");
  expect(
    planLayout(previous, { ...next, edges: [{ id: "e", sourceId: "a", targetId: "b" }] }, placement, false).kind,
  ).toBe("arrange");
});

it("arranges unrelated dependency changes even when a container folds or opens", () => {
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
    const visible = next.nodes.filter((n) => projection.visible.nodes.has(n.id));
    expect(planLayout(previous, { nodes: visible, edges: [] }, placement, false).kind).toBe(
      collapsed ? "preserve" : "reveal",
    );
    expect(planLayout(previous, { nodes: visible, edges: [edge] }, placement, false).kind).toBe("arrange");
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
    return planLayout(previous, next, placement, reset);
  };
  expect(plan(revealed)).toEqual({ kind: "reveal", anchors: new Map([["group", center]]) });
  expect(plan(revealed, true).kind).toBe("arrange");
  expect(plan({ ...revealed, nodes: [...revealed.nodes, node("outside")] }).kind).toBe("arrange");
});
