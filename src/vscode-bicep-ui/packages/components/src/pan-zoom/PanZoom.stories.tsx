// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Meta, StoryObj } from "@storybook/react-vite";

import { useRef } from "react";
import { styled } from "styled-components";
import { $Button, $Canvases, $Input, $Label, $Panel, $Row } from "../../.storybook/components";
import { Codicon } from "../codicon";
import { PanZoom } from "./PanZoom";
import { PanZoomProvider } from "./PanZoomProvider";
import { PanZoomTransformed } from "./PanZoomTransformed";
import { usePanZoomControl } from "./usePanZoomControl";
import { usePanZoomTransform } from "./usePanZoomTransform";
import { usePanZoomTransformListener } from "./usePanZoomTransformListener";

const meta: Meta<typeof PanZoom> = {
  title: "Examples/PanZoom",
  component: PanZoom,
  tags: ["autodocs"],
  parameters: { layout: "fullscreen" },
};

export default meta;

type Story = StoryObj<typeof PanZoom>;

const $Viewport = styled.div`
  display: flex;
  flex-direction: column;
  min-height: 0;
  background: var(--canvas);
`;

const $PanZoom = styled(PanZoom)`
  flex: 1;
  overflow: hidden;
  cursor: grab;
  user-select: none;

  &:active {
    cursor: grabbing;
  }
`;

const $Content = styled(PanZoomTransformed)`
  display: grid;
  place-items: center;
  width: 100%;
  height: 100%;
  background: radial-gradient(var(--border) 1px, transparent 1px) center / 16px 16px;
`;

const $Toolbar = styled($Row)`
  flex-wrap: wrap;
  border-bottom: 1px solid var(--border);
  background: var(--surface);
`;

const $Readout = styled.span`
  color: var(--muted);
  font-family: Consolas, monospace;
`;

function describeTransform(x: number, y: number, scale: number) {
  return `x: ${x.toFixed(2)}, y: ${y.toFixed(2)}, scale: ${scale.toFixed(2)}`;
}

function TransformValue() {
  const { x, y, scale } = usePanZoomTransform();
  return <$Readout>{describeTransform(x, y, scale)}</$Readout>;
}

function TransformListenerValue() {
  const ref = useRef<HTMLSpanElement>(null);
  usePanZoomTransformListener((x, y, scale) => {
    if (ref.current) ref.current.textContent = describeTransform(x, y, scale);
  });

  return <$Readout ref={ref}>{describeTransform(0, 0, 1)}</$Readout>;
}

function Controls() {
  const { zoomIn, zoomOut, reset, transform } = usePanZoomControl();

  return (
    <>
      <$Toolbar
        as="form"
        onSubmit={(event) => {
          event.preventDefault();
          const data = new FormData(event.currentTarget);
          transform(Number(data.get("x")), Number(data.get("y")), Number(data.get("scale")));
        }}
      >
        <$Button type="button" onClick={() => zoomIn(2)}>
          Zoom in
        </$Button>
        <$Button type="button" onClick={() => zoomOut(2)}>
          Zoom out
        </$Button>
        <$Button type="button" onClick={reset}>
          Reset
        </$Button>
        <$Label>
          X <$Input name="x" type="number" defaultValue={0} required />
        </$Label>
        <$Label>
          Y <$Input name="y" type="number" defaultValue={0} required />
        </$Label>
        <$Label>
          Scale <$Input name="scale" type="number" min="0.25" max="10" step="any" defaultValue={1} required />
        </$Label>
        <$Button type="submit">Apply</$Button>
      </$Toolbar>
      <$Toolbar>
        usePanZoomTransform <TransformValue />
      </$Toolbar>
      <$Toolbar>
        usePanZoomTransformListener <TransformListenerValue />
      </$Toolbar>
    </>
  );
}

function FileCanvas({ file, controls = false }: { file: string; controls?: boolean }) {
  return (
    <PanZoomProvider>
      <$Viewport>
        {controls ? <Controls /> : <$Toolbar>Drag to pan. Scroll to zoom up to 10x.</$Toolbar>}
        <$PanZoom maximumScale={10}>
          <$Content>
            <$Panel>
              <$Row>
                <Codicon name="file-code" size={16} />
                {file}
              </$Row>
            </$Panel>
          </$Content>
        </$PanZoom>
      </$Viewport>
    </PanZoomProvider>
  );
}

export const BasicUsage: Story = {
  render: () => (
    <$Canvases>
      <FileCanvas file="main.bicep" />
    </$Canvases>
  ),
};

export const MultipleProviders: Story = {
  render: () => (
    <$Canvases>
      <FileCanvas file="dev.bicepparam" />
      <FileCanvas file="prod.bicepparam" />
    </$Canvases>
  ),
};

export const Hooks: Story = {
  render: () => (
    <$Canvases>
      <FileCanvas file="main.bicep" controls />
    </$Canvases>
  ),
};
