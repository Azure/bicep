// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Meta, StoryObj } from "@storybook/react-vite";
import type { PropsWithChildren } from "react";

import { styled } from "styled-components";
import { $Panel, $Row } from "../../.storybook/components";
import { Codicon } from "../codicon";
import { Accordion } from "./Accordion";
import { AccordionItem } from "./AccordionItem";
import { AccordionItemCollapse } from "./AccordionItemCollapse";
import { AccordionItemContent } from "./AccordionItemContent";
import { useAccordionItem } from "./useAccordionItem";

const meta: Meta<typeof Accordion> = {
  title: "Examples/Accordion",
  component: Accordion,
  tags: ["autodocs"],
  parameters: {
    layout: "padded",
  },
};

export default meta;

type Story = StoryObj<typeof meta>;

const $Sections = styled($Panel)`
  max-width: 420px;
  margin: 16px auto;
  overflow: hidden;
`;

const $Description = styled.p`
  margin: 8px 16px 16px 36px;
  color: var(--muted);
`;

const $HeaderContent = styled($Row)<{ $active: boolean }>`
  font-weight: 600;
  background: ${({ $active }) => ($active ? "var(--selected)" : "transparent")};

  &:hover {
    background-color: var(--subtle);
  }
`;

function HeaderContent({ children }: PropsWithChildren) {
  const { active } = useAccordionItem();

  return (
    <$HeaderContent $active={active}>
      <Codicon name={active ? "chevron-down" : "chevron-right"} size={16} />
      {children}
    </$HeaderContent>
  );
}

const steps = [
  ["Build", "Compile the Bicep file into an ARM template and report any errors."],
  ["Test", "Preview which resources the deployment would create, update, or delete."],
  ["Publish", "Publish the validated module to the shared registry."],
];

export const Pipeline: Story = {
  render: () => (
    <$Sections>
      <Accordion defaultValue={["Build"]}>
        {steps.map(([name, description]) => (
          <AccordionItem key={name} itemId={name}>
            <AccordionItemCollapse>
              <HeaderContent>{name}</HeaderContent>
            </AccordionItemCollapse>
            <AccordionItemContent>
              <$Description>{description}</$Description>
            </AccordionItemContent>
          </AccordionItem>
        ))}
      </Accordion>
    </$Sections>
  ),
};
