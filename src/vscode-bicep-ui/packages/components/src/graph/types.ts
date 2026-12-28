// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Box, Point } from "@vscode-bicep-ui/math";
import type { ReactNode, Ref } from "react";

export interface GraphNode<T> {
  readonly id: string;
  readonly parentId?: string | null;
  /** Initial center, not a constraint on subsequent drags or layouts. */
  readonly position?: Readonly<Point>;
  readonly collapsed?: boolean;
  readonly data: T;
}

export interface GraphEdge {
  readonly id: string;
  readonly sourceId: string;
  readonly targetId: string;
}

export interface GraphData<T> {
  readonly nodes: readonly GraphNode<T>[];
  readonly edges: readonly GraphEdge[];
}

export type GraphPositions = ReadonlyMap<string, Readonly<Point>>;
export type ContainerInsets = Readonly<{ top: number; right: number; bottom: number; left: number }>;
export type MeasuredNode<T> = GraphNode<T> & {
  parentId: string | null;
  width: number;
  height: number;
  /** Space between the container's outer box and its child region, in graph coordinates. */
  insets?: ContainerInsets;
};
export interface MeasuredGraph<T> {
  nodes: MeasuredNode<T>[];
  edges: GraphEdge[];
}

/** Centers of visible leaves, optionally with the layout engine's own framing bounds. */
export type LayoutResult = GraphPositions | { positions: GraphPositions; bounds: Box };
/** Returning null withdraws the request without committing positions. */
export type GraphLayout<T> = (
  graph: MeasuredGraph<T>,
  signal: AbortSignal,
) => LayoutResult | null | Promise<LayoutResult | null>;

/** A drag identifies the grabbed node and counts the original targets, not the descendants that moved. */
export type PositionChange = { before: GraphPositions; after: GraphPositions } & (
  { cause: "drag"; nodeId: string; draggedNodeCount: number } | { cause: "reset" }
);
export type ResetOutcome = "applied" | "cancelled" | "failed";
export type InteractionMode = "pan" | "select" | "hand";
export type NodeClickModifiers = { additive: boolean };

export type NodeRenderProps<T> = {
  id: string;
  data: T;
  selected: boolean;
  /** True when the node is drawn as a frame around its children. */
  isContainer: boolean;
  /**
   * A placeholder sized to the bounds of the child nodes, not the nodes themselves.
   * Render it once in normal flow and let the frame size itself around it, e.g.
   * a column with a header, `{children}`, and a footer.
   *
   * Graph measures the surrounding insets before the children are placed. Keep
   * those insets independent of the placeholder size. Don't stretch, constrain
   * or transform the region. Use inline-size containment on wide labels so the
   * child region determines the frame width.
   */
  children?: ReactNode;
};

export interface GraphTheme {
  viewport: { background: string; dotColor: string };
  edge: { color: string };
  marquee: { border: string; background: string };
  grabCursor: { background: string; blur: number };
  cursors?: { arrow: string; hand: string; grabbing: string };
}

export interface GraphHandle {
  fitView(): void;
  /** Fit the node's bounds in the viewport, adjusting the scale if needed. */
  focusNode(id: string): void;
  /** Pan to the node's center without changing the current scale. */
  centerNode(id: string): void;
  zoomIn(factor?: number): void;
  zoomOut(factor?: number): void;
  resetLayout(): Promise<ResetOutcome>;
  restorePositions(positions: GraphPositions): void;
  /** Established centers only, excluding temporary starting points for nodes awaiting layout. */
  getPositions(): GraphPositions;
  getBounds(): Box | null;
  /** Convert a browser client point, accounting for the viewport's offset in the page. */
  clientToGraph(point: Point): Point;
  graphToClient(point: Point): Point;
}

export type GraphProps<T> = GraphData<T> & {
  ref?: Ref<GraphHandle>;
  layout: GraphLayout<T>;
  renderNode: (node: NodeRenderProps<T>) => ReactNode;
  theme?: GraphTheme;
  /** Additional content in graph coordinates, independent of node measurement and layout. */
  children?: ReactNode;
  mode?: InteractionMode;
  draggable?: boolean;
  reduceMotion?: boolean;
  showBackground?: boolean;
  selectedNodeIds?: ReadonlySet<string>;
  onSelectionChange?: (ids: ReadonlySet<string>) => void;
  onNodeClick?: (id: string | null, modifiers: NodeClickModifiers) => void;
  onNodeDoubleClick?: (id: string) => void;
  onNodeContextMenu?: (id: string | null, clientPoint: Point) => void;
  onDraggingChange?: (dragging: boolean) => void;
  onPositionsChange?: (change: PositionChange) => void;
  onLayoutError?: (error: unknown) => void;
};
