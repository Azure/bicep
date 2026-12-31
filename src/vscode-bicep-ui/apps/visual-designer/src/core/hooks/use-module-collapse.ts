// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GetGraphResult } from "../api";
import type { SourceGraphCoordinator } from "../source-graph-coordinator";

import { useStore } from "jotai";
import { useCallback } from "react";
import { getErrorMessage } from "@/utils";
import { useGraphApi } from "../api";
import {
  collapsedModuleIdsAtom,
  focusedNodeIdAtom,
  isGraphChangeInProgressAtom,
  pendingModuleExpansionsAtom,
  restoringModuleIdsAtom,
  selectedNodeIdsAtom,
  sourceGraphAtom,
  undoHistoryAtom,
} from "../atoms";
import { isCollapsible, isDescendant, isRestorable } from "../graph-model";
import { recordStep } from "../undo-history";

export interface ModuleCollapse {
  /** Collapse or expand a shown module for the user, as one undo step. */
  toggleModuleCollapsed: (moduleId: string) => void;
  /** Collapse or expand a module without recording it, for undo and redo. */
  setModuleCollapsed: (moduleId: string, collapsed: boolean) => void;
  /**
   * Expand a registry module that is not restored yet, or whose restore failed: restore it, then open it once its
   * children arrive and are laid out. The module is in `restoringModuleIdsAtom` meanwhile. Settles when that is
   * done, or when the module has nothing to show. Never throws.
   */
  restoreModule: (moduleId: string) => Promise<void>;
}

/**
 * Collapses a module, or expands it again. It changes only what the canvas shows: no Bicep source and no
 * camera.
 *
 * A collapsing module is centered where its frame was, and its descendants keep their positions while hidden.
 * An expanding module comes to the front, and shows its descendants where they were, moved with the module if it
 * was moved. Descendants
 * that were never shown, because they were added while the module was collapsed or the module was just
 * restored, are laid out as a subgraph around the module, leaving the other nodes where they are. They stay hidden
 * until then, so the module opens around them in one morph, as it does when they were laid out before.
 */
export function useModuleCollapse(coordinator: SourceGraphCoordinator<GetGraphResult>): ModuleCollapse {
  const store = useStore();
  const api = useGraphApi();

  const setModuleCollapsed = useCallback(
    (moduleId: string, collapsed: boolean): boolean => {
      const collapsedModuleIds = new Set(store.get(collapsedModuleIdsAtom));
      if (collapsedModuleIds.has(moduleId) === collapsed) {
        return false;
      }

      const source = store.get(sourceGraphAtom);

      if (collapsed) {
        collapsedModuleIds.add(moduleId);

        const focusedNodeId = store.get(focusedNodeIdAtom);
        if (focusedNodeId !== null && isDescendant(source, focusedNodeId, moduleId)) {
          store.set(focusedNodeIdAtom, moduleId);
        }
        const selected = store.get(selectedNodeIdsAtom);
        if ([...selected].some((id) => isDescendant(source, id, moduleId))) {
          store.set(
            selectedNodeIdsAtom,
            new Set([...selected].filter((id) => !isDescendant(source, id, moduleId)).concat(moduleId)),
          );
        }
      } else {
        collapsedModuleIds.delete(moduleId);
      }

      store.set(collapsedModuleIdsAtom, collapsedModuleIds);

      return true;
    },
    [store],
  );

  const toggleModuleCollapsed = useCallback(
    (moduleId: string) => {
      // The toggle records an undo step, so like a drag it is ignored while a source edit or Reset Layout is
      // in flight: a step recorded meanwhile could land above one still being replayed.
      if (store.get(isGraphChangeInProgressAtom) || !isCollapsible(store.get(sourceGraphAtom).nodes.get(moduleId))) {
        return;
      }

      const collapsed = !store.get(collapsedModuleIdsAtom).has(moduleId);
      if (setModuleCollapsed(moduleId, collapsed)) {
        store.set(undoHistoryAtom, (history) => recordStep(history, { kind: "moduleCollapse", moduleId, collapsed }));
      }
    },
    [setModuleCollapsed, store],
  );

  const restoreModule = useCallback(
    async (moduleId: string) => {
      if (
        store.get(restoringModuleIdsAtom).has(moduleId) ||
        !isRestorable(store.get(sourceGraphAtom).nodes.get(moduleId))
      ) {
        return;
      }

      const request = Symbol(moduleId);
      store.set(pendingModuleExpansionsAtom, (pending) => new Map(pending).set(request, moduleId));

      try {
        await api.restoreModule(moduleId);
      } catch (error) {
        console.error(
          "Visual designer module restore failed:",
          getErrorMessage(error, "Failed to restore the module."),
        );
      }

      try {
        // The next graph shows what the restore supplied. Arriving children start collapsed, so the module opens as
        // the user asked, once they are laid out; when there are none, the module says why.
        await coordinator.requestUpdate();

        const currentId = store.get(pendingModuleExpansionsAtom).get(request);
        if (currentId && store.get(collapsedModuleIdsAtom).has(currentId)) {
          toggleModuleCollapsed(currentId);
        }
      } catch (error) {
        console.error("Visual designer graph update failed:", getErrorMessage(error, "Failed to update the graph."));
      } finally {
        store.set(pendingModuleExpansionsAtom, (pending) => {
          const next = new Map(pending);
          next.delete(request);
          return next;
        });
      }
    },
    [api, coordinator, store, toggleModuleCollapsed],
  );

  return { toggleModuleCollapsed, setModuleCollapsed, restoreModule };
}
