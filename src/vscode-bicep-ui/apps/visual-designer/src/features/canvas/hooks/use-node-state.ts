// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { useIsNodeVisible } from "@vscode-bicep-ui/components";
import { atom, useAtomValue } from "jotai";
import { useMemo } from "react";
import { focusedNodeIdAtom, graphDataAtom, restoringModuleIdsAtom } from "@/core";

/** Whether a node is focused. Re-renders only when this node gains or loses focus. */
export function useIsNodeFocused(id: string): boolean {
  const isFocusedAtom = useMemo(() => atom((get) => get(focusedNodeIdAtom) === id), [id]);
  return useAtomValue(isFocusedAtom);
}

/** Re-render only when this module starts or stops restoring. */
export function useIsModuleRestoring(id: string): boolean {
  const isRestoringAtom = useMemo(() => atom((get) => get(restoringModuleIdsAtom).has(id)), [id]);
  return useAtomValue(isRestoringAtom);
}

export function useVisibleDeclaration(id: string | null) {
  const visible = useIsNodeVisible(id);
  const graphData = useAtomValue(graphDataAtom);
  return visible ? graphData.nodes.find((node) => node.id === id)?.data : undefined;
}
