// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { MeasuredGraph, MeasuredNode } from "../types";

import { describe, expect, it } from "vitest";
import { hasSameLayoutInputs } from "../layout/geometry";

function measuredNode(overrides: Partial<MeasuredNode<string>> = {}): MeasuredNode<string> {
  return { id: "a", data: "resource", parentId: null, width: 220, height: 80, ...overrides };
}

describe("hasSameLayoutInputs", () => {
  const base: MeasuredGraph<string> = {
    nodes: [measuredNode({ id: "a" }), measuredNode({ id: "b" })],
    edges: [{ id: "a>b", sourceId: "a", targetId: "b" }],
  };

  it("returns false when the previous input is null", () => {
    expect(hasSameLayoutInputs(undefined, base)).toBe(false);
  });

  it("returns true for the same graph regardless of node and edge order", () => {
    const reordered: MeasuredGraph<string> = {
      nodes: [measuredNode({ id: "b" }), measuredNode({ id: "a" })],
      edges: [{ id: "a>b", sourceId: "a", targetId: "b" }],
    };
    expect(hasSameLayoutInputs(base, reordered)).toBe(true);
  });

  it("returns false when a node count differs", () => {
    const extra: MeasuredGraph<string> = { nodes: [...base.nodes, measuredNode({ id: "c" })], edges: base.edges };
    expect(hasSameLayoutInputs(base, extra)).toBe(false);
  });

  it("returns false when a measured size differs", () => {
    const widened: MeasuredGraph<string> = {
      nodes: [measuredNode({ id: "a", width: 221 }), measuredNode({ id: "b" })],
      edges: base.edges,
    };
    expect(hasSameLayoutInputs(base, widened)).toBe(false);
  });

  it("returns false when containment differs", () => {
    const reparented: MeasuredGraph<string> = {
      nodes: [measuredNode({ id: "a", parentId: "b" }), measuredNode({ id: "b" })],
      edges: base.edges,
    };
    expect(hasSameLayoutInputs(base, reparented)).toBe(false);
  });

  it("compares measured insets rather than the extent of a frame's children", () => {
    const frame = (width: number, bottom: number) => ({
      nodes: [
        measuredNode({ width, insets: { top: 50, right: 40, bottom, left: 40 } }),
        measuredNode({ id: "b", parentId: "a" }),
      ],
      edges: [],
    });
    expect(hasSameLayoutInputs(frame(320, 40), frame(480, 40))).toBe(true);
    expect(hasSameLayoutInputs(frame(320, 40), frame(320, 66))).toBe(false);
  });

  it("returns false when the edge set differs", () => {
    const rewired: MeasuredGraph<string> = {
      nodes: base.nodes,
      edges: [{ id: "b>a", sourceId: "b", targetId: "a" }],
    };
    expect(hasSameLayoutInputs(base, rewired)).toBe(false);
  });
});
