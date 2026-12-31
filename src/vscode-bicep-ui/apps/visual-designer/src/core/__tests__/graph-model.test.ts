// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphEdge, GraphNode } from "../api";
import type { ClientGraph } from "../graph-model";

import { describe, expect, it } from "vitest";
import { clientGraphsRenderEqually, EMPTY_CLIENT_GRAPH, getModulesWithNewChildren, indexGraph } from "../graph-model";

function node(overrides: Partial<GraphNode> = {}): GraphNode {
  return {
    id: "n",
    kind: "resource",
    parentId: null,
    type: "Microsoft.Storage/storageAccounts",
    symbolName: "n",
    isCollection: false,
    hasChildren: false,
    hasError: false,
    sourceStatus: null,
    sourceError: null,
    isRemote: false,
    ...overrides,
  };
}

describe("indexGraph", () => {
  it("indexes nodes and edges by id", () => {
    const graph = indexGraph({
      nodes: [node({ id: "a" }), node({ id: "b" })],
      edges: [{ id: "a->b", sourceId: "a", targetId: "b" }],
    });

    expect([...graph.nodes.keys()]).toEqual(["a", "b"]);
    expect(graph.edges.get("a->b")).toEqual({ id: "a->b", sourceId: "a", targetId: "b" });
  });
});

describe("getModulesWithNewChildren", () => {
  const remote = node({ id: "remote", kind: "module", type: "<module>", sourceStatus: "unrestored" });
  const explained = node({
    id: "explained",
    kind: "module",
    type: "<module>",
    sourceStatus: "error",
    sourceError: "Failed.",
  });
  const local = node({ id: "local", kind: "module", type: "<module>" });
  const withChildren = (module: GraphNode) => [
    { ...module, sourceStatus: null, sourceError: null, hasChildren: true },
    node({ id: `${module.id}::a`, parentId: module.id }),
  ];

  it("reports remote modules that showed no children and now have some", () => {
    const previous = indexGraph({ nodes: [remote, explained, local], edges: [] });
    const next = indexGraph({
      nodes: [...withChildren(remote), ...withChildren(explained), ...withChildren(local)],
      edges: [],
    });

    expect(getModulesWithNewChildren(previous, next)).toEqual(["remote", "explained"]);
  });

  it("ignores modules that are new, or still have nothing to show", () => {
    const next = indexGraph({ nodes: withChildren(remote), edges: [] });

    expect(getModulesWithNewChildren(EMPTY_CLIENT_GRAPH, next)).toEqual([]);
    expect(
      getModulesWithNewChildren(
        indexGraph({ nodes: [remote], edges: [] }),
        indexGraph({ nodes: [explained], edges: [] }),
      ),
    ).toEqual([]);
  });
});

function makeClientGraph(nodes: GraphNode[], edges: GraphEdge[] = []): ClientGraph {
  return indexGraph({ nodes, edges });
}

describe("clientGraphsRenderEqually", () => {
  it("reports equal for a graph rebuilt from identical parts", () => {
    expect(clientGraphsRenderEqually(makeClientGraph([node()]), makeClientGraph([node()]))).toBe(true);
  });

  it("ignores node and edge ordering", () => {
    const a = node({ id: "a" });
    const b = node({ id: "b" });

    expect(clientGraphsRenderEqually(makeClientGraph([a, b]), makeClientGraph([b, a]))).toBe(true);
  });

  it("reports a change from or to an empty graph", () => {
    expect(clientGraphsRenderEqually(EMPTY_CLIENT_GRAPH, EMPTY_CLIENT_GRAPH)).toBe(true);
    expect(clientGraphsRenderEqually(EMPTY_CLIENT_GRAPH, makeClientGraph([node()]))).toBe(false);
    expect(clientGraphsRenderEqually(makeClientGraph([node()]), EMPTY_CLIENT_GRAPH)).toBe(false);
  });

  it.each([
    ["id", { id: "other" }],
    ["type", { type: "Microsoft.Web/sites" }],
    ["symbolName", { symbolName: "other" }],
    ["isCollection", { isCollection: true }],
    ["hasChildren", { hasChildren: true }],
    ["hasError", { hasError: true }],
    ["sourceStatus", { sourceStatus: "unrestored" }],
    ["sourceError", { sourceError: "Failed." }],
  ])("reports a change when %s differs", (_field, overrides) => {
    const before = makeClientGraph([node()]);
    const after = makeClientGraph([node(overrides as Partial<GraphNode>)]);

    expect(clientGraphsRenderEqually(before, after)).toBe(false);
  });

  it("reports a change when an edge is added or retargeted", () => {
    const nodes = [node({ id: "a" }), node({ id: "b" })];
    const none = makeClientGraph(nodes);
    const one = makeClientGraph(nodes, [{ id: "e", sourceId: "a", targetId: "b" }]);
    const other = makeClientGraph(nodes, [{ id: "e", sourceId: "b", targetId: "a" }]);

    expect(clientGraphsRenderEqually(none, one)).toBe(false);
    expect(clientGraphsRenderEqually(one, other)).toBe(false);
  });
});
