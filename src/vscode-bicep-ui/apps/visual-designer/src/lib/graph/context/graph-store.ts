// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Atom, createStore } from "jotai";

import { useAtomValue as useJotaiValue } from "jotai";
import { createContext, useContext } from "react";

// Keep the application's Jotai provider visible to custom node content.
export const GraphStoreContext = createContext<ReturnType<typeof createStore> | null>(null);

export function useGraphStore() {
  const store = useContext(GraphStoreContext);
  if (!store) throw new Error("Graph requires a graph provider.");
  return store;
}

export function useGraphValue<T>(atom: Atom<T>) {
  return useJotaiValue(atom, { store: useGraphStore() });
}
