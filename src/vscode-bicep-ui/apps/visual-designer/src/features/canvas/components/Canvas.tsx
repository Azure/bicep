// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { NodeRenderProps } from "@vscode-bicep-ui/components";
import type { BicepNodeData } from "@/core";

import { Graph } from "@vscode-bicep-ui/components";
import { useAtom, useAtomValue, useSetAtom, useStore } from "jotai";
import { useCallback, useEffect, useMemo } from "react";
import { styled, ThemeProvider, useTheme } from "styled-components";
import {
  canvasElementAtom,
  graphDataAtom,
  isGraphChangeInProgressAtom,
  selectedNodeIdsAtom,
  useGraphActions,
  useGraphApi,
  useIsMotionReduced,
} from "@/core";
import {
  effectiveExportThemeAtom,
  ExportAreaCover,
  ExportPreviewLayer,
  isExportOverlayOpenAtom,
} from "@/features/export";
import { getCursors } from "@/ui";
import { canvasMenuAtom, isHandModeAtom } from "../atoms";
import { useNavigationShortcuts } from "../hooks/use-navigation-shortcuts";
import { useIsModuleRestoring, useIsNodeFocused } from "../hooks/use-node-state";
import { useSelectionGestures } from "../hooks/use-selection-gestures";
import { CanvasContextMenu } from "./CanvasContextMenu";
import { FloatingNodeToolbar } from "./FloatingNodeToolbar";
import { NodeContextMenu } from "./NodeContextMenu";
import { ContainerNode } from "./nodes/ContainerNode";
import { ResourceNode } from "./nodes/ResourceNode";
import { PendingResourceLayer } from "./PendingResourceLayer";
import { ScopeIndicator } from "./ScopeIndicator";

const $CanvasWrapper = styled.div`
  position: absolute;
  inset: 0;

  &:focus-visible {
    outline: 2px solid ${({ theme }) => theme.focusBorder};
    outline-offset: -2px;
  }

  /* Node drags and module toggles are ignored while a source edit or Reset Layout is in flight; say so. */
  &[aria-busy="true"],
  &[aria-busy="true"] [data-node-id],
  &[aria-busy="true"] [data-node-id] button {
    cursor: progress;
  }
`;

const containerPadding = { top: 50 };

function SourceNode({ id, isContainer, data, selected }: NodeRenderProps<BicepNodeData>) {
  const focused = useIsNodeFocused(id);
  const restoring = useIsModuleRestoring(id);
  return data.nodeKind === "module" || data.canCollapse ? (
    <ContainerNode focused={focused} restoring={restoring} expanded={isContainer} data={data} selected={selected} />
  ) : (
    <ResourceNode focused={focused} data={data} selected={selected} />
  );
}

function renderNode(props: NodeRenderProps<BicepNodeData>) {
  return <SourceNode {...props} />;
}

function ActiveContextMenu() {
  const store = useStore();
  const canvas = useAtomValue(canvasElementAtom);
  const [menu, setMenu] = useAtom(canvasMenuAtom);
  const close = useCallback(() => setMenu(null), [setMenu]);

  useEffect(() => {
    if (!menu) return;
    const unsubscribe = [
      store.sub(selectedNodeIdsAtom, close),
      store.sub(isHandModeAtom, close),
      store.sub(isExportOverlayOpenAtom, close),
    ];
    return () => unsubscribe.forEach((dispose) => dispose());
  }, [menu, store, close]);

  if (!menu || !canvas) return null;
  const anchor = { container: canvas, clientPoint: menu.clientPoint, onClose: close };
  return menu.nodeId === null ? (
    <CanvasContextMenu {...anchor} />
  ) : (
    <NodeContextMenu {...anchor} nodeId={menu.nodeId} />
  );
}

/** The surface that renders the graph. */
export function Canvas() {
  const { layout, handleDraggingChange, handlePositionsChange } = useGraphActions();
  const graphData = useAtomValue(graphDataAtom);
  const selected = useAtomValue(selectedNodeIdsAtom);
  const api = useGraphApi();
  const selectionGestures = useSelectionGestures();
  const cursors = getCursors(useTheme());
  const handMode = useAtomValue(isHandModeAtom);
  useNavigationShortcuts();
  const revealNode = useCallback((nodeId: string) => api.revealNode(nodeId), [api]);
  const reduceMotion = useIsMotionReduced();
  const isGraphChangeInProgress = useAtomValue(isGraphChangeInProgressAtom);
  const exportTheme = useAtomValue(effectiveExportThemeAtom);
  const graphTheme = useMemo(() => ({ ...exportTheme, containerPadding, cursors }), [exportTheme, cursors]);
  const setCanvasElement = useSetAtom(canvasElementAtom);

  return (
    <>
      <ThemeProvider theme={exportTheme}>
        <$CanvasWrapper
          ref={setCanvasElement}
          role="region"
          aria-label="Visual designer canvas"
          aria-busy={isGraphChangeInProgress}
          tabIndex={0}
        >
          <Graph
            {...graphData}
            layout={layout}
            renderNode={renderNode}
            theme={graphTheme}
            selectedNodeIds={selected}
            reduceMotion={reduceMotion}
            draggable={!isGraphChangeInProgress}
            onDraggingChange={handleDraggingChange}
            onPositionsChange={handlePositionsChange}
            onNodeDoubleClick={revealNode}
            mode={handMode ? "hand" : "select"}
            {...selectionGestures}
          >
            <ExportAreaCover />
            <PendingResourceLayer />
          </Graph>
          <FloatingNodeToolbar />
          <ActiveContextMenu />
        </$CanvasWrapper>
      </ThemeProvider>
      <ExportPreviewLayer />
      <ScopeIndicator />
    </>
  );
}
