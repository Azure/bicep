// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { BicepNodeData } from "@/core";

import { Codicon } from "@vscode-bicep-ui/components";
import { styled } from "styled-components";

type Context = NonNullable<BicepNodeData["context"]>;

const $Strip = styled.div`
  flex: none;
  min-height: 26px;
  contain: inline-size;
  box-sizing: border-box;
  border-top: 1px solid ${({ theme }) => theme.node.border};
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 0 var(--strip-inset, 12px);
  overflow: hidden;
  white-space: nowrap;
  font-size: 12px;
  color: ${({ theme }) => theme.text.primary};
`;

const $Indicator = styled.span`
  display: inline-flex;
  align-items: center;
  gap: 4px;
`;

const $Children = styled($Indicator)`
  margin-left: auto;
  color: ${({ theme }) => theme.text.secondary};
`;

const $Diagnostic = styled($Indicator)<{ $error?: boolean }>`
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
    <$Strip aria-hidden="true" data-testid="context-strip">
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
      {childCount > 0 && (
        <$Children title={formatCount(childCount, "child", "children")}>
          <Codicon name="layers" size={14} />
          {childCount}
        </$Children>
      )}
    </$Strip>
  );
}
