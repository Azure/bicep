// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Point } from "@vscode-bicep-ui/math";
import type { KeyboardEvent, ReactElement } from "react";

import { useCallback, useEffect, useLayoutEffect, useRef } from "react";
import { styled } from "styled-components";
import { ARROW_CURSOR } from "../cursors";
import { FloatingPanel } from "./FloatingPanel";
import { IconButton } from "./IconButton";

export type MenuAction = {
  id: string;
  label: string;
  icon: ReactElement;
  title?: string;
  disabled?: boolean;
  run: () => void;
};

export type ContextMenuAnchor = {
  container: HTMLElement;
  clientPoint: Point;
  onClose: () => void;
};

type ContextMenuProps = ContextMenuAnchor & {
  label: string;
  actions: readonly MenuAction[];
};

// Percentages in a translate refer to the menu's own size, including long action labels.
function clampOffset(offset: number, available: number) {
  return `clamp(4px, ${offset}px, calc(${available - 4}px - 100%))`;
}

const $Menu = styled(FloatingPanel).attrs<{ $point: Point; $bounds: DOMRect }>(({ $point, $bounds }) => {
  const x = clampOffset($point.x - $bounds.left, $bounds.width);
  const y = clampOffset($point.y - $bounds.top, $bounds.height);
  return { style: { transform: `translate(${x}, ${y})` } };
})`
  position: absolute;
  z-index: 301;
  inset: 0 auto auto 0;
  box-sizing: border-box;
  width: max-content;
  min-width: min(156px, 100% - 8px);
  max-width: calc(100% - 8px);
  max-height: calc(100% - 8px);
  overflow: auto;
  > * {
    flex-shrink: 0;
  }
`;

const $MenuItem = styled(IconButton)`
  width: auto;
  justify-content: flex-start;
  padding: 0 8px;
  gap: 6px;
  white-space: nowrap;
  font: inherit;
  font-size: 12px;
  > span {
    overflow: hidden;
    text-overflow: ellipsis;
  }

  &[aria-disabled="true"] {
    opacity: 0.45;
    cursor: ${ARROW_CURSOR};
    background-color: transparent;
    transform: none;
  }
`;

function MenuItem({ action, onDismiss }: { action: MenuAction; onDismiss: () => void }) {
  const handleClick = useCallback(() => {
    if (action.disabled) return;
    onDismiss();
    action.run();
  }, [action, onDismiss]);

  return (
    <$MenuItem
      type="button"
      role="menuitem"
      title={action.title ?? action.label}
      aria-label={action.label}
      aria-disabled={action.disabled}
      onClick={handleClick}
    >
      {action.icon}
      <span>{action.label}</span>
    </$MenuItem>
  );
}

export function ContextMenu({ label, actions, container, clientPoint, onClose }: ContextMenuProps) {
  const menuRef = useRef<HTMLDivElement>(null);
  const dismiss = useCallback(() => {
    onClose();
    container.focus({ preventScroll: true });
  }, [container, onClose]);

  useLayoutEffect(() => {
    menuRef.current?.querySelector<HTMLButtonElement>('[role="menuitem"]')?.focus({ preventScroll: true });
  }, [clientPoint]);

  useEffect(() => {
    const closeOutside = (event: Event) => {
      if (event.target instanceof Node && !menuRef.current?.contains(event.target)) onClose();
    };
    document.addEventListener("pointerdown", closeOutside);
    container.addEventListener("wheel", closeOutside, { passive: true });
    window.addEventListener("resize", onClose);
    window.addEventListener("blur", onClose);
    return () => {
      document.removeEventListener("pointerdown", closeOutside);
      container.removeEventListener("wheel", closeOutside);
      window.removeEventListener("resize", onClose);
      window.removeEventListener("blur", onClose);
    };
  }, [container, onClose]);

  const handleKeyDown = useCallback(
    (event: KeyboardEvent<HTMLDivElement>) => {
      const items = [...event.currentTarget.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')];
      const index = items.findIndex((item) => item === document.activeElement);
      switch (event.key) {
        case "ArrowDown":
          items[(index + 1) % items.length]?.focus();
          break;
        case "ArrowUp":
          items[(index + items.length - 1) % items.length]?.focus();
          break;
        case "Home":
          items[0]?.focus();
          break;
        case "End":
          items.at(-1)?.focus();
          break;
        case "Escape":
          dismiss();
          break;
        case "Tab":
          dismiss();
          return;
        default:
          return;
      }
      event.preventDefault();
      event.stopPropagation();
    },
    [dismiss],
  );

  return (
    <$Menu
      ref={menuRef}
      role="menu"
      data-export-exclude=""
      aria-label={label}
      $point={clientPoint}
      $bounds={container.getBoundingClientRect()}
      onKeyDown={handleKeyDown}
    >
      {actions.map((action) => (
        <MenuItem key={action.id} action={action} onDismiss={dismiss} />
      ))}
    </$Menu>
  );
}
