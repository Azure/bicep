// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Meta, StoryObj } from "@storybook/react-vite";
import type { GraphProps } from "./index";

import { styled } from "styled-components";
import { Graph } from "./index";
import { defaultGraphTheme } from "./theme";

const meta = {
  title: "Examples/Graph",
  component: Graph<string>,
} satisfies Meta<typeof Graph<string>>;

export default meta;

const $Viewport = styled.div`
  position: relative;
  height: 360px;
  flex: 1;
`;

const $Pair = styled.div`
  display: flex;
  gap: 16px;
`;

const $Node = styled.div<{ $selected: boolean; $container: boolean }>`
  flex: 1;
  padding: 10px 16px;
  white-space: nowrap;
  border: 2px solid ${({ $selected }) => ($selected ? "#2563eb" : "#94a3b8")};
  border-radius: 8px;
  background: ${({ $container }) => ($container ? "#e2e8f0" : "white")};
  color: #0f172a;
`;

const graph: GraphProps<string> = {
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
    <$Viewport>
      <Graph {...args} />
    </$Viewport>
  ),
};

const darkTheme = {
  ...defaultGraphTheme,
  viewport: { background: "#0f172a", dotColor: "#475569" },
  edge: { color: "#0ea5e9" },
};

export const IndependentGraphs: StoryObj<typeof meta> = {
  args: graph,
  render: (args) => (
    <$Pair>
      <$Viewport>
        <Graph {...args} />
      </$Viewport>
      <$Viewport>
        <Graph {...args} theme={darkTheme} />
      </$Viewport>
    </$Pair>
  ),
};
