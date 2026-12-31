// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { ReactNode } from "react";
import type { GraphProps, NodeRenderProps } from "../types";

import { useCallback, useContext, useImperativeHandle, useLayoutEffect, useMemo } from "react";
import { bringToFrontAtom, defaultPadding, nodePaddingAtom, nodesByIdAtom } from "../atoms";
import { GraphStoreContext, useGraphStore } from "../context/graph-store";
import { NodeInteractionContext } from "../context/node-interactions";
import { projectGraph } from "../graph-projection";
import { useGraph } from "../hooks/use-graph";
import { useGraphSelection } from "../hooks/use-graph-selection";
import { useNodeDrag } from "../hooks/use-node-drag";
import { useGraphLayout } from "../layout/use-graph-layout";
import { ReducedMotionContext } from "../motion";
import { defaultGraphTheme, GraphThemeContext } from "../theme";
import { GraphProvider } from "./GraphProvider";
import { GraphRenderer } from "./GraphRenderer";
import { NodeRenderer } from "./NodeContent";
import { Viewport } from "./Viewport";

/** Standalone graphs create a private scope. An explicit provider also makes it available to siblings. */
export function Graph<T>(props: GraphProps<T>) {
  const store = useContext(GraphStoreContext);
  const graph = <GraphInstance {...props} />;
  return store ? graph : <GraphProvider>{graph}</GraphProvider>;
}

function GraphInstance<T>(props: GraphProps<T>) {
  const {
    nodes,
    edges,
    theme = defaultGraphTheme,
    renderNode,
    ref,
    mode = "pan",
    children,
    draggable = false,
    onNodeDoubleClick,
    onNodeContextMenu,
  } = props;
  const store = useGraphStore();
  const handle = useGraph();
  useImperativeHandle(ref, () => handle, [handle]);
  const projection = useMemo(() => projectGraph({ nodes, edges }), [nodes, edges]);
  useLayoutEffect(() => {
    store.set(nodePaddingAtom, { ...defaultPadding, ...theme.containerPadding });
  }, [theme.containerPadding, store]);
  const layout = useGraphLayout(projection, props);
  const drag = useNodeDrag(projection, props, layout);
  const selection = useGraphSelection(projection, props);
  const contextMenu = useCallback(
    (id: string | null, point: { x: number; y: number }) => {
      if (id !== null && store.get(nodesByIdAtom)[id]) store.set(bringToFrontAtom, id);
      onNodeContextMenu?.(id, point);
    },
    [onNodeContextMenu, store],
  );

  return (
    <GraphThemeContext.Provider value={theme}>
      <ReducedMotionContext.Provider value={props.reduceMotion ?? false}>
        <NodeRenderer.Provider value={renderNode as (node: NodeRenderProps<unknown>) => ReactNode}>
          <NodeInteractionContext.Provider value={{ ...drag, mode, draggable, onNodeDoubleClick }}>
            <Viewport mode={mode} showBackground={props.showBackground} {...selection} onNodeContextMenu={contextMenu}>
              <GraphRenderer>{children}</GraphRenderer>
            </Viewport>
          </NodeInteractionContext.Provider>
        </NodeRenderer.Provider>
      </ReducedMotionContext.Provider>
    </GraphThemeContext.Provider>
  );
}
