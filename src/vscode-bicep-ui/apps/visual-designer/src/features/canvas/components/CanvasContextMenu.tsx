// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { ContextMenuAnchor, MenuAction } from "@/ui";

import { Codicon } from "@vscode-bicep-ui/components";
import { useAtomValue } from "jotai";
import { canRedoAtom, canUndoAtom, redoDescriptionAtom, undoDescriptionAtom, useGraphActions } from "@/core";
import { ContextMenu, ICON_BUTTON_ICON_SIZE } from "@/ui";

export function CanvasContextMenu(anchor: ContextMenuAnchor) {
  const { undo, redo } = useGraphActions();
  const undoDescription = useAtomValue(undoDescriptionAtom);
  const redoDescription = useAtomValue(redoDescriptionAtom);
  const canUndo = useAtomValue(canUndoAtom);
  const canRedo = useAtomValue(canRedoAtom);

  const actions: MenuAction[] = [
    {
      id: "undo",
      label: undoDescription ? `Undo: ${undoDescription}` : "Undo",
      disabled: !canUndo,
      icon: <Codicon name="discard" size={ICON_BUTTON_ICON_SIZE} />,
      run: undo,
    },
    {
      id: "redo",
      label: redoDescription ? `Redo: ${redoDescription}` : "Redo",
      disabled: !canRedo,
      icon: <Codicon name="redo" size={ICON_BUTTON_ICON_SIZE} />,
      run: redo,
    },
  ];

  return <ContextMenu {...anchor} label="Canvas actions" actions={actions} />;
}
