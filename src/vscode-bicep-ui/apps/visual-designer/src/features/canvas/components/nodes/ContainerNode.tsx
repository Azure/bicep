// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { ReactNode } from "react";
import type { DefaultTheme } from "styled-components";
import type { BicepNodeData } from "@/core";

import { AzureIcon, Codicon, useContainerTransition } from "@vscode-bicep-ui/components";
import { animate } from "motion";
import { motion } from "motion/react";
import { useId, useLayoutEffect, useRef } from "react";
import { keyframes, styled, useTheme } from "styled-components";
import { ICON_BUTTON_ICON_SIZE } from "@/ui";
import { camelCaseToWords } from "@/utils";
import { ContextStrip, describeContext } from "./ContextStrip";

/** Matches `ResourceNode`, so a collapsed container reads as one more node on the graph. */
const COLLAPSED_HEIGHT = 76;
const COLLAPSED_ICON_SIZE = 36;
export const HEADER_HEIGHT = 48;
const HEADER_ICON_SIZE = 24;
/** A fixed line height lets the type label animate to an exact height. */
const TYPE_LABEL_LINE_HEIGHT = 16;

const LABEL_SHOWN = { height: TYPE_LABEL_LINE_HEIGHT, marginTop: 2, opacity: 1 } as const;

export interface ContainerNodeProps {
  selected: boolean;
  focused: boolean;
  restoring: boolean;
  expanded: boolean;
  data: BicepNodeData;
  children?: ReactNode;
}

type FrameProps = {
  $hasError?: boolean;
  $isCollection?: boolean;
  $isSelected?: boolean;
  $expanded: boolean;
};

/** Every container frame, module or resource, sits a step below the nodes inside it; collapsed, it is a node. */
function getFrameBackground(expanded: boolean, theme: DefaultTheme) {
  return expanded ? theme.node.compoundBackground : theme.node.background;
}

/**
 * An expanded frame is a region rather than an object, so only nodes cast shadows and stand above the frames around
 * them. High-contrast themes cast none and mark hover with a ring, which frames keep.
 */
function isFlat(expanded: boolean, theme: DefaultTheme) {
  return expanded && theme.node.shadow !== "none";
}

function getRestingShadow({ $expanded, $isSelected, $hasError, theme }: FrameProps & { theme: DefaultTheme }) {
  if ($isSelected) {
    return $hasError ? theme.node.selectedErrorShadow : theme.node.selectedShadow;
  }

  return $expanded ? "none" : theme.node.shadow;
}

function getHoverShadow({ $expanded, $isSelected, $hasError, theme }: FrameProps & { theme: DefaultTheme }) {
  if ($isSelected) {
    return $hasError ? theme.node.selectedErrorShadow : theme.node.selectedShadow;
  }

  if (isFlat($expanded, theme)) {
    return "none";
  }

  return $hasError ? theme.node.hoverErrorShadow : theme.node.hoverShadow;
}

const $Frame = styled.div<FrameProps>`
  --strip-inset: ${({ $expanded }) => ($expanded ? "24px" : "12px")};
  position: relative;
  flex: 1 1 auto;
  display: flex;
  flex-direction: column;
  margin: 4px;
  box-sizing: border-box;
  min-width: ${({ $expanded }) => ($expanded ? "0" : "220px")};
  border: ${({ theme }) => theme.node.borderWidth} solid
    ${({ $hasError, $isSelected, theme }) =>
      $hasError ? theme.error : $isSelected ? theme.node.focusBorder : theme.node.border};
  border-radius: ${({ $expanded }) => ($expanded ? 12 : 8)}px;
  background-color: ${({ $expanded, theme }) => getFrameBackground($expanded, theme)};
  box-shadow: ${getRestingShadow};
  transition:
    border-color 180ms ease,
    box-shadow 180ms ease;

  &:hover {
    border-color: ${({ $hasError, $isSelected, theme }) =>
      $hasError ? theme.error : $isSelected ? theme.node.focusBorder : theme.node.hoverBorder};
    box-shadow: ${getHoverShadow};
  }

  ${({ $isCollection, $hasError, $isSelected, $expanded, theme }) => {
    const offset = theme.node.collectionOffset;
    return $isCollection
      ? `
    margin-right: ${4 + offset}px;
    margin-bottom: ${4 + offset}px;
    &::before {
      content: '';
      position: absolute;
      top: ${offset}px;
      left: ${offset}px;
      right: -${offset}px;
      bottom: -${offset}px;
      border: ${theme.node.borderWidth} solid ${$hasError ? theme.error : $isSelected ? theme.node.focusBorder : theme.node.border};
      border-radius: ${$expanded ? 14 : 10}px;
      background-color: ${getFrameBackground($expanded, theme)};
      z-index: -1;
      box-shadow: ${getRestingShadow({ $expanded, $isSelected, $hasError, theme })};
      transition: border-color 180ms ease, box-shadow 180ms ease;
    }
    &:hover::before {
      border-color: ${$hasError ? theme.error : $isSelected ? theme.node.focusBorder : theme.node.hoverBorder};
    }
  `
      : "";
  }}
`;

