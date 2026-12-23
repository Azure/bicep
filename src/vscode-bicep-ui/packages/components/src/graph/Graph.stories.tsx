// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Meta, StoryObj } from "@storybook/react-vite";
import type { GraphProps } from "./index";

import { styled } from "styled-components";
import { $Canvases, $Panel } from "../../.storybook/components";
import { Graph } from "./index";
import { defaultGraphTheme } from "./theme";

const meta = {
  title: "Examples/Graph",
  component: Graph<string>,
  parameters: { layout: "fullscreen" },
} satisfies Meta<typeof Graph<string>>;

export default meta;

const $Viewport = styled.div`
  position: relative;
  min-height: 0;

  &:nth-child(2) {
    color-scheme: dark;
  }

  :root[data-theme="dark"] &:nth-child(2) {
    color-scheme: light;
  }
`;

const $Node = styled($Panel)<{ $selected: boolean; $container: boolean }>`
  flex: 1;
  padding: 8px 16px;
  white-space: nowrap;
  border-color: ${({ $selected }) => ($selected ? "var(--accent)" : "var(--border)")};
  background: ${({ $container }) => ($container ? "var(--subtle)" : "var(--surface)")};
  outline: ${({ $selected }) => ($selected ? "1px solid var(--accent)" : "none")};
`;

const graphTheme = {
  ...defaultGraphTheme,
  viewport: { background: "var(--canvas)", dotColor: "var(--border)" },
  edge: { color: "var(--muted)" },
  marquee: { border: "var(--accent)", background: "color-mix(in srgb, var(--accent) 12%, transparent)" },
  cursors: { arrow: "default", hand: "grab", grabbing: "grabbing" },
};

const graph: GraphProps<string> = {
  theme: graphTheme,
  nodes: [
    { id: "pipeline", data: "Pipeline" },
    { id: "build", parentId: "pipeline", data: "Build" },
    { id: "test", parentId: "pipeline", data: "Test" },
    { id: "publish", data: "Publish" },
  ],
  edges: [
    { id: "build-test", sourceId: "build", targetId: "test" },
    { id: "test-publish", sourceId: "test", targetId: "publish" },
  ],
  layout: () =>
    new Map([
      ["build", { x: 0, y: 0 }],
      ["test", { x: 160, y: 0 }],
      ["publish", { x: 360, y: 0 }],
    ]),
  renderNode: ({ data, isContainer, selected }) => (
    <$Node $selected={selected} $container={isContainer}>
      {data}
    </$Node>
  ),
  mode: "select",
  draggable: true,
};

export const Nested: StoryObj<typeof meta> = {
  args: graph,
  render: (args) => (
    <$Canvases>
      <$Viewport>
        <Graph {...args} />
      </$Viewport>
    </$Canvases>
  ),
};

export const IndependentGraphs: StoryObj<typeof meta> = {
  args: graph,
  render: (args) => (
    <$Canvases>
      <$Viewport>
        <Graph {...args} />
      </$Viewport>
      <$Viewport>
        <Graph {...args} />
      </$Viewport>
    </$Canvases>
  ),
};
