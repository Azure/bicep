// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { GraphNodeOverlay, useIsGraphInteracting, useIsNodeVisible } from "@vscode-bicep-ui/components";
import { useAtomValue } from "jotai";
import { canvasElementAtom, selectedNodeIdsAtom, useIsMotionReduced } from "@/core";
import { isExportOverlayOpenAtom } from "@/features/export";
import { canvasMenuAtom, isHandModeAtom } from "../atoms";
import { useHoveredNodeId } from "../hooks/use-hovered-node-id";
import { useNodeActions } from "../hooks/use-node-actions";
import { HEADER_HEIGHT } from "./nodes/ContainerNode";
import { NodeToolbar } from "./NodeToolbar";

/** Align with the frame drawn inside the node's margin. */
const FRAME_INSET = 4;

type ToolbarOverlayProps = {
  nodeId: string;
  canvas: HTMLElement;
  isTransient: boolean;
};

function ToolbarOverlay({ nodeId, canvas, isTransient }: ToolbarOverlayProps) {
  const node = useNodeActions(nodeId);
  const reduceMotion = useIsMotionReduced();
  if (!node) return null;

  return (
    <GraphNodeOverlay nodeId={nodeId} inset={FRAME_INSET} headerHeight={HEADER_HEIGHT}>
      <NodeToolbar {...node} canvas={canvas} isTransient={isTransient} reduceMotion={reduceMotion} />
    </GraphNodeOverlay>
  );
}

export function FloatingNodeToolbar() {
  const canvas = useAtomValue(canvasElementAtom);
  const selected = useAtomValue(selectedNodeIdsAtom);
  const isHandMode = useAtomValue(isHandModeAtom);
  const menu = useAtomValue(canvasMenuAtom);
  const isExportOpen = useAtomValue(isExportOverlayOpenAtom);
  const isGesturing = useIsGraphInteracting();
  const hovered = useHoveredNodeId(canvas);
  const isHoveredVisible = useIsNodeVisible(hovered);

  if (!canvas || isHandMode || menu || isExportOpen || isGesturing) return null;

  const [firstSelected] = selected;
  const selection = selected.size === 1 ? firstSelected : null;
  const nodeId = isHoveredVisible ? hovered : selection;
  if (!nodeId) return null;

  return <ToolbarOverlay key={nodeId} nodeId={nodeId} canvas={canvas} isTransient={!selected.has(nodeId)} />;
}
