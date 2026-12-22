// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { atom } from "jotai";
import { computePaintOrder } from "../paint-order";
import { edgesAtom } from "./edges";
import { nodesByIdAtom } from "./nodes";

const raisedNodeIdsAtom = atom<readonly string[]>([]);

export const bringToFrontAtom = atom(null, (get, set, id: string) => {
  const order = get(raisedNodeIdsAtom);
  if (order.at(-1) === id) return;
  const nodes = get(nodesByIdAtom);
  set(raisedNodeIdsAtom, [...order.filter((key) => key !== id && nodes[key]), id]);
});

export const paintOrderAtom = atom((get) =>
  computePaintOrder(
    Object.values(get(nodesByIdAtom)).map((node) => ({
      id: node.id,
      parentId: node.parentId,
      isCompound: get(node.childIdsAtom).length > 0,
      targetBox: get(node.targetBoxAtom),
    })),
    get(edgesAtom),
    get(raisedNodeIdsAtom),
  ),
);
