// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { NodeClickModifiers } from "@vscode-bicep-ui/components";
import type { Point } from "@vscode-bicep-ui/math";

import { useAtomValue, useSetAtom, useStore } from "jotai";
import { useCallback, useEffect, useMemo } from "react";
import { canvasElementAtom, focusedNodeIdAtom, selectedNodeIdsAtom, selectNodeAtom } from "@/core";
import { isExportOverlayOpenAtom } from "@/features/export";
import { isInTextInput } from "@/utils";
import { canvasMenuAtom, isHandModeAtom } from "../atoms";
import { NODE_TOOLBAR_SELECTOR } from "../components/NodeToolbar";

export interface SelectionGestures {
  onNodeClick: (nodeId: string | null, modifiers: NodeClickModifiers) => void;
  onNodeContextMenu: (nodeId: string | null, clientPoint: Point) => void;
  onSelectionChange: (nodeIds: ReadonlySet<string>) => void;
}

/**
 * What clicks, marquees, and context-menu requests on the canvas do.
 *
 * A click selects one node, Shift/Ctrl/Cmd+click adds or removes one, and a marquee selects what it covers, added to the
 * selection when started with a modifier. A single target gets node actions; otherwise show the canvas menu.
 */
export function useSelectionGestures(): SelectionGestures {
  const store = useStore();
  const canvas = useAtomValue(canvasElementAtom);
  const onSelectionChange = useSetAtom(selectedNodeIdsAtom);

  const onNodeClick = useCallback(
    (nodeId: string | null, { additive }: NodeClickModifiers) => {
      if (!additive || (nodeId !== null && store.get(selectedNodeIdsAtom).has(nodeId)))
        store.set(focusedNodeIdAtom, nodeId);
    },
    [store],
  );

  const onNodeContextMenu = useCallback(
    (nodeId: string | null, clientPoint: Point) => {
      if (store.get(isExportOverlayOpenAtom)) return;

      if (nodeId === null || store.get(isHandModeAtom)) {
        store.set(canvasMenuAtom, { nodeId: null, clientPoint });
        return;
      }

      // Right-clicking a node outside the selection selects it, as a click would; within a multiple selection it
      // keeps the selection, and offers no single-node actions.
      const selected = store.get(selectedNodeIdsAtom);
      if (!selected.has(nodeId)) {
        store.set(selectNodeAtom, nodeId);
      }

      store.set(canvasMenuAtom, { nodeId: store.get(selectedNodeIdsAtom).size === 1 ? nodeId : null, clientPoint });
    },
    [store],
  );

  useEffect(() => {
    if (!canvas) return;

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.defaultPrevented || isInTextInput(event.target) || store.get(isExportOverlayOpenAtom)) return;
      // The context menu and the node toolbar handle their own keys, such as Escape, which must not clear the selection.
      if (event.target instanceof Element && event.target.closest(`[role="menu"], ${NODE_TOOLBAR_SELECTOR}`)) return;

      const selected = store.get(selectedNodeIdsAtom);
      if (event.key === "ContextMenu" || (event.shiftKey && event.key === "F10")) {
        event.preventDefault();
        event.stopPropagation();
        const [nodeId = null] = selected;
        const element =
          selected.size === 1 && nodeId && !store.get(isHandModeAtom)
            ? canvas.querySelector<HTMLElement>(`[data-node-id="${CSS.escape(nodeId)}"]`)
            : null;
        const rect = (element ?? canvas).getBoundingClientRect();
        store.set(canvasMenuAtom, {
          nodeId: element ? nodeId : null,
          clientPoint: { x: rect.left + rect.width / 2, y: element ? rect.top : rect.top + rect.height / 2 },
        });
      } else if (event.key === "Escape" && selected.size > 0 && !store.get(isHandModeAtom)) {
        event.preventDefault();
        event.stopPropagation();
        store.set(canvasMenuAtom, null);
        store.set(selectNodeAtom, null);
      }
    };

    canvas.addEventListener("keydown", handleKeyDown);
    return () => canvas.removeEventListener("keydown", handleKeyDown);
  }, [canvas, store]);

  return useMemo(
    () => ({ onNodeClick, onNodeContextMenu, onSelectionChange }),
    [onSelectionChange, onNodeClick, onNodeContextMenu],
  );
}