const $Content = styled.div`
  /* The child's 4px margin aligns its left edge with the header icon and footer. */
  padding: 4px 20px 20px;

  &:last-child {
    padding-bottom: 24px;
  }
`;

const $Row = styled.div<{ $expanded: boolean }>`
  display: flex;
  contain: ${({ $expanded }) => ($expanded ? "inline-size" : "none")};
  flex: 0 0
    ${({ $expanded, theme }) => ($expanded ? `${HEADER_HEIGHT}px` : `calc(${COLLAPSED_HEIGHT}px - 2 * ${theme.node.borderWidth})`)};
  align-items: center;
  box-sizing: border-box;
  padding: 0 12px 0 ${({ $expanded }) => ($expanded ? "24px" : "20px")};
`;

const $Icon = styled.div`
  position: relative;
  display: flex;
  flex: 0 0 auto;
  transform-origin: left center;
`;

/**
 * The module folder with a cloud pressed into its front panel, marking a module from a registry or template spec. It is
 * the Azure folder icon with one more shape in the folder's own gold, so it reads as one icon in every theme.
 */
function RemoteFolderIcon({ size }: { size: number }) {
  // Each icon needs its own gradient id: an export clones the canvas, and ids must stay unique within a document.
  const gradientId = useId();

  return (
    <svg width={size} height={size} viewBox="0 0 18 18" role="img" data-testid="remote-module-icon">
      <title>Remote module</title>
      <defs>
        <linearGradient id={gradientId} x1="9.252" y1="0.485" x2="8.842" y2="16.966" gradientUnits="userSpaceOnUse">
          <stop offset="0" stopColor="#ffd400" />
          <stop offset="0.415" stopColor="#ffd000" />
          <stop offset="0.845" stopColor="#ffc301" />
          <stop offset="1" stopColor="#ffbd02" />
        </linearGradient>
      </defs>
      <path
        d="M17.579,3.283H9.727a.419.419,0,0,1-.233-.07L7.251,1.721a.42.42,0,0,0-.233-.071H.421A.42.42,0,0,0,0,2.07V15.93a.42.42,0,0,0,.421.42H17.579A.42.42,0,0,0,18,15.93V3.7A.42.42,0,0,0,17.579,3.283Z"
        fill="#dfa500"
      />
      <rect x="1.636" y="2.455" width="4.091" height="0.818" rx="0.172" fill="#fff" />
      <path
        d="M17.579,3.263H8.956a.421.421,0,0,0-.3.123L7.272,4.773a.42.42,0,0,1-.3.123H.421A.42.42,0,0,0,0,5.316V15.91a.42.42,0,0,0,.421.419H17.579A.42.42,0,0,0,18,15.91V3.683A.42.42,0,0,0,17.579,3.263Z"
        fill={`url(#${gradientId})`}
      />
      <path
        d="M6.1 13.4 H12.1 A1.9 1.9 0 0 0 12.3 9.6 A2.7 2.7 0 0 0 7.2 8.8 A2.3 2.3 0 0 0 6.1 13.4 Z"
        fill="#c98f00"
      />
    </svg>
  );
}

const $Text = styled.div<{ $isInline?: boolean }>`
  display: flex;
  flex: 1 1 auto;
  flex-direction: ${({ $isInline }) => ($isInline ? "row" : "column")};
  align-items: ${({ $isInline }) => ($isInline ? "baseline" : "stretch")};
  gap: ${({ $isInline }) => ($isInline ? "8px" : "0")};
  justify-content: ${({ $isInline }) => ($isInline ? "flex-start" : "center")};
  min-width: 0;
  margin: 0 8px 0 12px;
  overflow: hidden;
`;

const $SymbolicName = styled.div`
  font-size: 15px;
  font-weight: 600;
  color: ${({ theme }) => theme.text.primary};
  letter-spacing: -0.01em;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
`;

const $TypeLabel = styled(motion.div)`
  font-size: 12px;
  font-weight: 500;
  line-height: ${TYPE_LABEL_LINE_HEIGHT}px;
  color: ${({ theme }) => theme.text.secondary};
  letter-spacing: 0.02em;
  text-transform: uppercase;
  white-space: nowrap;
  overflow: hidden;
`;

