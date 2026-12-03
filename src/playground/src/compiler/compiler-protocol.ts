// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import type { editor } from "monaco-editor/editor/editor.api";

export type FileWorkspace = Record<string, string>;
export type FileDiagnostic = editor.IMarkerData & { filePath?: string | null };

export type DecompileResult = {
  error: string | null;
  entrypoint: string | null;
  files: Record<string, string> | null;
};

export type ConsoleResult = {
  output: string | null;
  diagnostics: { code: string; level: string; message: string }[];
};

export type CompilerRequest =
  | {
      type: "request";
      requestId: number;
      operation: "resetConsole";
    }
  | {
      type: "request";
      requestId: number;
      operation: "evaluateConsole";
      content: string;
      sessionId: string;
    }
  | {
      type: "initialize";
      frameworkUrl: string;
      quickstartsBaseUrl: string;
      // Carries unframed JSON-RPC messages between Monaco's LSP client and the language server.
      languageServerPort: MessagePort;
    }
  | {
      type: "request";
      requestId: number;
      operation: "loadSample";
      path: string;
      content: string;
    }
  | {
      type: "request";
      requestId: number;
      operation: "decompile";
      content: string;
    };

export type CompilerResult =
  string | ConsoleResult | DecompileResult | FileWorkspace;

export type CompilerResponse =
  | {
      type: "ready";
    }
  | {
      type: "result";
      requestId: number;
      result: CompilerResult;
    }
  | {
      type: "error";
      requestId?: number;
      message: string;
    };
