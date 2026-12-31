// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Meta, StoryObj } from "@storybook/react-vite";

import { styled } from "styled-components";
import { $Panel, $Row } from "../../.storybook/components";
import { Codicon } from "../codicon";
import { List } from "./List";
import { ListItem } from "./ListItem";

const meta: Meta<typeof List> = {
  title: "Examples/List",
  component: List,
  tags: ["autodocs"],
  parameters: {
    layout: "centered",
  },
};

export default meta;

type Story = StoryObj<typeof meta>;

const $Files = styled(List)`
  width: min(320px, 85vw);
  padding: 4px 0;
`;

export const ProjectFiles: Story = {
  render: () => (
    <$Panel>
      <$Files>
        {["main.bicep", "dev.bicepparam", "prod.bicepparam", "bicepconfig.json"].map((file) => (
          <ListItem key={file}>
            <$Row>
              <Codicon name="file-code" size={16} />
              {file}
            </$Row>
          </ListItem>
        ))}
      </$Files>
    </$Panel>
  ),
};
