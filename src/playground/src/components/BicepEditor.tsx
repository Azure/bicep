// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import { editor, MarkerSeverity } from "monaco-editor/editor/editor.api";
import { forwardRef, useCallback, useEffect, useRef, useState } from "react";
import { DotnetInterop } from "../compiler/compiler-client";
import type {
  FileDiagnostic,
  FileWorkspace,
} from "../compiler/compiler-protocol";
import { CodeEditor, CodeEditorHandle } from "./CodeEditor";

const compilationDebounceMs = 200;

export type CompilationStatus = "pending" | "compiling" | "upToDate" | "failed";

interface Props {
  interop: DotnetInterop;
  files: FileWorkspace;
  activeFile: string;
  entryPoint: string;
  contentRevision: number;
  onBicepChange: (path: string, bicepContent: string) => void;
  onJsonChange: (jsonContent: string) => void;
  onDiagnosticsChange: (diagnostics: FileDiagnostic[]) => void;
  onCompilationError: (message: string | undefined) => void;
  onCompilationStatusChange: (status: CompilationStatus) => void;
  onCompilationDurationChange: (durationMs: number | undefined) => void;
}

const editorOptions: editor.IStandaloneEditorConstructionOptions = {
  ariaLabel: "Bicep editor",
  language: "bicep",
  scrollBeyondLastLine: false,
  automaticLayout: true,
  minimap: {
    enabled: false,
  },
  insertSpaces: true,
  tabSize: 2,
  suggestSelection: "first",
  suggest: {
    snippetsPreventQuickSuggestions: false,
    showWords: false,
  },
  "semanticHighlighting.enabled": true,
};

export const BicepEditor = forwardRef<CodeEditorHandle, Props>((props, ref) => {
  const {
    interop,
    files,
    activeFile,
    entryPoint,
    contentRevision,
    onBicepChange,
    onDiagnosticsChange,
    onCompilationError,
    onCompilationStatusChange,
    onCompilationDurationChange,
  } = props;
  const [activeModel, setActiveModel] = useState<editor.ITextModel>();
  const callbacksRef = useRef(props);
  callbacksRef.current = props;

  const handleContentChange = useCallback(
    (model: editor.ITextModel, content: string) => {
      setActiveModel(model);
      onBicepChange(activeFile, content);
    },
    [activeFile, onBicepChange],
  );

  useEffect(() => {
    const model = activeModel;
    if (!model || model.isDisposed() || model.uri.path !== `/${activeFile}`) {
      return;
    }
    onDiagnosticsChange([]);
    onCompilationError(undefined);
    onCompilationDurationChange(undefined);
    onCompilationStatusChange("pending");
    let cancelled = false;
    const modelVersion = model.getVersionId();
    const isStale = () =>
      cancelled ||
      files !== callbacksRef.current.files ||
      activeFile !== callbacksRef.current.activeFile ||
      entryPoint !== callbacksRef.current.entryPoint ||
      contentRevision !== callbacksRef.current.contentRevision ||
      model.isDisposed() ||
      model.getVersionId() !== modelVersion;

    const timeout = window.setTimeout(async () => {
      const startedAt = performance.now();
      onCompilationStatusChange("compiling");

      try {
        const { template, diagnostics, error } =
          await interop.compileAndEmitDiagnostics({ files, entryPoint });

        if (isStale()) {
          return;
        }

        editor.setModelMarkers(
          model,
          "bicep",
          diagnostics.filter(
            (diagnostic) =>
              diagnostic.filePath === activeFile ||
              (!diagnostic.filePath && activeFile === entryPoint),
          ),
        );
        callbacksRef.current.onDiagnosticsChange(diagnostics);
        callbacksRef.current.onCompilationDurationChange(
          performance.now() - startedAt,
        );

        if (
          error ||
          diagnostics.some(
            (diagnostic) => diagnostic.severity === MarkerSeverity.Error,
          )
        ) {
          callbacksRef.current.onCompilationError(error ?? undefined);
          callbacksRef.current.onCompilationStatusChange("failed");
          return;
        }

        callbacksRef.current.onCompilationError(undefined);
        callbacksRef.current.onJsonChange(template);
        callbacksRef.current.onCompilationStatusChange("upToDate");
      } catch (error) {
        if (isStale()) {
          return;
        }

        editor.setModelMarkers(model, "bicep", []);
        callbacksRef.current.onDiagnosticsChange([]);
        callbacksRef.current.onCompilationDurationChange(
          performance.now() - startedAt,
        );
        callbacksRef.current.onCompilationError(
          error instanceof Error ? error.message : "Bicep compilation failed.",
        );
        callbacksRef.current.onCompilationStatusChange("failed");
      }
    }, compilationDebounceMs);
    return () => {
      cancelled = true;
      window.clearTimeout(timeout);
    };
  }, [interop, activeModel, activeFile, entryPoint, files, contentRevision]);

  return (
    <CodeEditor
      ref={ref}
      options={{
        ...editorOptions,
        language: activeFile.endsWith(".bicep")
          ? "bicep"
          : activeFile.endsWith(".json")
            ? "json"
            : "plaintext",
      }}
      initialContent={files[activeFile]}
      modelKey={activeFile}
      modelKeys={Object.keys(files)}
      contentRevision={contentRevision}
      onContentChange={handleContentChange}
    />
  );
});
