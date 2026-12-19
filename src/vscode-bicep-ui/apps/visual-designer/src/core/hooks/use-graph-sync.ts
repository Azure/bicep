// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GetGraphResult } from "../api";
import type { SourceGraphCoordinator } from "../source-graph-coordinator";

import { useNotification } from "@vscode-bicep-ui/messaging";
import { useStore } from "jotai";
import { useCallback, useEffect, useRef } from "react";
import { getErrorMessage } from "@/utils";
import { documentDidChange, useGraphApi } from "../api";
import {
  collapsedModuleIdsAtom,
  commitPendingResourcesAtom,
  documentErrorCountAtom,
  dropOriginsAtom,
  graphReceivedAtom,
  pendingPlacementsAtom,
  replayableSourceStepKeysAtom,
  sourceGraphAtom,
  sourceGraphRevisionAtom,
  targetScopeAtom,
  undoHistoryAtom,
} from "../atoms";
import { clientGraphsRenderEqually, getModulesWithNewChildren, indexGraph } from "../graph-model";
import { forgetRemovedNodes, getSourceStepKey, getSourceStepReferences } from "../undo-history";

const GRAPH_UPDATE_DELAY_MS = 200;

/** Reconcile declarations and document metadata after source changes. */
export function useGraphSync(coordinator: SourceGraphCoordinator<GetGraphResult>) {
  const store = useStore();
  const api = useGraphApi();
  const timer = useRef<number | undefined>(undefined);

  useEffect(() => {
    coordinator.setOperations({
      fetchUpdate: () => api.getGraph(getSourceStepReferences(store.get(undoHistoryAtom))),
      applyUpdate(response) {
        store.set(replayableSourceStepKeysAtom, new Set((response.replayableSourceSteps ?? []).map(getSourceStepKey)));
        store.set(graphReceivedAtom, true);
        if (!response.graph) return;

        store.set(targetScopeAtom, response.targetScope);
        store.set(documentErrorCountAtom, response.errorCount);
        const previous = store.get(sourceGraphAtom);
        const source = indexGraph(response.graph);
        const revision = response.revision ?? null;
        const sameRevision = revision === store.get(sourceGraphRevisionAtom);
        store.set(sourceGraphRevisionAtom, revision);
        if (sameRevision && clientGraphsRenderEqually(previous, source)) return;

        const arrived = getModulesWithNewChildren(previous, source);
        if (arrived.length) store.set(collapsedModuleIdsAtom, (ids) => new Set([...ids, ...arrived]));
        const placements = store.get(pendingPlacementsAtom);
        const origins = new Map([...placements].filter(([id]) => source.nodes.has(id) && !previous.nodes.has(id)));
        const retained = [...store.get(dropOriginsAtom)].filter(([id]) => source.nodes.has(id));
        store.set(dropOriginsAtom, new Map([...retained, ...origins]));
        if ([...previous.nodes.keys()].some((id) => !source.nodes.has(id))) {
          const live = new Set([...source.nodes.keys(), ...placements.keys()]);
          store.set(undoHistoryAtom, (history) => forgetRemovedNodes(history, live));
        }
        store.set(sourceGraphAtom, source);
        if (origins.size) store.set(commitPendingResourcesAtom, new Set(origins.keys()));
      },
    });
    return () => window.clearTimeout(timer.current);
  }, [api, coordinator, store]);

  const handleDocumentChange = useCallback(() => {
    store.set(replayableSourceStepKeysAtom, new Set<string>());
    coordinator.invalidateUpdate();
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => {
      coordinator.requestUpdate().catch((error: unknown) => {
        console.error("Visual designer graph update failed:", getErrorMessage(error, "Failed to update the graph."));
      });
    }, GRAPH_UPDATE_DELAY_MS);
  }, [coordinator, store]);

  useNotification(documentDidChange, handleDocumentChange);
}
