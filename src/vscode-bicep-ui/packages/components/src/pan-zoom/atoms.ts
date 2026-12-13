// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Getter } from "jotai/vanilla";

import { atom } from "jotai";
import { createIsolation } from "jotai-scope";

const isolation = createIsolation();

// Workaround for "error TS4023: Exported variable 'Provider' has or is using name 'PrdStore' from external module "/bicep/src/vscode-bicep-ui/node_modules/jotai/esm/vanilla/store" but cannot be named".
export const Provider = isolation.Provider as ReturnType<typeof createIsolation>["Provider"];

export const { useAtom, useAtomValue, useSetAtom, useStore } = isolation;

export const panZoomTransformAtom = atom({ x: 0, y: 0, scale: 1 });

export const panZoomDimensionsAtom = atom({ height: 0, width: 0 });

type PanZoomController = {
  zoomIn: (scaleFactor?: number) => void;
  zoomOut: (scaleFactor?: number) => void;
  reset: () => void;
  /** Moves the camera, animating unless `animate` is false. */
  transform: (x: number, y: number, scale: number, animate?: boolean) => void;
};

export const panZoomControlAtom = atom<PanZoomController | null>(null);

/**
 * Counts the camera commands issued through the controller: zoom in, zoom out, reset, and transform. An animated
 * command changes the transform only from its first frame, so this tells, at once, that one has started.
 */
export const panZoomCommandRevisionAtom = atom(0);

function getPanZoomController(get: Getter): PanZoomController {
  const controller = get(panZoomControlAtom);
  if (controller === null) {
    throw new Error("The pan-zoom controller is not mounted.");
  }
  return controller;
}

function bumpRevision(revision: number): number {
  return revision + 1;
}

export const zoomInAtom = atom(null, (get, set, scaleFactor?: number) => {
  getPanZoomController(get).zoomIn(scaleFactor);
  set(panZoomCommandRevisionAtom, bumpRevision);
});
export const zoomOutAtom = atom(null, (get, set, scaleFactor?: number) => {
  getPanZoomController(get).zoomOut(scaleFactor);
  set(panZoomCommandRevisionAtom, bumpRevision);
});
export const resetPanZoomAtom = atom(null, (get, set) => {
  getPanZoomController(get).reset();
  set(panZoomCommandRevisionAtom, bumpRevision);
});
export const transformPanZoomAtom = atom(null, (get, set, x: number, y: number, scale: number, animate?: boolean) => {
  getPanZoomController(get).transform(x, y, scale, animate);
  set(panZoomCommandRevisionAtom, bumpRevision);
});
