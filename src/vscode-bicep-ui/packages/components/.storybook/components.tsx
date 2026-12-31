// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { styled } from "styled-components";

export const $Panel = styled.div`
  background: var(--surface);
  color: var(--text);
  border: 1px solid var(--border);
  border-radius: 4px;
`;

export const $Row = styled.div`
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 8px 12px;
`;

export const $Button = styled.button`
  padding: 4px 12px;
  border: 1px solid var(--border);
  border-radius: 4px;
  font: inherit;
  color: var(--text);
  background: var(--surface);
  cursor: pointer;

  &:hover {
    background: var(--subtle);
  }
`;

export const $Label = styled.label`
  display: flex;
  align-items: center;
  gap: 4px;
  color: var(--muted);
`;

export const $Input = styled.input`
  width: 64px;
  padding: 4px 8px;
  border: 1px solid var(--border);
  border-radius: 4px;
  font: inherit;
  color: var(--text);
  background: var(--canvas);
`;

export const $Canvases = styled.div`
  display: grid;
  height: 100dvh;
  grid-auto-flow: column;
  grid-auto-columns: minmax(0, 1fr);
  gap: 1px;
  background: var(--border);

  @media (max-width: 640px) {
    grid-auto-flow: row;
    grid-auto-rows: minmax(0, 1fr);
  }
`;
