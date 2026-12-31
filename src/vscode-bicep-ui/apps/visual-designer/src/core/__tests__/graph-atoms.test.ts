// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphNode } from "../api";

import { createStore } from "jotai";
import { describe, expect, it } from "vitest";
import {
  collapsedModuleIdsAtom,
  dropOriginsAtom,
  focusedNodeIdAtom,
  graphDataAtom,
  reconcileSourceGraphAtom,
  selectedNodeIdsAtom,
  selectNodeAtom,
  sourceGraphAtom,
} from "../atoms";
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
    errorCount: 0,
    warningCount: 0,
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

describe("reconcileSourceGraphAtom", () => {
  it("transfers the selected module's center and folds children restored during a rename", () => {
    const store = createStore();
    const remote = node("old", null, { kind: "module", sourceStatus: "unrestored", isRemote: true });
    store.set(sourceGraphAtom, indexGraph({ nodes: [remote], edges: [] }));
    store.set(selectNodeAtom, "old");
    const position = { x: 12, y: 34 };
    const restored = { ...remote, id: "new", symbolName: "new", hasChildren: true, sourceStatus: null };
    const next = indexGraph({ nodes: [restored, node("new::child", "new")], edges: [] });
    store.set(reconcileSourceGraphAtom, next, new Map([["old", position]]));
    expect(store.get(graphDataAtom).nodes[0]).toMatchObject({
      id: "new",
      collapsed: true,
      position,
      data: { replacesPlaceholder: false, context: { childCount: 1 } },
    });
    expect(store.get(selectedNodeIdsAtom)).toEqual(new Set(["new"]));
    expect(store.get(focusedNodeIdAtom)).toBe("new");
  });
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
    expect(graph.nodes[0]?.data.context?.childCount).toBe(1);
    store.set(collapsedModuleIdsAtom, new Set());
    expect(store.get(graphDataAtom).nodes[0]?.data.context).toBeUndefined();
  });

  it("counts only immediate children of collapsed resources and keeps their own diagnostics when opened", () => {
    const store = createStore();
    store.set(
      sourceGraphAtom,
      indexGraph({
        nodes: [
          node("parent", null, { hasChildren: true, warningCount: 2 }),
          node("child", "parent", { hasChildren: true, errorCount: 1 }),
          node("grandchild", "child"),
        ],
        edges: [],
      }),
    );
    store.set(collapsedModuleIdsAtom, new Set(["parent"]));
    const context = () => store.get(graphDataAtom).nodes[0]?.data.context;
    expect(context()).toEqual({ childCount: 1, warningCount: 2, errorCount: 0 });
    store.set(collapsedModuleIdsAtom, new Set());
    expect(context()).toEqual({ childCount: 0, warningCount: 2, errorCount: 0 });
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
