// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { ReplayDirection } from "../api";
import type { UndoHistory } from "../undo-history";

import { atom } from "jotai";
import { EMPTY_UNDO_HISTORY, getSourceStepKey, historyDescription, isSourceStep } from "../undo-history";
import { isGraphChangeInProgressAtom } from "./pending-changes";
import { isResourceEditingEnabledAtom } from "./settings";
import { isDraggingNodesAtom } from "./view";

/** The undo and redo stacks. Change them only through the pure functions in `undo-history.ts`. */
export const undoHistoryAtom = atom<UndoHistory>(EMPTY_UNDO_HISTORY);

export const nextUndoStepAtom = atom((get) => get(undoHistoryAtom).undoStack.at(-1) ?? null);

export const nextRedoStepAtom = atom((get) => get(undoHistoryAtom).redoStack.at(-1) ?? null);

export const undoDescriptionAtom = atom((get) => historyDescription(get(nextUndoStepAtom)));
export const redoDescriptionAtom = atom((get) => historyDescription(get(nextRedoStepAtom)));

/**
 * The source steps the host confirmed, with the latest graph update, it can replay exactly — keyed by
 * `getSourceStepKey`. A source step is offered only while it is in here, so a step that was just recorded or
 * replayed waits for the graph update that follows it.
 */
export const replayableSourceStepKeysAtom = atom<ReadonlySet<string>>(new Set<string>());

/**
 * Whether the next step in `direction` can be replayed now. Nothing replays while a graph change or a node
 * drag is in progress: a drag ending after a replay would record a step that clears the redo stack. A step
 * that edits Bicep source also needs resource editing enabled and the host's confirmation, with the latest
 * graph update, that it can replay the step exactly. Layout and module collapse steps always can.
 */
function canReplayAtom(direction: ReplayDirection) {
  return atom((get) => {
    const step = get(direction === "undo" ? nextUndoStepAtom : nextRedoStepAtom);

    return (
      step !== null &&
      !get(isGraphChangeInProgressAtom) &&
      !get(isDraggingNodesAtom) &&
      (!isSourceStep(step) ||
        (get(isResourceEditingEnabledAtom) &&
          get(replayableSourceStepKeysAtom).has(getSourceStepKey({ operationId: step.operationId, direction }))))
    );
  });
}

export const canUndoAtom = canReplayAtom("undo");

export const canRedoAtom = canReplayAtom("redo");
