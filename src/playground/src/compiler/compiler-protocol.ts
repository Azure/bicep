// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import { editor, languages } from "monaco-editor/editor/editor.api";

export type FileWorkspace = Record<string, string>;
export type WorkspaceSnapshot = { files: FileWorkspace; entryPoint: string };
export type FileDiagnostic = editor.IMarkerData & { filePath?: string | null };

export type CompileResult = {
  template: string;
  diagnostics: FileDiagnostic[];
  error: string | null;
};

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
    }
  | {
      type: "request";
      requestId: number;
      operation: "compile";
      workspace: WorkspaceSnapshot;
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
    }
  | {
      type: "request";
      requestId: number;
      operation: "getSemanticTokensLegend";
    }
  | {
      type: "request";
      requestId: number;
      operation: "getSemanticTokens";
      workspace: WorkspaceSnapshot;
    };

export type CompilerResult =
  | string
  | ConsoleResult
  | CompileResult
  | DecompileResult
  | FileWorkspace
  | languages.SemanticTokensLegend
  | languages.SemanticTokens;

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
      code?: "requestSuperseded";
      message: string;
    };
