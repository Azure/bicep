// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

/** What a wheel event over the canvas does. */
export type WheelAction = "zoom" | "pan";

/** The parts of a wheel event the classifier reads. */
export type WheelInput = Pick<
  WheelEvent,
  "deltaX" | "deltaY" | "deltaMode" | "ctrlKey" | "metaKey" | "shiftKey" | "timeStamp"
> & {
  /** Non-standard, but reported by Chromium and WebKit: 120 per mouse wheel notch at 100% zoom. */
  wheelDeltaY?: number;
};

const DOM_DELTA_PIXEL = 0;
const MOUSE_WHEEL_NOTCH = 120;
/** The highest page zoom, such as VS Code's window zoom, at which a mouse wheel still zooms. */
const MAX_PAGE_ZOOM = 2.5;
/**
 * The smallest `wheelDeltaY` of a mouse wheel notch. Chromium divides a notch by the page zoom and rounds
 * it, so it is not always a multiple of 120: 109 at 110%, 96 at 125%, 144 at 83%.
 */
const MIN_MOUSE_WHEEL_NOTCH = MOUSE_WHEEL_NOTCH / MAX_PAGE_ZOOM;

/** Wheel events this soon after a trackpad-like one belong to the same swipe, or to its momentum. */
export const TRACKPAD_GESTURE_GAP_MS = 500;

function looksLikeTrackpad(event: WheelInput) {
  if (event.deltaMode !== DOM_DELTA_PIXEL) {
    return false;
  }

  // A trackpad scrolls in both axes and starts a swipe in fine steps; a mouse wheel turns a notch at a time.
  return event.deltaX !== 0 || !event.wheelDeltaY || Math.abs(event.wheelDeltaY) < MIN_MOUSE_WHEEL_NOTCH;
}

/**
 * Creates a classifier deciding what each wheel event over the canvas does: Ctrl/Cmd+wheel, which is
 * also how a trackpad pinch arrives, and a mouse wheel zoom; a trackpad swipe and Shift+wheel pan.
 * Browsers do not report the device, so a mouse wheel is recognized by its notch-sized steps, and once a
 * trackpad swipe is seen, the rest of it pans even where a single event would look like a notch.
 *
 * The result is cached per event, so the handlers that see the same event agree.
 */
export function createWheelClassifier(): (event: WheelInput) => WheelAction {
  const actions = new WeakMap<WheelInput, WheelAction>();
  let lastTrackpadTime = -Infinity;

  const classify = (event: WheelInput): WheelAction => {
    if (event.ctrlKey || event.metaKey) {
      return "zoom";
    }

    if (looksLikeTrackpad(event)) {
      lastTrackpadTime = event.timeStamp;
      return "pan";
    }

    if (event.shiftKey || event.deltaY === 0 || event.timeStamp - lastTrackpadTime < TRACKPAD_GESTURE_GAP_MS) {
      return "pan";
    }

    return "zoom";
  };

  return (event) => {
    let action = actions.get(event);
    if (action === undefined) {
      action = classify(event);
      actions.set(event, action);
    }

    return action;
  };
}
