// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { NodeState } from "../atoms";

import { useAtomValueRawSync } from "jotai";
import { memo, useRef } from "react";
import { styled } from "styled-components";
import { useGraphStore, useGraphValue } from "../context/graph-store";
import { useContainerInsets, useNodeGeometry, useNodeGestures, useNodeZIndex } from "../hooks";
import { BaseNode } from "./BaseNode";
import { NodeContent } from "./NodeContent";

const $ChildRegion = styled.div`
  flex: none;
  /* A measurable probe before the children have positions. */
  width: 1px;
  height: 1px;
  pointer-events: none;
`;

const $PendingFrame = styled.div`
  position: absolute;
  width: max-content;
  display: flex;
  visibility: hidden;
  pointer-events: none;
`;

export interface GraphNodeProps {
  node: NodeState;
  isEntering?: boolean;
  isExiting?: boolean;
}

/**
 * A node in the graph. The same element is kept when the node becomes a container or stops being one.
 * It renders when its own data or children change, and measures itself whenever it does. A node whose
 * children are not placed yet, such as a module whose children are still being laid out, stays drawn as a
 * leaf, so it changes shape once, when they arrive.
 */
export const GraphNode = memo(function GraphNode({ node, isEntering = false, isExiting = false }: GraphNodeProps) {
  const ref = useRef<HTMLDivElement>(null);
  const pendingRef = useRef<HTMLDivElement>(null);
  const store = useGraphStore();
  const hasChildren = useGraphValue(node.childIdsAtom).length > 0;
  // A node is often placed between its render and its effects, as when a layout answers within the frame, which
  // `useGraphValue` would miss: it subscribes in an effect. `useSyncExternalStore` checks again once subscribed.
  const isPlaced = useAtomValueRawSync(node.isPlacedAtom, { store });
  const data = useGraphValue(node.dataAtom).value;
  // An exiting node keeps its shape while it fades, even once its children's positions are forgotten.
  const isContainer = hasChildren && (isPlaced || isExiting);
  const kind = isContainer ? "compound" : "atomic";

  const regionRef = useContainerInsets(node, isContainer ? ref : pendingRef, hasChildren && !isExiting);

  useNodeZIndex(ref, node.id);
  useNodeGestures(ref, node.id);
  useNodeGeometry(ref, regionRef, node, isContainer, isExiting);

  const region = hasChildren ? (
    <$ChildRegion ref={regionRef} aria-hidden="true" data-testid="graph-child-region" />
  ) : null;
  return (
    <>
      <BaseNode ref={ref} id={node.id} kind={kind} isEntering={isEntering} isPlaced={isPlaced} isExiting={isExiting}>
        <NodeContent id={node.id} kind={kind} data={data}>
          {isContainer ? region : undefined}
        </NodeContent>
      </BaseNode>
      {/* Measure the opening frame without replacing the visible card until layout answers. */}
      {hasChildren && !isContainer && (
        <$PendingFrame ref={pendingRef} inert aria-hidden="true">
          <NodeContent id={node.id} kind="compound" data={data}>
            {region}
          </NodeContent>
        </$PendingFrame>
      )}
    </>
  );
});
