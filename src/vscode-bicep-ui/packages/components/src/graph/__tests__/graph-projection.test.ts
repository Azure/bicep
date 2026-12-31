// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { expect, it } from "vitest";
import { projectGraph } from "../graph-projection";

const node = (id: string, parentId?: string, collapsed = false) => ({ id, parentId, collapsed, data: id });

it("shows only distinct edges crossing the outermost collapsed container", () => {
  const projection = projectGraph({
    nodes: [
      node("outer", undefined, true),
      node("inner", "outer", true),
      node("a", "inner"),
      node("b", "inner"),
      node("c"),
    ],
    edges: [
      { id: "one", sourceId: "a", targetId: "c" },
      { id: "two", sourceId: "b", targetId: "c" },
      { id: "internal", sourceId: "a", targetId: "b" },
    ],
  });
  expect([...projection.visible.nodes.keys()]).toEqual(["outer", "c"]);
  expect([...projection.visible.edges.values()]).toEqual([{ id: "outer->c", sourceId: "outer", targetId: "c" }]);
  expect(projection.source.nodes.size).toBe(5);
});

it("applies a collapse choice when an empty container gains children", () => {
  const group = node("parent", undefined, true);
  expect(projectGraph({ nodes: [group], edges: [] }).collapsedNodeIds.size).toBe(0);
  const projection = projectGraph({ nodes: [group, node("child", "parent")], edges: [] });
  expect(projection.collapsedNodeIds.has("parent")).toBe(true);
  expect(projection.visible.nodes.has("child")).toBe(false);
});

it("rejects containment cycles, duplicate IDs and missing edge endpoints", () => {
  expect(() => projectGraph({ nodes: [node("a", "b"), node("b", "a")], edges: [] })).toThrow(/cycle/);
  expect(() => projectGraph({ nodes: [node("a"), node("a")], edges: [] })).toThrow(/unique/);
  expect(() => projectGraph({ nodes: [node("a")], edges: [{ id: "e", sourceId: "a", targetId: "b" }] })).toThrow(
    /endpoint/,
  );
});
