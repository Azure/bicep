// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { EdgeAtomValue, NodeState } from "../atoms";
import type { EdgeStacking } from "../paint-order";

import { useId, useMemo } from "react";
import { styled } from "styled-components";
import { edgesAtom, nodesByIdAtom } from "../atoms";
import { useGraphValue } from "../context/graph-store";
import { useGraphTheme } from "../theme";
import { StraightEdge } from "./StraightEdge";

const $MarkerDefinitions = styled.svg`
  position: absolute;
  width: 0;
  height: 0;
  overflow: hidden;
  pointer-events: none;
`;

function ArrowMarker({ id }: { id: string }) {
  const theme = useGraphTheme();
  return (
    <$MarkerDefinitions>
      <defs>
        <marker
          id={id}
          markerWidth="6"
          markerHeight="10"
          refX="5"
          refY="5"
          viewBox="0 0 6 10"
          markerUnits="strokeWidth"
          orient="auto"
        >
          <polyline
            points="1.5,1 5,5 1.5,9"
            fill="none"
            strokeWidth="1"
            stroke={theme.edge.color}
            strokeLinecap="round"
            strokeLinejoin="round"
          />
        </marker>
      </defs>
    </$MarkerDefinitions>
  );
}

export interface EdgeLayerProps {
  exitingNodes: readonly NodeState[];
  exitingEdges: readonly EdgeAtomValue[];
  /** An edge to a node fading in fades in with it. */
  enteringNodeIds: ReadonlySet<string>;
}

/**
 * Draws every edge, stacked among the children of its endpoints' parents (see `getEdgeZIndex`). An edge that is
 * fading out with its nodes is stacked by the nearest ancestor still shown, such as a container that closed.
 */
export function EdgeLayer({ exitingNodes, exitingEdges, enteringNodeIds }: EdgeLayerProps) {
  const edges = useGraphValue(edgesAtom);
  const nodesById = useGraphValue(nodesByIdAtom);

  const arrowMarkerId = useId();
  const paths = useMemo(() => {
    const exitingById = new Map(exitingNodes.map((node) => [node.id, node]));
    const resolve = (id: string) => nodesById[id] ?? exitingById.get(id);
    const getShownParentId = (node: NodeState): string | null => {
      for (let id = node.parentId; id !== null; id = resolve(id)?.parentId ?? null) {
        if (nodesById[id]) {
          return id;
        }
      }

      return null;
    };

    return [
      ...edges.map((edge) => ({ edge, isExiting: false })),
      ...exitingEdges.map((edge) => ({ edge, isExiting: true })),
    ].flatMap(({ edge, isExiting }) => {
      const from = resolve(edge.fromId);
      const to = resolve(edge.toId);
      if (!from || !to) {
        return [];
      }

      const stacking: EdgeStacking = {
        parentIds: [getShownParentId(from), getShownParentId(to)],
        endpointIds: [from.id, to.id],
      };
      const isEntering = enteringNodeIds.has(edge.fromId) || enteringNodeIds.has(edge.toId);

      return [
        <StraightEdge
          arrowMarkerId={arrowMarkerId}
          key={edge.id}
          id={edge.id}
          from={from}
          to={to}
          stacking={stacking}
          isEntering={isEntering}
          isExiting={isExiting}
        />,
      ];
    });
  }, [arrowMarkerId, edges, enteringNodeIds, exitingEdges, exitingNodes, nodesById]);
  return (
    <>
      <ArrowMarker id={arrowMarkerId} />
      {paths}
    </>
  );
}
