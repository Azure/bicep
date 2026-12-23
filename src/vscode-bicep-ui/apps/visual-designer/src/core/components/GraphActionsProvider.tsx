// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { PositionChange } from "@vscode-bicep-ui/components";
import type { ReactNode } from "react";
import type { GetGraphResult } from "../api";
import type { GraphActions } from "../context/GraphActionsContext";

import { useGraph } from "@vscode-bicep-ui/components";
import { useStore } from "jotai";
import { useCallback, useMemo, useState } from "react";
import { isDraggingNodesAtom, undoHistoryAtom } from "../atoms";
import { GraphActionsContext } from "../context/GraphActionsContext";
import { useBicepLayout } from "../hooks/use-bicep-layout";
import { useGraphSync } from "../hooks/use-graph-sync";
import { useModuleCollapse } from "../hooks/use-module-collapse";
import { useResourceCreation } from "../hooks/use-resource-creation";
import { useTrackGraphChange } from "../hooks/use-track-graph-change";
import { useUndoRedo } from "../hooks/use-undo-redo";
import { useUndoRedoShortcuts } from "../hooks/use-undo-redo-shortcuts";
import { SourceGraphCoordinator } from "../source-graph-coordinator";
import { recordLayoutChange } from "../undo-history";

/**
 * Starts keeping the graph in step with the Bicep file and gives features the actions that change
 * it. Mounted once, by the app, inside `GraphProvider`.
 *
 * The hooks share state only through atoms, and order their host requests through one
 * `SourceGraphCoordinator`.
 */
export function GraphActionsProvider({ children }: { children: ReactNode }) {
  const store = useStore();
  const [coordinator] = useState(() => new SourceGraphCoordinator<GetGraphResult>());

  useGraphSync(coordinator);
  const layout = useBicepLayout(coordinator);
  const graph = useGraph();
  const trackGraphChange = useTrackGraphChange();
  const resetGraphLayout = useCallback(
    () =>
      trackGraphChange(async () => {
        await coordinator.whenIdle();
        await graph.resetLayout();
      }),
    [coordinator, graph, trackGraphChange],
  );
  const createResourceAt = useResourceCreation(coordinator);
  const { toggleModuleCollapsed, setModuleCollapsed, restoreModule } = useModuleCollapse(coordinator);
  const handleDraggingChange = useCallback(
    (dragging: boolean) => {
      store.set(isDraggingNodesAtom, dragging);
    },
    [store],
  );
  const handlePositionsChange = useCallback(
    ({ before, after }: PositionChange) => {
      store.set(undoHistoryAtom, (history) => recordLayoutChange(history, before, after));
    },
    [store],
  );
  const { undo, redo } = useUndoRedo(coordinator, setModuleCollapsed);

  useUndoRedoShortcuts(undo, redo);

  const actions = useMemo<GraphActions>(
    () => ({
      resetGraphLayout,
      createResourceAt,
      toggleModuleCollapsed,
      restoreModule,
      handleDraggingChange,
      layout,
      handlePositionsChange,
      undo,
      redo,
    }),
    [
      createResourceAt,
      layout,
      handlePositionsChange,
      handleDraggingChange,
      redo,
      resetGraphLayout,
      restoreModule,
      toggleModuleCollapsed,
      undo,
    ],
  );

  return <GraphActionsContext.Provider value={actions}>{children}</GraphActionsContext.Provider>;
}
