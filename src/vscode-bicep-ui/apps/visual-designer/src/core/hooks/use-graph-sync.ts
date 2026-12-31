// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GetGraphResult } from "../api";
import type { SourceGraphCoordinator } from "../source-graph-coordinator";

import { useGraph } from "@vscode-bicep-ui/components";
import { useNotification } from "@vscode-bicep-ui/messaging";
import { useStore } from "jotai";
import { useCallback, useEffect, useRef } from "react";
import { getErrorMessage } from "@/utils";
import { documentDidChange, useGraphApi } from "../api";
import {
  documentErrorCountAtom,
  graphReceivedAtom,
  reconcileSourceGraphAtom,
  replayableSourceStepKeysAtom,
  sourceGraphAtom,
  sourceGraphRevisionAtom,
  targetScopeAtom,
  undoHistoryAtom,
} from "../atoms";
import { clientGraphsRenderEqually, indexGraph } from "../graph-model";
import { getSourceStepKey, getSourceStepReferences } from "../undo-history";

const GRAPH_UPDATE_DELAY_MS = 200;

/** Reconcile declarations and document metadata after source changes. */
export function useGraphSync(coordinator: SourceGraphCoordinator<GetGraphResult>) {
  const store = useStore();
  const graph = useGraph();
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

        store.set(reconcileSourceGraphAtom, source, graph.getPositions());
      },
    });
    return () => window.clearTimeout(timer.current);
  }, [api, coordinator, graph, store]);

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
