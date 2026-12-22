// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { PropsWithChildren } from "react";

import { PanZoomTransformed } from "@vscode-bicep-ui/components";
import { useContext } from "react";
import { styled } from "styled-components";
import { layoutReadyAtom } from "../atoms";
import { useGraphValue } from "../context/graph-store";
import { usePresence } from "../hooks/use-presence";
import { ReducedMotionContext } from "../motion";
import { EdgeLayer } from "./EdgeLayer";
import { NodeLayer } from "./NodeLayer";

const $GraphCoordinates = styled(PanZoomTransformed)`
  transform-origin: 0 0;
  height: 0;
  width: 0;
`;

// Nodes must mount to be measured. Custom children such as drop placeholders need no layout.
const $Layout = styled.div<{ $ready: boolean }>`
  opacity: ${({ $ready }) => ($ready ? 1 : 0)};
`;

export function GraphRenderer({ children }: PropsWithChildren) {
  const ready = useGraphValue(layoutReadyAtom);
  const { exitingNodes, exitingEdges, enteringNodeIds } = usePresence(useContext(ReducedMotionContext));
  return (
    <$GraphCoordinates data-export-graph="">
      <$Layout $ready={ready}>
        <EdgeLayer exitingNodes={exitingNodes} exitingEdges={exitingEdges} enteringNodeIds={enteringNodeIds} />
        <NodeLayer exitingNodes={exitingNodes} enteringNodeIds={enteringNodeIds} />
      </$Layout>
      {children}
    </$GraphCoordinates>
  );
}
