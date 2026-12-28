// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { ReactNode } from "react";
import type { NodeKind } from "../atoms";
import type { NodeRenderProps } from "../types";

import { atom } from "jotai";
import { createContext, useContext, useMemo } from "react";
import { selectedIdsAtom } from "../atoms";
import { useGraphValue } from "../context/graph-store";

export const NodeRenderer = createContext<(props: NodeRenderProps<unknown>) => ReactNode>(() => {
  throw new Error("Graph requires a graph provider.");
});

export function NodeContent(props: { id: string; kind: NodeKind; data: unknown; children?: ReactNode }) {
  const renderNode = useContext(NodeRenderer);
  const selected = useGraphValue(useMemo(() => atom((get) => get(selectedIdsAtom).has(props.id)), [props.id]));
  return renderNode({
    id: props.id,
    data: props.data,
    isContainer: props.kind === "compound",
    selected,
    children: props.children,
  });
}
