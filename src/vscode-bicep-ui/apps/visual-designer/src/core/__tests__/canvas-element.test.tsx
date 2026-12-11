// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

// @vitest-environment happy-dom

import type { Root } from "react-dom/client";

import { createStore, Provider, useAtomValue, useSetAtom } from "jotai";
import { act } from "react";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { canvasElementAtom } from "../atoms/canvas";

let root: Root | undefined;

function Reader({ testId }: { testId: string }) {
  const canvas = useAtomValue(canvasElementAtom);
  return <span data-testid={testId}>{canvas ? "canvas" : "none"}</span>;
}

/** Sets the atom from a ref callback, as `Canvas` does, with readers mounting in the same commit. */
function CanvasLike() {
  const setCanvasElement = useSetAtom(canvasElementAtom);
  return (
    <div ref={setCanvasElement}>
      <Reader testId="child" />
    </div>
  );
}

beforeEach(() => {
  vi.stubGlobal("IS_REACT_ACT_ENVIRONMENT", true);
});

afterEach(async () => {
  await act(() => root?.unmount());
  root = undefined;
  document.body.replaceChildren();
  vi.unstubAllGlobals();
});

describe("canvasElementAtom", () => {
  // Without StrictMode, as in production: its remount of effects in development hides a missed update.
  it("reaches readers that mount in the same commit as the canvas", async () => {
    const container = document.createElement("div");
    document.body.append(container);
    root = createRoot(container);

    await act(() =>
      root?.render(
        <Provider store={createStore()}>
          <CanvasLike />
          <Reader testId="sibling" />
        </Provider>,
      ),
    );

    expect(container.querySelector('[data-testid="child"]')?.textContent).toBe("canvas");
    expect(container.querySelector('[data-testid="sibling"]')?.textContent).toBe("canvas");
  });
});
