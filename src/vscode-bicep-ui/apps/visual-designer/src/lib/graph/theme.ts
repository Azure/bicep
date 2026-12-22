// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphTheme } from "./types";

import { createContext, useContext } from "react";

export const defaultGraphTheme: GraphTheme = {
  viewport: { background: "white", dotColor: "#d1d5db" },
  edge: { color: "#64748b" },
  marquee: { border: "#2563eb", background: "#2563eb20" },
  grabCursor: { background: "#ffffff80", blur: 4 },
};

export const GraphThemeContext = createContext<GraphTheme | null>(null);

export function useGraphTheme() {
  const theme = useContext(GraphThemeContext);
  if (!theme) throw new Error("Graph requires a graph provider.");
  return theme;
}
