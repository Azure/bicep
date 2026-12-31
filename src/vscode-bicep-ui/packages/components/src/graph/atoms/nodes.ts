// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Box } from "@vscode-bicep-ui/math";
import type { Atom, PrimitiveAtom } from "jotai";
import type { ContainerInsets } from "../types";

import { atom } from "jotai";
import { nodePositionsAtom } from "./positions";

/** Retain the original spacing for renderers that do not provide a child region. */
export const defaultInsets: ContainerInsets = { top: 40, right: 40, bottom: 40, left: 40 };

export function sameInsets(a: ContainerInsets | undefined, b: ContainerInsets | undefined): boolean {
  return (
    a === b || (!!a && !!b && a.top === b.top && a.right === b.right && a.bottom === b.bottom && a.left === b.left)
  );
}

export interface Size {
  width: number;
  height: number;
}

/**
 * A node the graph draws. A node keeps its state for as long as its ID and parent stay the same, so it
 * is not recreated when it becomes a container or stops being one.
 */
export interface NodeState {
  readonly id: string;
  /** The container this node is drawn inside, or null at the root. */
  readonly parentId: string | null;
  /** The nodes drawn inside this one. A node with children is a container. */
  readonly childIdsAtom: PrimitiveAtom<readonly string[]>;
  readonly dataAtom: PrimitiveAtom<{ value: unknown }>;
  /** The size of the node's content, measured once it renders. Containers are sized by their children. */
  readonly sizeAtom: PrimitiveAtom<Size | null>;
  readonly insetsAtom: PrimitiveAtom<ContainerInsets>;
  /**
   * Whether the node has a position: its own, or for a container, one of its children's. A node that is not placed
   * renders hidden, so it is still measured, and a container is drawn as a leaf until one of its children is placed.
   */
  readonly isPlacedAtom: Atom<boolean>;
  /**
   * Where the node belongs: around its position at its measured size, or around its children's target
   * boxes plus padding. A container none of whose children has a target box yet belongs where it would as a
   * leaf. Null until the node has both a position and a size.
   */
  readonly targetBoxAtom: Atom<Box | null>;
  /** Where the node is drawn, which moves toward the target box. Only the node's motion writes it. */
  readonly boxAtom: PrimitiveAtom<Box | null>;
}

export type NodeKind = "atomic" | "compound";

const emptyNodes: Readonly<Record<string, NodeState>> = Object.create(null);
export const nodesByIdAtom = atom(emptyNodes);

/** The child region is independent of the frame that surrounds it. */
export function encloseBoxes(boxes: readonly Box[]): Box | null {
  if (boxes.length === 0) {
    return null;
  }

  return {
    min: {
      x: Math.min(...boxes.map((box) => box.min.x)),
      y: Math.min(...boxes.map((box) => box.min.y)),
    },
    max: {
      x: Math.max(...boxes.map((box) => box.max.x)),
      y: Math.max(...boxes.map((box) => box.max.y)),
    },
  };
}

export function frameBox(region: Box, insets: ContainerInsets): Box {
  return {
    min: { x: region.min.x - insets.left, y: region.min.y - insets.top },
    max: { x: region.max.x + insets.right, y: region.max.y + insets.bottom },
  };
}

export function createNodeState(
  id: string,
  parentId: string | null,
  childIds: readonly string[],
  data: unknown,
): NodeState {
  const childIdsAtom = atom(childIds);
  const sizeAtom = atom<Size | null>(null);
  const insetsAtom = atom(defaultInsets);
  const centerAtom = atom((get) => get(nodePositionsAtom).centers.get(id));
  const isPlacedAtom: Atom<boolean> = atom((get) => {
    const ids = get(childIdsAtom);

    if (ids.length === 0) {
      return get(centerAtom) !== undefined;
    }

    const nodesById = get(nodesByIdAtom);
    return ids.some((childId) => {
      const child = nodesById[childId];
      return child ? get(child.isPlacedAtom) : false;
    });
  });
  const targetBoxAtom: Atom<Box | null> = atom((get) => {
    const ids = get(childIdsAtom);

    if (ids.length > 0) {
      const nodesById = get(nodesByIdAtom);
      const childBoxes = ids.flatMap((childId) => {
        const child = nodesById[childId];
        const box = child ? get(child.targetBoxAtom) : null;
        return box ? [box] : [];
      });

      const region = encloseBoxes(childBoxes);
      if (region) {
        return frameBox(region, get(insetsAtom));
      }
    }

    const center = get(centerAtom);
    const size = get(sizeAtom);

    if (!center || !size) {
      return null;
    }

    return {
      min: { x: center.x - size.width / 2, y: center.y - size.height / 2 },
      max: { x: center.x + size.width / 2, y: center.y + size.height / 2 },
    };
  });

  return {
    id,
    parentId,
    childIdsAtom,
    // Node data can itself be a function, which Jotai would interpret as a read or an updater.
    dataAtom: atom({ value: data }),
    sizeAtom,
    insetsAtom,
    isPlacedAtom,
    targetBoxAtom,
    boxAtom: atom<Box | null>(null),
  };
}
