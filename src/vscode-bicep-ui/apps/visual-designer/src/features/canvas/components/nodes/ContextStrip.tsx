// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { BicepNodeData } from "@/core";

import { Codicon } from "@vscode-bicep-ui/components";
import { styled } from "styled-components";

export const CONTEXT_STRIP_HEIGHT = 26;

type Context = NonNullable<BicepNodeData["context"]>;

const $Strip = styled.div`
  position: absolute;
  inset: auto 0 0;
  height: ${CONTEXT_STRIP_HEIGHT}px;
  box-sizing: border-box;
  border-top: 1px solid ${({ theme }) => theme.node.border};
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 0 12px;
  overflow: hidden;
  white-space: nowrap;
  font-size: 12px;
  color: ${({ theme }) => theme.text.primary};
`;

const $Children = styled.span`
  margin-left: auto;
`;

const $Diagnostic = styled.span<{ $error?: boolean }>`
  display: inline-flex;
  align-items: center;
  gap: 4px;
  & > :first-child {
    color: ${({ theme, $error }) => ($error ? theme.error : theme.warning)};
  }
`;

function formatCount(count: number, name: string, plural = `${name}s`) {
  return count ? `${count} ${count === 1 ? name : plural}` : undefined;
}

export function describeContext(context: Context | undefined) {
  if (!context) return undefined;
  return [
    formatCount(context.errorCount, "error"),
    formatCount(context.warningCount, "warning"),
    formatCount(context.childCount, "child", "children"),
  ]
    .filter(Boolean)
    .join(", ");
}

export function ContextStrip({ childCount, errorCount, warningCount }: Context) {
  return (
    <$Strip aria-hidden="true">
      {errorCount > 0 && (
        <$Diagnostic $error>
          <Codicon name="error" size={14} />
          {errorCount}
        </$Diagnostic>
      )}
      {warningCount > 0 && (
        <$Diagnostic>
          <Codicon name="warning" size={14} />
          {warningCount}
        </$Diagnostic>
      )}
      {childCount > 0 && <$Children>{formatCount(childCount, "child", "children")}</$Children>}
    </$Strip>
  );
}
