// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphNode } from "../api";

import { createStore } from "jotai";
import { describe, expect, it } from "vitest";
import { collapsedModuleIdsAtom, dropOriginsAtom, graphDataAtom, sourceGraphAtom } from "../atoms";
import { indexGraph } from "../graph-model";

function node(id: string, parentId: string | null, overrides: Partial<GraphNode> = {}): GraphNode {
  return {
    id,
    parentId,
    kind: "resource",
    type: "Test.Rp/tests",
    symbolName: id,
    isCollection: false,
    hasChildren: false,
    hasError: false,
    sourceStatus: null,
    sourceError: null,
    isRemote: false,
    ...overrides,
  };
}

const source = indexGraph({
  nodes: [node("module", null, { kind: "module", hasChildren: true }), node("child", "module"), node("other", null)],
  edges: [{ id: "depends", sourceId: "child", targetId: "other" }],
});

describe("graphDataAtom", () => {
  it("keeps a collapsed module's children and dependencies in the graph", () => {
    const store = createStore();
    store.set(sourceGraphAtom, source);
    store.set(collapsedModuleIdsAtom, new Set(["module"]));
    const graph = store.get(graphDataAtom);
    expect(graph.nodes.map((n) => n.id)).toEqual(["module", "child", "other"]);
    expect(graph.nodes[0]).toMatchObject({ collapsed: true, data: { isCollapsed: true, canCollapse: true } });
    expect(graph.edges).toEqual([...source.edges.values()]);
  });

  it("places a dropped resource where it replaces its placeholder", () => {
    const store = createStore();
    const origin = { x: 45, y: 20 };
    store.set(dropOriginsAtom, new Map([["other", origin]]));
    store.set(sourceGraphAtom, source);
    expect(store.get(graphDataAtom).nodes.find((n) => n.id === "other")).toMatchObject({
      position: origin,
      data: { replacesPlaceholder: true },
    });
  });

  it("preserves the reason a remote module cannot expand", () => {
    const store = createStore();
    store.set(
      sourceGraphAtom,
      indexGraph({
        nodes: [node("remote", null, { kind: "module", sourceStatus: "error", sourceError: "Failed." })],
        edges: [],
      }),
    );
    expect(store.get(graphDataAtom).nodes[0]?.data).toMatchObject({
      isCollapsed: false,
      canCollapse: false,
      sourceStatus: "error",
      sourceError: "Failed.",
    });
  });
});
