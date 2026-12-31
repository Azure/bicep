// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { atom } from "jotai";

/**
 * The ID of the focused node, or null when nothing is focused. Clicking a node focuses it and
 * clicking the canvas background clears it.
 */
export const focusedNodeIdAtom = atom<string | null>(null);

/**
 * The selected nodes, in experimental editing mode. Selection is independent of focus and paint order, and is
 * not an undo step.
 */
export const selectedNodeIdsAtom = atom<ReadonlySet<string>>(new Set<string>());

/** Select only this node, which also focuses it, or clear the selection with null. */
export const selectNodeAtom = atom(null, (_get, set, nodeId: string | null) => {
  set(selectedNodeIdsAtom, new Set(nodeId === null ? [] : [nodeId]));
  set(focusedNodeIdAtom, nodeId);
});

/**
 * The modules the user collapsed: a local view choice that never edits Bicep source and is not an
 * undo step. It is kept through graph updates, even while a module is missing or empty, so a module
 * that comes back is still collapsed.
 */
export const collapsedModuleIdsAtom = atom<ReadonlySet<string>>(new Set<string>());

/** The request stays bound to its original declaration; only its expansion intent follows a rename. */
export const pendingModuleExpansionsAtom = atom<ReadonlyMap<symbol, string>>(new Map());
export const restoringModuleIdsAtom = atom((get) => new Set(get(pendingModuleExpansionsAtom).values()));

export const isDraggingNodesAtom = atom(false);
