// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { KeyboardEvent as ReactKeyboardEvent } from "react";

import { Codicon } from "@vscode-bicep-ui/components";
import { useAtomValue } from "jotai";
import { useCallback, useEffect, useState } from "react";
import { css, keyframes, styled } from "styled-components";
import { canvasElementAtom, selectedNodeIdsAtom, useGraphApi, useIsMotionReduced } from "@/core";
import { isExportOverlayOpenAtom } from "@/features/export";
import { GraphNodeOverlay, useIsGraphInteracting, useIsNodeVisible } from "@/lib/graph";
import { ARROW_CURSOR, FloatingPanel, ICON_BUTTON_ICON_SIZE, IconButton } from "@/ui";
import { isHandModeAtom, nodeMenuAtom } from "../atoms";
import { useVisibleDeclaration } from "../hooks/use-node-state";
import { useNodeToggle } from "../hooks/use-node-toggle";
import { HEADER_HEIGHT } from "./nodes/ContainerNode";
import { NodeToggleIcon } from "./nodes/NodeToggleIcon";

/** Selects the toolbar, so canvas gestures and shortcuts leave presses and keys inside it alone. */
export const NODE_TOOLBAR_SELECTOR = "[data-node-toolbar]";

/** How long the pointer rests on a node before its bar shows, or on another node before the bar moves there. */
const SHOW_DELAY = 150;
/** How long a bar outlasts the pointer leaving its node, so the pointer can cross the gap into it. */
const HIDE_DELAY = 300;
/** Graph units between a node's box and the frame drawn inside it: the content's margin. */
const FRAME_INSET = 4;

const fadeIn = keyframes`
  from {
    opacity: 0;
  }
`;

/** Fades in whenever it shows or moves to another node, unless motion is reduced. */
const $Toolbar = styled(FloatingPanel)<{ $animate: boolean }>`
  flex-direction: row;
  animation: ${({ $animate }) =>
    $animate
      ? css`
          ${fadeIn} 120ms ease-out
        `
      : "none"};
`;

/** Disabled with `aria-disabled` rather than `disabled`, so its tooltip still says why. */
const $ToggleButton = styled(IconButton)<{ $isError: boolean }>`
  color: ${({ $isError, theme }) => ($isError ? theme.error : theme.iconButton.color)};

  &[aria-disabled="true"] {
    cursor: ${ARROW_CURSOR};
    background-color: transparent;
    transform: none;
  }

  &[aria-busy="true"] {
    cursor: progress;
  }

  &[aria-disabled="true"]:not([aria-busy="true"]) > * {
    opacity: 0.45;
  }
`;

function isInToolbar(target: EventTarget | null) {
  return target instanceof Element && target.closest(NODE_TOOLBAR_SELECTOR) !== null;
}

type NodeToolbarContentProps = {
  nodeId: string;
  canvas: HTMLElement;
  /** Shown because the pointer rests on the node rather than because it is selected. */
  isTransient: boolean;
};

function NodeToolbarContent({ nodeId, canvas, isTransient }: NodeToolbarContentProps) {
  const api = useGraphApi();
  const data = useVisibleDeclaration(nodeId);
  const { toggle, isRestoring, activate } = useNodeToggle(nodeId, data);
  const reduceMotion = useIsMotionReduced();

  const goToSource = useCallback(() => api.revealNode(nodeId), [api, nodeId]);

  const handleKeyDown = useCallback(
    (event: ReactKeyboardEvent<HTMLDivElement>) => {
      const buttons = [...event.currentTarget.querySelectorAll<HTMLButtonElement>("button")];
      const index = buttons.findIndex((button) => button === document.activeElement);
      const focusAt = (next: number) => buttons[(next + buttons.length) % buttons.length]?.focus();

      switch (event.key) {
        case "ArrowRight":
          focusAt(index + 1);
          break;
        case "ArrowLeft":
          focusAt(index - 1);
          break;
        case "Home":
          focusAt(0);
          break;
        case "End":
          focusAt(buttons.length - 1);
          break;
        case "Escape":
          canvas.focus({ preventScroll: true });
          break;
        default:
          return;
      }

      event.preventDefault();
      event.stopPropagation();
    },
    [canvas],
  );

  if (!data) return null;

  return (
    <GraphNodeOverlay nodeId={nodeId} inset={FRAME_INSET} headerHeight={HEADER_HEIGHT}>
      <$Toolbar
        role="toolbar"
        aria-label={`Actions for ${data.symbolicName}`}
        aria-orientation="horizontal"
        data-export-exclude=""
        data-node-toolbar=""
        data-transient={isTransient}
        $animate={!reduceMotion}
        onKeyDown={handleKeyDown}
      >
        <IconButton type="button" title="Go to Source" aria-label="Go to Source" onClick={goToSource}>
          <Codicon name="go-to-file" size={ICON_BUTTON_ICON_SIZE} />
        </IconButton>
        {toggle && (
          <$ToggleButton
            type="button"
            title={toggle.title}
            aria-label={`${toggle.action} ${data.nodeKind === "module" ? "module" : "resource"} ${data.symbolicName}`}
            aria-expanded={toggle.action === "Collapse"}
            aria-busy={isRestoring}
            aria-disabled={toggle.isDisabled === true}
            data-source-status={data.canCollapse || isRestoring ? undefined : (data.sourceStatus ?? undefined)}
            $isError={toggle.isError === true}
            onClick={activate}
          >
            <NodeToggleIcon toggle={toggle} isRestoring={isRestoring} progressTestId="module-restore-progress" />
          </$ToggleButton>
        )}
      </$Toolbar>
    </GraphNodeOverlay>
  );
}

