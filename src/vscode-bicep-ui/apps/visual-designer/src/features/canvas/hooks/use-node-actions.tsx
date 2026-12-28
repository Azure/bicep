// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { NodeAction } from "../components/NodeToolbar";

import { Codicon, useGraph } from "@vscode-bicep-ui/components";
import { useCallback } from "react";
import { useGraphApi } from "@/core";
import { ICON_BUTTON_ICON_SIZE } from "@/ui";
import { NodeToggleIcon } from "../components/nodes/NodeToggleIcon";
import { useVisibleDeclaration } from "./use-node-state";
import { useNodeToggle } from "./use-node-toggle";

export function useNodeActions(id: string) {
  const node = useVisibleDeclaration(id);
  const { revealNode } = useGraphApi();
  const { centerNode } = useGraph();
  const { toggle, isRestoring, activate } = useNodeToggle(id, node);
  const reveal = useCallback(() => revealNode(id), [revealNode, id]);
  const center = useCallback(() => centerNode(id), [centerNode, id]);

  if (!node) return null;

  const actions: NodeAction[] = [
    {
      id: "reveal",
      label: "Go to Source",
      icon: <Codicon name="go-to-file" size={ICON_BUTTON_ICON_SIZE} />,
      run: reveal,
    },
  ];
  if (toggle) {
    actions.push({
      id: "toggle",
      label: toggle.action,
      title: toggle.title,
      toolbarLabel: `${toggle.action} ${node.nodeKind === "module" ? "module" : "resource"} ${node.symbolicName}`,
      icon: <NodeToggleIcon action={toggle.action} isRestoring={isRestoring} />,
      expanded: toggle.action === "Collapse",
      error: toggle.isError,
      disabled: toggle.isDisabled,
      busy: isRestoring,
      run: activate,
    });
  }
  actions.push({
    id: "center",
    label: "Center on Node",
    icon: <Codicon name="target" size={ICON_BUTTON_ICON_SIZE} />,
    run: center,
  });
  return { name: node.symbolicName, actions };
}
