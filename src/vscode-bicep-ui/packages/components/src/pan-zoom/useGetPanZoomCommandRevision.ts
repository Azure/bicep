// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { useCallback } from "react";
import { panZoomCommandRevisionAtom, useStore } from "./atoms";

/**
 * A hook that returns a function to get how many camera commands have been issued. A camera animation compares it
 * before each frame to yield to any command issued since, even one whose own animation has not moved the camera yet.
 * @returns The function to get the camera command revision.
 */
export function useGetPanZoomCommandRevision() {
  const store = useStore();

  return useCallback(() => store.get(panZoomCommandRevisionAtom), [store]);
}