/**
 * The node the pointer rests on, or null. It changes only after the pointer settles, so sweeping across a dense graph
 * does not flash a bar over every node, and it outlasts a short trip across the gap into the toolbar, which keeps the
 * node it shows for. Touch has no hover.
 */
function useHoveredNodeId(canvas: HTMLElement | null) {
  const [hoveredNodeId, setHoveredNodeId] = useState<string | null>(null);

  useEffect(() => {
    if (!canvas) return;

    let current: string | null = null;
    let pending: string | null = null;
    let timer: ReturnType<typeof setTimeout> | undefined;

    const settle = (nodeId: string | null) => {
      if (nodeId === pending) return;

      pending = nodeId;
      clearTimeout(timer);
      if (nodeId === current) return;

      timer = setTimeout(
        () => {
          current = nodeId;
          setHoveredNodeId(nodeId);
        },
        nodeId === null ? HIDE_DELAY : SHOW_DELAY,
      );
    };

    const onPointerMove = (event: PointerEvent) => {
      if (event.pointerType === "touch") return;
      if (isInToolbar(event.target)) {
        settle(current);
        return;
      }

      const element = event.target instanceof Element ? event.target.closest<HTMLElement>("[data-node-id]") : null;
      settle(element?.dataset.nodeId ?? null);
    };
    const onPointerLeave = () => settle(null);

    canvas.addEventListener("pointermove", onPointerMove);
    canvas.addEventListener("pointerleave", onPointerLeave);
    return () => {
      clearTimeout(timer);
      canvas.removeEventListener("pointermove", onPointerMove);
      canvas.removeEventListener("pointerleave", onPointerLeave);
    };
  }, [canvas]);

  return hoveredNodeId;
}

/**
 * The actions for a node, floating above it at screen size whatever the zoom: for the node the pointer rests on, and
 * otherwise for the one selected node. One bar shows at a time. It shows only with the select tool, and hides while the
 * canvas is being dragged, panned, or marqueed, while a context menu is open, and while exporting. It is outside the
 * graph and the export subtree, so it never affects layout or an export.
 */
export function NodeToolbar() {
  const canvas = useAtomValue(canvasElementAtom);
  const selected = useAtomValue(selectedNodeIdsAtom);
  const isHandMode = useAtomValue(isHandModeAtom);
  const isMenuOpen = useAtomValue(nodeMenuAtom) !== null;
  const isExportOpen = useAtomValue(isExportOverlayOpenAtom);
  const isGesturing = useIsGraphInteracting();
  const hoveredNodeId = useHoveredNodeId(canvas);
  const [selectedNodeId] = selected;
  const nodeId = useIsNodeVisible(hoveredNodeId) ? hoveredNodeId : selected.size === 1 ? selectedNodeId : null;
  if (!nodeId || !canvas || isHandMode || isMenuOpen || isExportOpen || isGesturing) {
    return null;
  }

  return <NodeToolbarContent key={nodeId} nodeId={nodeId} canvas={canvas} isTransient={!selected.has(nodeId)} />;
}
