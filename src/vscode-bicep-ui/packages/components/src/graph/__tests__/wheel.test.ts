// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { WheelInput } from "../wheel";

import { describe, expect, it } from "vitest";
import { createWheelClassifier, TRACKPAD_GESTURE_GAP_MS } from "../wheel";

function wheel(overrides: Partial<WheelInput>): WheelInput {
  return {
    deltaX: 0,
    deltaY: 100,
    deltaMode: 0,
    ctrlKey: false,
    metaKey: false,
    shiftKey: false,
    timeStamp: 10_000,
    wheelDeltaY: -120,
    ...overrides,
  };
}

describe("createWheelClassifier", () => {
  it("Classify_MouseWheelNotch_Zooms", () => {
    expect(createWheelClassifier()(wheel({}))).toBe("zoom");
  });

  it("Classify_MouseWheelNotchUnderPageZoom_Zooms", () => {
    const classify = createWheelClassifier();

    // A notch as Chromium reports it at 110%, 125%, and 83% zoom.
    expect(classify(wheel({ deltaY: 90.9, wheelDeltaY: -109 }))).toBe("zoom");
    expect(classify(wheel({ deltaY: -80, wheelDeltaY: 96 }))).toBe("zoom");
    expect(classify(wheel({ deltaY: 120, wheelDeltaY: -144 }))).toBe("zoom");
  });

  it("Classify_SubNotchVerticalStep_Pans", () => {
    expect(createWheelClassifier()(wheel({ deltaY: 25, wheelDeltaY: -30 }))).toBe("pan");
  });

  it("Classify_VerticalTrackpadSwipe_Pans", () => {
    expect(createWheelClassifier()(wheel({ deltaY: 5, wheelDeltaY: -6 }))).toBe("pan");
  });

  it("Classify_NotchLikeEventDuringTrackpadSwipe_PansUntilTheSwipeEnds", () => {
    const classify = createWheelClassifier();
    classify(wheel({ deltaX: 3, deltaY: 4, wheelDeltaY: -5, timeStamp: 1_000 }));

    expect(classify(wheel({ timeStamp: 1_000 + TRACKPAD_GESTURE_GAP_MS - 1 }))).toBe("pan");
    expect(classify(wheel({ timeStamp: 1_000 + TRACKPAD_GESTURE_GAP_MS }))).toBe("zoom");
  });

  it("Classify_CtrlOrCmd_ZoomsEvenForATrackpad", () => {
    const classify = createWheelClassifier();

    expect(classify(wheel({ ctrlKey: true, deltaX: 2, deltaY: 3, wheelDeltaY: -4 }))).toBe("zoom");
    expect(classify(wheel({ metaKey: true }))).toBe("zoom");
  });

  it("Classify_ShiftOrHorizontalOnlyMouseWheel_Pans", () => {
    const classify = createWheelClassifier();

    expect(classify(wheel({ shiftKey: true }))).toBe("pan");
    expect(classify(wheel({ deltaY: 0, wheelDeltaY: 0, deltaMode: 1, deltaX: 3 }))).toBe("pan");
  });

  it("Classify_LineModeMouseWheel_Zooms", () => {
    expect(createWheelClassifier()(wheel({ deltaMode: 1, deltaY: 3, wheelDeltaY: undefined }))).toBe("zoom");
  });

  it("Classify_SameEventTwice_ReturnsTheFirstAnswer", () => {
    const classify = createWheelClassifier();
    const notch = wheel({ timeStamp: 1_000 });

    expect(classify(notch)).toBe("zoom");
    classify(wheel({ deltaX: 3, wheelDeltaY: -5, timeStamp: 1_001 }));
    expect(classify(notch)).toBe("zoom");
  });
});
