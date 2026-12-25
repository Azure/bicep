// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { createStore } from "jotai";
import { describe, expect, it } from "vitest";
import { canRedoAtom, canUndoAtom, isDraggingNodesAtom, undoHistoryAtom } from "../atoms";
import { recordLayoutChange, recordStep } from "../undo-history";

describe("canUndoAtom and canRedoAtom", () => {
  it("wait for node drags to end", () => {
    const store = createStore();
    store.set(undoHistoryAtom, (history) =>
      recordLayoutChange(history, {
        cause: "drag",
        nodeId: "a",
        draggedNodeCount: 1,
        before: new Map([["a", { x: 0, y: 0 }]]),
        after: new Map([["a", { x: 10, y: 0 }]]),
      }),
    );
    expect(store.get(canUndoAtom)).toBe(true);

    store.set(isDraggingNodesAtom, true);
    expect(store.get(canUndoAtom)).toBe(false);
    expect(store.get(canRedoAtom)).toBe(false);

    store.set(isDraggingNodesAtom, false);
    expect(store.get(canUndoAtom)).toBe(true);
  });

  it("allow a module collapse to be undone without host confirmation, unlike a source edit", () => {
    const store = createStore();
    store.set(undoHistoryAtom, (history) =>
      recordStep(history, { kind: "moduleCollapse", moduleId: "module", collapsed: true }),
    );

    expect(store.get(canUndoAtom)).toBe(true);
  });
});
