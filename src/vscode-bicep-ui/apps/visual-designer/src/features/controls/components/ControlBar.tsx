// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { Codicon, useGraph } from "@vscode-bicep-ui/components";
import { useAtomValue, useSetAtom } from "jotai";
import { styled } from "styled-components";
import { graphHasNodesAtom, isGraphChangeInProgressAtom, useGraphActions } from "@/core";
import { openExportOverlayAtom } from "@/features/export";
import { FloatingPanel, FloatingPanelDivider, ICON_BUTTON_ICON_SIZE, IconButton } from "@/ui";

const $ControlBar = styled(FloatingPanel)`
  position: absolute;
  top: 16px;
  right: 16px;
  z-index: 100;
`;

/** View controls (zoom, fit, reset layout) and export. */
export function ControlBar() {
  const { zoomIn, zoomOut, fitView } = useGraph();
  const { resetGraphLayout } = useGraphActions();
  const hasNodes = useAtomValue(graphHasNodesAtom);
  const isGraphChangeInProgress = useAtomValue(isGraphChangeInProgressAtom);
  const openExportOverlay = useSetAtom(openExportOverlayAtom);

  return (
    <$ControlBar data-testid="control-bar">
      <IconButton onClick={() => zoomIn(1.5)} title="Zoom In" aria-label="Zoom In" data-testid="control-zoom-in">
        <Codicon name="zoom-in" size={ICON_BUTTON_ICON_SIZE} />
      </IconButton>
      <IconButton onClick={() => zoomOut(1.5)} title="Zoom Out" aria-label="Zoom Out" data-testid="control-zoom-out">
        <Codicon name="zoom-out" size={ICON_BUTTON_ICON_SIZE} />
      </IconButton>
      <IconButton
        onClick={fitView}
        title="Fit View"
        aria-label="Fit View"
        disabled={!hasNodes}
        data-testid="control-fit-view"
      >
        <Codicon name="screen-full" size={ICON_BUTTON_ICON_SIZE} />
      </IconButton>
      <IconButton
        onClick={resetGraphLayout}
        title="Reset Layout"
        aria-label="Reset Layout"
        disabled={!hasNodes || isGraphChangeInProgress}
        data-testid="control-reset-layout"
      >
        <Codicon name="type-hierarchy-sub" size={ICON_BUTTON_ICON_SIZE} />
      </IconButton>
      <FloatingPanelDivider />
      <IconButton
        onClick={() => openExportOverlay()}
        title="Export Graph"
        aria-label="Export Graph"
        disabled={!hasNodes}
        data-testid="control-export"
      >
        <Codicon name="desktop-download" size={ICON_BUTTON_ICON_SIZE} />
      </IconButton>
    </$ControlBar>
  );
}
