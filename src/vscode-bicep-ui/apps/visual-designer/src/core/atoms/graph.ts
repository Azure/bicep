// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphData, GraphPositions } from "@vscode-bicep-ui/components";
import type { GraphNode } from "../api";
import type { ClientGraph } from "../graph-model";

import { atom } from "jotai";
import { EMPTY_CLIENT_GRAPH, isCollapsible } from "../graph-model";
import { collapsedModuleIdsAtom } from "./view";

/** The latest graph from the host. */
export const sourceGraphAtom = atom<ClientGraph>(EMPTY_CLIENT_GRAPH);

/**
 * The host's revision of the source graph's topology. Layout requests send it back, so the host can tell
 * whether the graph they lay out is still current.
 */
export const sourceGraphRevisionAtom = atom<string | null>(null);

/** Palette origins survive document refreshes, but never pin a resource after a drag. */
export const dropOriginsAtom = atom<GraphPositions>(new Map());

/** Whether the host has answered a graph request, so an empty canvas means an empty document. */
export const graphReceivedAtom = atom(false);

/** Whether the canvas shows any nodes. */
export const graphHasNodesAtom = atom((get) => get(sourceGraphAtom).nodes.size > 0);

function describeDeclaration(node: GraphNode, collapsed: boolean, replacesPlaceholder: boolean) {
  return {
    nodeKind: node.kind,
    symbolicName: node.symbolName,
    resourceType: node.type,
    isCollection: node.isCollection,
    hasError: node.hasError,
    isCollapsed: collapsed,
    canCollapse: isCollapsible(node),
    sourceStatus: node.sourceStatus,
    sourceError: node.sourceError,
    isRemote: node.isRemote,
    replacesPlaceholder,
  };
}

export type BicepNodeData = ReturnType<typeof describeDeclaration>;

/** Describe every declaration. The graph alone decides which nodes and edges are visible. */
export const graphDataAtom = atom<GraphData<BicepNodeData>>((get) => {
  const source = get(sourceGraphAtom);
  const collapsedIds = get(collapsedModuleIdsAtom);
  const dropOrigins = get(dropOriginsAtom);
  return {
    nodes: [...source.nodes.values()].map((node) => {
      const collapsed = collapsedIds.has(node.id) && isCollapsible(node);
      const position = dropOrigins.get(node.id);
      return {
        id: node.id,
        parentId: node.parentId,
        collapsed,
        position,
        data: describeDeclaration(node, collapsed, !!position),
      };
    }),
    edges: [...source.edges.values()],
  };
});