/**
 * A module's background state, which the user should see without pointing at it: progress while it is restored, or an
 * error when its source could not be loaded. It is not a control; the node's toolbar and context menu expand it.
 */
const $Status = styled.div<{ $isError: boolean }>`
  display: flex;
  flex: 0 0 auto;
  margin-left: auto;
  color: ${({ $isError, theme }) => ($isError ? theme.error : theme.iconButton.color)};
`;

const spin = keyframes`
  to {
    transform: rotate(360deg);
  }
`;

const $ProgressRing = styled.div`
  display: flex;
  animation: ${spin} 1s linear infinite;
`;

/**
 * A node that can be drawn around its children: a module, or a resource with child resources or declarations scoped to it.
 * Both kinds share one frame and differ only in the header's icon and type label.
 */
export function ContainerNode({ data, expanded, focused, restoring, selected, children }: ContainerNodeProps) {
  const {
    symbolicName,
    isCollection,
    context,
    isCollapsed,
    sourceStatus,
    sourceError,
    nodeKind,
    resourceType,
    isRemote,
  } = data;
  const isResource = nodeKind === "resource";
  const typeLabel = isResource ? camelCaseToWords(resourceType.split("/").pop()) : "Module";
  const theme = useTheme();
  const frameRef = useRef<HTMLDivElement>(null);
  const iconRef = useRef<HTMLDivElement>(null);
  const transition = useContainerTransition();
  const iconSize = expanded ? HEADER_ICON_SIZE : COLLAPSED_ICON_SIZE;

  // The graph morphs the node's box when the module opens or closes; the icon and background change
  // with it. The header keeps its final size so measurement doesn't follow the animation.
  const wasExpandedRef = useRef(expanded);
  useLayoutEffect(() => {
    const wasExpanded = wasExpandedRef.current;
    wasExpandedRef.current = expanded;
    const frame = frameRef.current;
    const icon = iconRef.current;

    if (wasExpanded === expanded || !transition.duration || !frame || !icon) {
      return;
    }

    const background = (containerExpanded: boolean) => getFrameBackground(containerExpanded, theme);
    const otherIconSize = expanded ? COLLAPSED_ICON_SIZE : HEADER_ICON_SIZE;
    const iconControls = animate(icon, { scale: [otherIconSize / iconSize, 1] }, transition);
    const backgroundControls = animate(
      frame,
      { backgroundColor: [background(wasExpanded), background(expanded)] },
      transition,
    );
    // Afterwards the theme sets the background again, so a theme change applies.
    void backgroundControls.then(() => {
      frame.style.backgroundColor = "";
    });

    return () => {
      iconControls.stop();
      backgroundControls.stop();
      frame.style.backgroundColor = "";
    };
  }, [iconSize, expanded, transition, theme]);

  return (
    <$Frame
      ref={frameRef}
      $hasError={!!context?.errorCount}
      $isCollection={isCollection}
      $isSelected={selected}
      $expanded={expanded}
      role="group"
      aria-label={symbolicName}
      aria-description={describeContext(context)}
      data-focused={focused}
      data-selected={selected}
      data-module-collapsed={isCollapsed}
    >
      <$Row $expanded={expanded}>
        <$Icon ref={iconRef}>
          {isRemote && !isResource ? (
            <RemoteFolderIcon size={iconSize} />
          ) : (
            <AzureIcon resourceType={isResource ? resourceType : "folder"} size={iconSize} />
          )}
        </$Icon>
        <$Text $isInline={expanded}>
          <$SymbolicName>{symbolicName}</$SymbolicName>
          {/* Every header names the kind of node, collapsed or not: a resource type, or "Module". */}
          <$TypeLabel
            initial={false}
            animate={expanded ? { ...LABEL_SHOWN, marginTop: 0 } : LABEL_SHOWN}
            transition={transition}
          >
            {typeLabel}
          </$TypeLabel>
        </$Text>
        {restoring ? (
          <$Status $isError={false} title="Restoring module..." data-export-exclude="">
            <$ProgressRing data-testid="module-restore-status">
              <Codicon name="loading" size={ICON_BUTTON_ICON_SIZE} />
            </$ProgressRing>
          </$Status>
        ) : (
          sourceStatus === "error" && (
            <$Status
              $isError
              role="img"
              aria-label="The module's source could not be loaded"
              title={sourceError ?? "The module's source could not be loaded."}
              data-export-exclude=""
            >
              <Codicon name="error" size={ICON_BUTTON_ICON_SIZE} />
            </$Status>
          )
        )}
      </$Row>
      {expanded && <$Content>{children}</$Content>}
      {context && <ContextStrip {...context} />}
    </$Frame>
  );
}
