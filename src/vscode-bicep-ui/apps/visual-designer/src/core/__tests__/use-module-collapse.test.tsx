// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GetGraphResult, GraphNode } from "../api";
import type { ModuleCollapse } from "../hooks/use-module-collapse";

import { createStore, Provider } from "jotai";
import { renderToStaticMarkup } from "react-dom/server";
import { expect, it, vi } from "vitest";
import {
  collapsedModuleIdsAtom,
  reconcileSourceGraphAtom,
  restoringModuleIdsAtom,
  sourceGraphAtom,
  undoHistoryAtom,
} from "../atoms";
import { indexGraph } from "../graph-model";
import { useModuleCollapse } from "../hooks/use-module-collapse";
import { SourceGraphCoordinator } from "../source-graph-coordinator";

const restore = vi.fn();
vi.mock("../api", () => ({ useGraphApi: () => ({ restoreModule: restore }) }));

it("opens the renamed module when an explicit restore completes without issuing a second request", async () => {
  const store = createStore();
  const module: GraphNode = {
    id: "old",
    symbolName: "old",
    kind: "module",
    type: "<module>",
    parentId: null,
    isRemote: true,
    sourceStatus: "unrestored",
    sourceError: null,
    hasChildren: false,
    isCollection: false,
    errorCount: 0,
    warningCount: 0,
  };
  const renamed = { ...module, id: "new", symbolName: "new" };
  const restored = { ...renamed, sourceStatus: null, hasChildren: true };
  const child = { ...renamed, sourceStatus: null, id: "new::child", symbolName: "child", parentId: "new" };
  store.set(sourceGraphAtom, indexGraph({ nodes: [module], edges: [] }));
  const coordinator = new SourceGraphCoordinator<GetGraphResult>({
    fetchUpdate: async () => ({
      graph: { nodes: [restored, child], edges: [] },
      errorCount: 0,
      targetScope: null,
      replayableSourceSteps: [],
    }),
    applyUpdate: ({ graph }) => {
      if (graph) store.set(reconcileSourceGraphAtom, indexGraph(graph), new Map());
    },
  });
  let actions: ModuleCollapse | undefined;
  function Harness() {
    actions = useModuleCollapse(coordinator);
    return null;
  }
  renderToStaticMarkup(
    <Provider store={store}>
      <Harness />
    </Provider>,
  );
  if (!actions) throw new Error("Module actions did not render.");
  const pending = Promise.withResolvers<{ restored: boolean }>();
  restore.mockReturnValueOnce(pending.promise);
  const done = actions.restoreModule("old");
  store.set(reconcileSourceGraphAtom, indexGraph({ nodes: [renamed], edges: [] }), new Map());
  expect(store.get(restoringModuleIdsAtom)).toEqual(new Set(["new"]));
  pending.resolve({ restored: true });
  await done;
  expect(restore).toHaveBeenCalledExactlyOnceWith("old");
  expect(store.get(restoringModuleIdsAtom).size).toBe(0);
  expect(store.get(collapsedModuleIdsAtom).has("new")).toBe(false);
  expect(store.get(undoHistoryAtom).undoStack).toEqual([{ kind: "moduleCollapse", moduleId: "new", collapsed: false }]);
});
