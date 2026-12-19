// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { InteractionMode } from "../types";

import { createContext, useContext } from "react";

export interface NodeInteractions {
  mode: InteractionMode;
  draggable: boolean;
  onNodeDragStart(id: string): void;
  onNodeDrag(id: string, dx: number, dy: number): void;
  onNodeDragEnd(id: string): void;
  onNodeDoubleClick?: (id: string) => void;
}

export const NodeInteractionContext = createContext<NodeInteractions | null>(null);

export function useNodeInteractions() {
  const interactions = useContext(NodeInteractionContext);
  if (!interactions) throw new Error("Node gestures require a Graph.");
  return interactions;
}
