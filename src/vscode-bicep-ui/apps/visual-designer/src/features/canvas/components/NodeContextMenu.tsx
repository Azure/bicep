// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { ContextMenuAnchor } from "@/ui";

import { useLayoutEffect } from "react";
import { ContextMenu } from "@/ui";
import { useNodeActions } from "../hooks/use-node-actions";

type NodeContextMenuProps = ContextMenuAnchor & { nodeId: string };

export function NodeContextMenu({ nodeId, ...anchor }: NodeContextMenuProps) {
  const node = useNodeActions(nodeId);
  const { container, onClose } = anchor;

  // A document refresh can remove the target while the menu is open.
  useLayoutEffect(() => {
    if (!node) {
      onClose();
      container.focus({ preventScroll: true });
    }
  }, [node, container, onClose]);

  if (!node) return null;
  return <ContextMenu {...anchor} label={`Actions for ${node.name}`} actions={node.actions} />;
}
