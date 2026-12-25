// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { KeyboardEvent as ReactKeyboardEvent } from "react";
import type { MenuAction } from "@/ui";

import { useCallback } from "react";
import { css, keyframes, styled } from "styled-components";
import { ARROW_CURSOR, FloatingPanel, IconButton } from "@/ui";

/** Selects the toolbar, so canvas gestures and shortcuts leave presses and keys inside it alone. */
export const NODE_TOOLBAR_SELECTOR = "[data-node-toolbar]";

const fadeIn = keyframes`
  from {
    opacity: 0;
  }
`;

/** Fades in whenever it shows or moves to another node, unless motion is reduced. */
const $Toolbar = styled(FloatingPanel)<{ $animate: boolean }>`
  flex-direction: row;
  animation: ${({ $animate }) =>
    $animate
      ? css`
          ${fadeIn} 120ms ease-out
        `
      : "none"};
`;

/** Disabled with `aria-disabled` rather than `disabled`, so its tooltip still says why. */
const $ActionButton = styled(IconButton)<{ $isError: boolean }>`
  color: ${({ $isError, theme }) => ($isError ? theme.error : theme.iconButton.color)};

  &[aria-disabled="true"] {
    cursor: ${ARROW_CURSOR};
    background-color: transparent;
    transform: none;
  }

  &[aria-busy="true"] {
    cursor: progress;
  }

  &[aria-disabled="true"]:not([aria-busy="true"]) > * {
    opacity: 0.45;
  }
`;

export type NodeAction = MenuAction & {
  toolbarLabel?: string;
  expanded?: boolean;
  error?: boolean;
  busy?: boolean;
};

type NodeToolbarProps = {
  name: string;
  actions: readonly NodeAction[];
  reduceMotion?: boolean;
  canvas: HTMLElement;
  /** Shown because the pointer rests on the node rather than because it is selected. */
  isTransient?: boolean;
};

export function NodeToolbar({ name, actions, canvas, isTransient = false, reduceMotion = false }: NodeToolbarProps) {
  const handleKeyDown = useCallback(
    (event: ReactKeyboardEvent<HTMLDivElement>) => {
      const buttons = [...event.currentTarget.querySelectorAll<HTMLButtonElement>("button")];
      const index = buttons.findIndex((button) => button === document.activeElement);
      const focusAt = (next: number) => buttons[(next + buttons.length) % buttons.length]?.focus();

      switch (event.key) {
        case "ArrowRight":
          focusAt(index + 1);
          break;
        case "ArrowLeft":
          focusAt(index - 1);
          break;
        case "Home":
          focusAt(0);
          break;
        case "End":
          focusAt(buttons.length - 1);
          break;
        case "Escape":
          canvas.focus({ preventScroll: true });
          break;
        default:
          return;
      }

      event.preventDefault();
      event.stopPropagation();
    },
    [canvas],
  );

  return (
    <$Toolbar
      role="toolbar"
      aria-label={`Actions for ${name}`}
      aria-orientation="horizontal"
      data-export-exclude=""
      data-node-toolbar=""
      data-transient={isTransient}
      $animate={!reduceMotion}
      onKeyDown={handleKeyDown}
    >
      {actions.map((action) => (
        <$ActionButton
          key={action.id}
          type="button"
          title={action.title ?? action.label}
          aria-label={action.toolbarLabel ?? action.label}
          aria-expanded={action.expanded}
          aria-busy={action.busy}
          aria-disabled={action.disabled === true}
          $isError={action.error === true}
          onClick={action.disabled ? undefined : action.run}
        >
          {action.icon}
        </$ActionButton>
      ))}
    </$Toolbar>
  );
}
