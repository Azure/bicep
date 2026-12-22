// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { createGlobalStyle } from "styled-components";

export const GlobalStyles = createGlobalStyle`
  :root {
    color-scheme: light;
    --canvas: light-dark(#f7f8fa, #181818);
    --surface: light-dark(#ffffff, #252526);
    --subtle: light-dark(#edf0f3, #303031);
    --border: light-dark(#c8cdd3, #505054);
    --text: light-dark(#24292f, #e5e5e5);
    --muted: light-dark(#535f6b, #bcbcbc);
    --accent: light-dark(#0069b9, #63b3ff);
    --selected: light-dark(#e3f1ff, #163c5c);
  }

  :root[data-theme="dark"] {
    color-scheme: dark;
  }

  body, .docs-story {
    background: var(--canvas);
    color: var(--text);
    font: 13px/1.5 "Segoe UI", system-ui, sans-serif;
  }

  :is(#storybook-root, .docs-story) :focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: -2px;
  }
`;
