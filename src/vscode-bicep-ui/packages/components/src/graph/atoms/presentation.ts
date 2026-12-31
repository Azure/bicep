// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { atom } from "jotai";

export const selectedIdsAtom = atom<ReadonlySet<string>>(new Set<string>());
export const intrinsicSizeRevisionAtom = atom(0);
export const gestureInProgressAtom = atom(false);
export const viewportElementAtom = atom<HTMLElement | null>(null);
