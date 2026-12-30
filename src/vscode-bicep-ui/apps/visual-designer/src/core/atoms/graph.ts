// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphData, GraphPositions } from "@vscode-bicep-ui/components";
import type { Point } from "@vscode-bicep-ui/math";
import type { GraphNode } from "../api";
import type { ClientGraph } from "../graph-model";

import { atom } from "jotai";
import { EMPTY_CLIENT_GRAPH, findRenames, getModulesWithNewChildren, isCollapsible } from "../graph-model";
import { forgetRemovedNodes, renameVisualSteps } from "../undo-history";
import { undoHistoryAtom } from "./history";
import { commitPendingResourcesAtom, pendingPlacementsAtom } from "./pending-changes";
import { collapsedModuleIdsAtom, focusedNodeIdAtom, pendingModuleExpansionsAtom, selectedNodeIdsAtom } from "./view";

/** The latest graph from the host. */
export const sourceGraphAtom = atom<ClientGraph>(EMPTY_CLIENT_GRAPH);

/**
 * The host's revision of the source graph's topology. Layout requests send it back, so the host can tell
 * whether the graph they lay out is still current.
 */
export const sourceGraphRevisionAtom = atom<string | null>(null);

/** Palette origins survive document refreshes, but never pin a resource after a drag. */
export const dropOriginsAtom = atom<GraphPositions>(new Map());

/** Seed a renamed declaration at its previous center without playing the drop animation. */
const renameOriginsAtom = atom<GraphPositions>(new Map());

/** Publish the new graph and its visual state together, before subscribers see any removed IDs. */
export const reconcileSourceGraphAtom = atom(null, (get, set, next: ClientGraph, positions: GraphPositions) => {
  const previous = get(sourceGraphAtom);
  const pending = get(pendingPlacementsAtom);
  const renames = findRenames(previous, next, pending);
  const arrived = getModulesWithNewChildren(previous, next, renames);
  const rename = (id: string) => renames.get(id) ?? id;

  if (renames.size || arrived.length) {
    set(collapsedModuleIdsAtom, new Set([...get(collapsedModuleIdsAtom)].map(rename).concat(arrived)));
  }
  if (renames.size) {
    set(selectedNodeIdsAtom, new Set([...get(selectedNodeIdsAtom)].map(rename)));
    const focused = get(focusedNodeIdAtom);
    if (focused !== null) set(focusedNodeIdAtom, rename(focused));
  }

  const centers = new Map<string, Point>();
  const priorOrigins = get(renameOriginsAtom);
  for (const [from, to] of renames) {
    const point = positions.get(from) ?? priorOrigins.get(from);
    if (point) centers.set(to, point);
  }
  set(renameOriginsAtom, centers);

  if ([...previous.nodes.keys()].some((id) => !next.nodes.has(id))) {
    const expansions = get(pendingModuleExpansionsAtom);
    if (expansions.size) {
      const retained = new Map<symbol, string>();
      for (const [request, id] of expansions) {
        const currentId = rename(id);
        if (next.nodes.get(currentId)?.kind === "module") retained.set(request, currentId);
      }
      set(pendingModuleExpansionsAtom, retained);
    }
    const history = get(undoHistoryAtom);
    const live = new Set([...next.nodes.keys(), ...pending.keys()]);
    set(undoHistoryAtom, forgetRemovedNodes(renames.size ? renameVisualSteps(history, renames) : history, live));
  }

  const origins = new Map([...pending].filter(([id]) => next.nodes.has(id) && !previous.nodes.has(id)));
  const retained = [...get(dropOriginsAtom)].filter(([id]) => next.nodes.has(id));
  set(dropOriginsAtom, new Map([...retained, ...origins]));
  if (origins.size) set(commitPendingResourcesAtom, new Set(origins.keys()));
  set(sourceGraphAtom, next);
});

/** Whether the host has answered a graph request, so an empty canvas means an empty document. */
export const graphReceivedAtom = atom(false);

/** Whether the canvas shows any nodes. */
export const graphHasNodesAtom = atom((get) => get(sourceGraphAtom).nodes.size > 0);

function describeDeclaration(node: GraphNode, collapsed: boolean, replacesPlaceholder: boolean, childCount: number) {
  const { errorCount, warningCount } = node;
  return {
    nodeKind: node.kind,
    symbolicName: node.symbolName,
    resourceType: node.type,
    isCollection: node.isCollection,
    context: childCount || errorCount || warningCount ? { childCount, errorCount, warningCount } : undefined,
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
  const renameOrigins = get(renameOriginsAtom);
  const childCounts = new Map<string, number>();
  for (const { parentId } of source.nodes.values()) {
    if (parentId !== null && collapsedIds.has(parentId)) {
      childCounts.set(parentId, (childCounts.get(parentId) ?? 0) + 1);
    }
  }
  return {
    nodes: [...source.nodes.values()].map((node) => {
      const collapsed = collapsedIds.has(node.id) && isCollapsible(node);
      const position = dropOrigins.get(node.id);
      const childCount = collapsed ? (childCounts.get(node.id) ?? 0) : 0;
      return {
        id: node.id,
        parentId: node.parentId,
        collapsed,
        position: position ?? renameOrigins.get(node.id),
        data: describeDeclaration(node, collapsed, !!position, childCount),
      };
    }),
    edges: [...source.edges.values()],
  };
});
