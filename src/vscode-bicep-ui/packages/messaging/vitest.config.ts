// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { coverageConfigDefaults, defineConfig } from "vitest/config";

export default defineConfig({
  test: {
    watch: false,
    globals: true,
    restoreMocks: true,
    environment: "happy-dom",
    coverage: {
      enabled: true,
      exclude: ["src/index.ts", ...coverageConfigDefaults.exclude],
    },
    setupFiles: ["src/__tests__/setupGlobals.ts"],
    onConsoleLog: (log) => {
      return !log.includes("Consider adding an error boundary to your tree to customize error handling behavior.");
    },
  },
});
