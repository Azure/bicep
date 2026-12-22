// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { PropsWithChildren } from "react";

import { PanZoomProvider } from "@vscode-bicep-ui/components";
import { createStore } from "jotai";
import { useState } from "react";
import { GraphStoreContext } from "../context/graph-store";

/** Only needed when siblings of Graph share its camera or use graph hooks. */
export function GraphProvider({ children }: PropsWithChildren) {
  const [store] = useState(createStore);
  return (
    <GraphStoreContext.Provider value={store}>
      <PanZoomProvider>{children}</PanZoomProvider>
    </GraphStoreContext.Provider>
  );
}
