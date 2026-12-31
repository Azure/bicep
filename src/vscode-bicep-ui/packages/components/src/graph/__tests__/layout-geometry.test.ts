// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { describe, expect, it } from "vitest";
import { anchorLayout, getSubgraph, keepFocusedNodeInPlace } from "../layout/geometry";

function edge(sourceId: string, targetId: string) {
  return { id: `${sourceId}->${targetId}`, sourceId, targetId };
}

describe("getSubgraph", () => {
  const measured = (id: string, parentId: string | null) => ({
    id,
    data: "resource",
    parentId,
    width: 1,
    height: 1,
  });

  it("keeps the module as the only top-level node, with its descendants and the dependencies between them", () => {
    const graph = {
      nodes: [
        measured("m", null),
        measured("m::a", "m"),
        measured("m::n", "m"),
        measured("m::n::b", "m::n"),
        measured("x", null),
      ],
      edges: [edge("m::a", "m::n"), edge("x", "m::a"), edge("x", "m")],
    };

    expect(getSubgraph(graph, "m")).toEqual({
      nodes: [measured("m", null), measured("m::a", "m"), measured("m::n", "m"), measured("m::n::b", "m::n")],
      edges: [edge("m::a", "m::n")],
    });

    expect(getSubgraph(graph, "m::n")).toEqual({
      nodes: [measured("m::n", null), measured("m::n::b", "m::n")],
      edges: [],
    });
  });
});

describe("keepFocusedNodeInPlace", () => {
  const layout = new Map([
    ["a", { x: 0, y: 0 }],
    ["b", { x: 100, y: 0 }],
  ]);

  it("moves the whole layout so the node nearest the focus stays where it is", () => {
    const current = new Map([
      ["a", { x: 500, y: 500 }],
      ["b", { x: 900, y: 520 }],
    ]);

    expect(keepFocusedNodeInPlace(layout, current, { x: 880, y: 500 })).toEqual(
      new Map([
        ["a", { x: 800, y: 520 }],
        ["b", { x: 900, y: 520 }],
      ]),
    );
  });

  it("anchors on a node in both layouts, and keeps the layout when there is none", () => {
    const hiddenNearFocus = new Map([
      ["hidden", { x: 0, y: 0 }],
      ["a", { x: 300, y: 300 }],
    ]);

    expect(keepFocusedNodeInPlace(layout, hiddenNearFocus, { x: 0, y: 0 }).get("a")).toEqual({ x: 300, y: 300 });
    expect(keepFocusedNodeInPlace(layout, new Map(), { x: 0, y: 0 })).toEqual(layout);
  });

  it("does not anchor on a node outside the given anchors, such as one waiting at its spawn point", () => {
    const newNodeAtFocus = new Map([
      ["a", { x: 300, y: 300 }],
      ["b", { x: 0, y: 0 }],
    ]);

    expect(keepFocusedNodeInPlace(layout, newNodeAtFocus, { x: 0, y: 0 }, new Set(["a"])).get("a")).toEqual({
      x: 300,
      y: 300,
    });
  });
});
it("centers the outer frame including asymmetric padding around nested children", () => {
  const node = (id: string, parentId: string | null) => ({ id, parentId, width: 20, height: 10, data: id });
  const graph = {
    nodes: [
      { ...node("outer", null), insets: { top: 50, bottom: 40, left: 40, right: 40 } },
      node("a", "outer"),
      { ...node("inner", "outer"), insets: { top: 50, bottom: 66, left: 40, right: 40 } },
      node("b", "inner"),
    ],
    edges: [],
  };
  const positions = new Map([
    ["a", { x: 0, y: 0 }],
    ["b", { x: 100, y: 100 }],
  ]);
  const result = anchorLayout(graph, positions, { x: 0, y: 0 });
  expect(result.positions.get("a")).toEqual({ x: -70, y: -78 });
  expect(result.positions.get("b")).toEqual({ x: 30, y: 22 });
});
