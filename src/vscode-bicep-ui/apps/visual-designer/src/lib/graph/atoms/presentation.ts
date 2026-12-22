// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { atom } from "jotai";

export interface Padding {
  top: number;
  right: number;
  bottom: number;
  left: number;
}

export const defaultPadding: Padding = { top: 40, right: 40, bottom: 40, left: 40 };
export const nodePaddingAtom = atom(defaultPadding);
export const selectedIdsAtom = atom<ReadonlySet<string>>(new Set<string>());
export const intrinsicSizeRevisionAtom = atom(0);
export const gestureInProgressAtom = atom(false);
export const viewportElementAtom = atom<HTMLElement | null>(null);
