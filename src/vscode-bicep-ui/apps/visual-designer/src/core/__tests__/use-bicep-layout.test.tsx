// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { MeasuredGraph } from "@vscode-bicep-ui/components";
import type { GetGraphResult, LayoutGraphParams, LayoutGraphResult } from "../api";
import type { BicepNodeData } from "../atoms";

import { createStore, Provider } from "jotai";
import { renderToStaticMarkup } from "react-dom/server";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { collapsedModuleIdsAtom, sourceGraphAtom, sourceGraphRevisionAtom } from "../atoms";
import { indexGraph } from "../graph-model";
import { useBicepLayout } from "../hooks/use-bicep-layout";
import { SourceGraphCoordinator } from "../source-graph-coordinator";

const layoutGraph = vi.fn<(params: LayoutGraphParams) => Promise<LayoutGraphResult>>();
vi.mock("../api", () => ({ useGraphApi: () => ({ layoutGraph }) }));

function node(id: string, nodeKind: BicepNodeData["nodeKind"], parentId: string | null = null) {
  return {
    id,
    parentId,
    width: 220,
    height: 80,
    data: {
      nodeKind,
      symbolicName: id,
      resourceType: "test",
      isCollection: false,
      context: undefined,
      isCollapsed: id === "collapsed",
      canCollapse: nodeKind === "module",
      sourceStatus: null,
      sourceError: null,
      isRemote: false,
      replacesPlaceholder: false,
    },
  };
}

const insets = { top: 50, right: 40, bottom: 66, left: 40 };
const input: MeasuredGraph<BicepNodeData> = {
  nodes: [{ ...node("module", "module"), insets }, node("child", "resource", "module"), node("collapsed", "module")],
  edges: [{ id: "link", sourceId: "child", targetId: "collapsed" }],
};
const success: LayoutGraphResult = {
  status: "ok",
  positions: [
    { nodeId: "module", x: 0, y: 0 },
    { nodeId: "child", x: 40, y: 50 },
    { nodeId: "collapsed", x: 300, y: 0 },
  ],
  bounds: { width: 520, height: 180 },
};
const stale: LayoutGraphResult = { status: "graphChanged", positions: [], bounds: null };

function sourceGraph(hiddenChild: string) {
  return indexGraph({
    nodes: [...input.nodes, node(hiddenChild, "resource", "collapsed")].map(({ id, parentId, data }) => ({
      id,
      parentId,
      kind: data.nodeKind,
      symbolName: id,
      type: data.resourceType,
      hasChildren: data.canCollapse,
      isCollection: false,
      errorCount: 0,
      warningCount: 0,
      isRemote: false,
      sourceStatus: null,
      sourceError: null,
    })),
    edges: input.edges,
  });
}

function setup() {
  const store = createStore();
  store.set(sourceGraphAtom, sourceGraph("hidden"));
  store.set(collapsedModuleIdsAtom, new Set(["collapsed"]));
  store.set(sourceGraphRevisionAtom, "original");
  const coordinator = new SourceGraphCoordinator<GetGraphResult>();
  const refresh = vi.spyOn(coordinator, "requestUpdate").mockResolvedValue(undefined);
  let layout: ReturnType<typeof useBicepLayout> | undefined;
  function Harness() {
    layout = useBicepLayout(coordinator);
    return null;
  }
  renderToStaticMarkup(
    <Provider store={store}>
      <Harness />
    </Provider>,
  );
  if (!layout) throw new Error("Layout hook did not render.");
  return { layout, store, refresh };
}

describe("useBicepLayout", () => {
  beforeEach(() => {
    layoutGraph.mockReset();
  });

  it("sends only host layout fields and converts leaf corners and bounds to graph coordinates", async () => {
    const { layout } = setup();
    layoutGraph.mockResolvedValueOnce(success);
    const result = await layout(input, new AbortController().signal);
    expect(layoutGraph).toHaveBeenCalledExactlyOnceWith({
      revision: "original",
      graph: {
        nodes: [
          { id: "module", kind: "module", parentId: null, width: 220, height: 80, insets },
          { id: "child", kind: "resource", parentId: "module", width: 220, height: 80 },
          { id: "collapsed", kind: "module", parentId: null, width: 220, height: 80 },
        ],
        edges: input.edges,
      },
    });
    expect(result).toEqual({
      positions: new Map([
        ["child", { x: 150, y: 90 }],
        ["collapsed", { x: 410, y: 40 }],
      ]),
      bounds: { min: { x: 0, y: 0 }, max: { x: 520, y: 180 } },
    });
  });

  it("withdraws stale measurements when reconciliation replaces the source graph", async () => {
    const { layout, store, refresh } = setup();
    refresh.mockImplementationOnce(async () => {
      store.set(sourceGraphAtom, { nodes: new Map(), edges: new Map() });
      store.set(sourceGraphRevisionAtom, "replacement");
    });
    layoutGraph.mockResolvedValueOnce(stale);
    expect(await layout(input, new AbortController().signal)).toBeNull();
    expect(refresh).toHaveBeenCalledOnce();
    expect(layoutGraph).toHaveBeenCalledOnce();
  });

  it("retries the same measurements at the new revision when only hidden descendants change", async () => {
    const { layout, store, refresh } = setup();
    refresh.mockImplementationOnce(async () => {
      store.set(sourceGraphAtom, sourceGraph("replacement"));
      store.set(sourceGraphRevisionAtom, "updated");
    });
    layoutGraph.mockResolvedValueOnce(stale).mockResolvedValueOnce(success);
    const result = await layout(input, new AbortController().signal);
    expect(result).not.toBeNull();
    expect(layoutGraph).toHaveBeenCalledTimes(2);
    expect(layoutGraph).toHaveBeenLastCalledWith({ graph: layoutGraph.mock.calls[0]?.[0].graph, revision: "updated" });
  });

  it("retries once when the original graph is still current and accepts a result without bounds", async () => {
    const { layout, refresh } = setup();
    layoutGraph.mockResolvedValueOnce(stale).mockResolvedValueOnce({ ...success, bounds: null });
    expect(await layout(input, new AbortController().signal)).toEqual(
      new Map([
        ["child", { x: 150, y: 90 }],
        ["collapsed", { x: 410, y: 40 }],
      ]),
    );
    expect(refresh).toHaveBeenCalledOnce();
    expect(layoutGraph).toHaveBeenCalledTimes(2);
  });

  it("does not reconcile or retry an aborted layout", async () => {
    const { layout, refresh } = setup();
    const controller = new AbortController();
    layoutGraph.mockResolvedValueOnce(stale);
    const pending = layout(input, controller.signal);
    controller.abort();
    await expect(pending).rejects.toMatchObject({ name: "AbortError" });
    expect(refresh).not.toHaveBeenCalled();
    expect(layoutGraph).toHaveBeenCalledOnce();
  });
});
