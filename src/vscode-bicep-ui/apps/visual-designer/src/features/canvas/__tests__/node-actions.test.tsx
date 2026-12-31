// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

// @vitest-environment happy-dom

import { act } from "react";
import { createRoot } from "react-dom/client";
import { ThemeProvider } from "styled-components";
import { expect, it, vi } from "vitest";
import { ContextMenu } from "@/ui";
import { darkTheme } from "@/ui/theme/themes";
import { NodeToolbar } from "../components/NodeToolbar";

it("offers only the supplied action and runs it for each surface's own target", async () => {
  vi.stubGlobal("IS_REACT_ACT_ENVIRONMENT", true);
  const canvas = document.createElement("div");
  document.body.append(canvas);
  const root = createRoot(canvas);
  const center = vi.fn();
  const actions = (id: string) => [{ id: "center", label: "Center on Node", icon: <span />, run: () => center(id) }];
  try {
    await act(() =>
      root.render(
        <ThemeProvider theme={darkTheme}>
          <NodeToolbar canvas={canvas} name="vm" actions={actions("vm")} />
          <ContextMenu
            container={canvas}
            label="Actions for logs"
            actions={actions("logs")}
            clientPoint={{ x: 0, y: 0 }}
            onClose={vi.fn()}
          />
        </ThemeProvider>,
      ),
    );
    for (const role of ["toolbar", "menu"]) {
      const buttons = canvas.querySelectorAll<HTMLButtonElement>(`[role="${role}"] button`);
      expect(buttons).toHaveLength(1);
      expect(buttons[0]?.getAttribute("aria-label")).toBe("Center on Node");
      buttons[0]?.click();
    }
    expect(center.mock.calls).toEqual([["vm"], ["logs"]]);
  } finally {
    await act(() => root.unmount());
    canvas.remove();
    vi.unstubAllGlobals();
  }
});
