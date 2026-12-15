import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  base: "./",
  resolve: {
    alias: {
      // Monaco's package-root entry point exports its LSP client alongside every language, so import the
      // client directly to keep unused languages out of the bundle.
      "monaco-editor/lsp": fileURLToPath(
        new URL(
          "./node_modules/monaco-editor/esm/external/monaco-lsp-client/out/index.js",
          import.meta.url,
        ),
      ),
    },
  },
});
