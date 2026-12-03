// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import { editor, MarkerSeverity, Uri } from "monaco-editor/editor/editor.api";
import {
  forwardRef,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import type {
  FileDiagnostic,
  FileWorkspace,
} from "../compiler/compiler-protocol";
import {
  getLanguageId,
  getWorkspacePath,
  getWorkspaceUri,
} from "../editor/bicep-language";
import type { LanguageServerConnection } from "../language-server/language-server-connection";
import type { Diagnostic } from "../language-server/language-server-protocol";
import { CodeEditor, CodeEditorHandle } from "./CodeEditor";

const compilationDebounceMs = 200;

export type CompilationStatus = "pending" | "compiling" | "upToDate" | "failed";

interface Props {
  languageServer: LanguageServerConnection;
  files: FileWorkspace;
  activeFile: string;
  entryPoint: string;
  contentRevision: number;
  onFileChange: (path: string, content: string) => void;
  onJsonChange: (jsonContent: string) => void;
  onDiagnosticsChange: (diagnostics: FileDiagnostic[]) => void;
  onCompilationError: (message: string | undefined) => void;
  onCompilationStatusChange: (status: CompilationStatus) => void;
  onCompilationDurationChange: (durationMs: number | undefined) => void;
}

const editorOptions: editor.IStandaloneEditorConstructionOptions = {
  ariaLabel: "Bicep editor",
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
    languageServer,
    files,
    activeFile,
    entryPoint,
    contentRevision,
    onCompilationError,
    onCompilationStatusChange,
    onCompilationDurationChange,
  } = props;
  const models = useWorkspaceModels(
    languageServer,
    files,
    contentRevision,
    props.onFileChange,
  );
  const callbacksRef = useRef(props);
  callbacksRef.current = props;

  useEffect(() => {
    const subscription = languageServer.onDiagnostics((diagnostics) =>
      callbacksRef.current.onDiagnosticsChange(toFileDiagnostics(diagnostics)),
    );

    return () => subscription.dispose();
  }, [languageServer]);

  useEffect(() => {
    onCompilationError(undefined);
    onCompilationDurationChange(undefined);
    onCompilationStatusChange("pending");
    let cancelled = false;

    const timeout = window.setTimeout(async () => {
      const startedAt = performance.now();
      onCompilationStatusChange("compiling");

      try {
        const { templateJson } = await languageServer.getDeploymentData(
          getWorkspaceUri(entryPoint).toString(),
        );
        if (cancelled) {
          return;
        }

        callbacksRef.current.onCompilationDurationChange(
          performance.now() - startedAt,
        );
        if (!templateJson) {
          // The language server reports the reasons as diagnostics.
          callbacksRef.current.onCompilationStatusChange("failed");
          return;
        }

        callbacksRef.current.onJsonChange(templateJson);
        callbacksRef.current.onCompilationStatusChange("upToDate");
      } catch (error) {
        if (cancelled) {
          return;
        }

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
    // Recompile whenever any workspace file changes, since the entry point may reference it.
  }, [languageServer, entryPoint, files, contentRevision]);

  return (
    <CodeEditor
      ref={ref}
      options={editorOptions}
      initialContent=""
      model={models.get(activeFile)}
    />
  );
});

/**
 * Keeps one Monaco model per workspace file. Monaco's LSP client opens each model on the language
 * server, so files that reference each other are analyzed together, and edits made by language
 * features (such as rename) in inactive files are reported through `onFileChange`.
 */
function useWorkspaceModels(
  languageServer: LanguageServerConnection,
  files: FileWorkspace,
  contentRevision: number,
  onFileChange: (path: string, content: string) => void,
) {
  const modelsRef = useRef(new Map<string, editor.ITextModel>());
  const revisionRef = useRef<number>(undefined);
  const syncedFilesRef = useRef<FileWorkspace>(undefined);
  const onFileChangeRef = useRef(onFileChange);
  onFileChangeRef.current = onFileChange;
  const [models, setModels] = useState<ReadonlyMap<string, editor.ITextModel>>(
    () => new Map(),
  );

  useLayoutEffect(() => {
    const currentModels = modelsRef.current;
    const reset = revisionRef.current !== contentRevision;
    revisionRef.current = contentRevision;

    let changed = false;
    for (const [path, model] of currentModels) {
      if (reset || !(path in files)) {
        model.dispose();
        currentModels.delete(path);
        changed = true;
      }
    }

    // Close removed documents before mirroring their deletion, because the language server ignores
    // file system changes to open documents. Mirror the remaining workspace before opening new models
    // so that references between files resolve on the first compilation. Bicep documents are
    // synchronized through their models, so only additions, removals, and other files' content changes
    // need to be mirrored again.
    if (reset || hasMirroredChanges(syncedFilesRef.current, files)) {
      languageServer.setWorkspaceFiles(files);
      syncedFilesRef.current = files;
    }

    for (const [path, content] of Object.entries(files)) {
      const model = currentModels.get(path);
      if (model) {
        if (model.getValue() !== content) {
          model.setValue(content);
        }
        continue;
      }

      const newModel = editor.createModel(
        content,
        getLanguageId(path),
        getWorkspaceUri(path),
      );
      newModel.onDidChangeContent(() =>
        onFileChangeRef.current(path, newModel.getValue()),
      );
      currentModels.set(path, newModel);
      changed = true;
    }

    if (changed) {
      setModels(new Map(currentModels));
    }
  }, [languageServer, files, contentRevision]);

  useEffect(() => {
    const currentModels = modelsRef.current;

    return () => {
      for (const model of currentModels.values()) {
        model.dispose();
      }
      currentModels.clear();
    };
  }, []);

  return models;
}

function hasMirroredChanges(
  previous: FileWorkspace | undefined,
  next: FileWorkspace,
) {
  if (!previous) {
    return true;
  }

  const previousPaths = Object.keys(previous);
  const nextPaths = Object.keys(next);

  return (
    previousPaths.length !== nextPaths.length ||
    nextPaths.some(
      (path) =>
        !(path in previous) ||
        (getLanguageId(path) !== "bicep" &&
          getLanguageId(path) !== "bicep-params" &&
          previous[path] !== next[path]),
    )
  );
}

function toFileDiagnostics(
  diagnostics: ReadonlyMap<string, readonly Diagnostic[]>,
): FileDiagnostic[] {
  return [...diagnostics]
    .flatMap(([uri, fileDiagnostics]) => {
      const filePath = getWorkspacePath(Uri.parse(uri));
      return filePath === undefined
        ? []
        : fileDiagnostics.map((diagnostic) => ({
            filePath,
            code:
              diagnostic.code === undefined
                ? undefined
                : String(diagnostic.code),
            message: diagnostic.message,
            severity: toMarkerSeverity(diagnostic.severity),
            startLineNumber: diagnostic.range.start.line + 1,
            startColumn: diagnostic.range.start.character + 1,
            endLineNumber: diagnostic.range.end.line + 1,
            endColumn: diagnostic.range.end.character + 1,
          }));
    })
    .sort((left, right) =>
      left.filePath < right.filePath
        ? -1
        : left.filePath > right.filePath
          ? 1
          : 0,
    );
}

function toMarkerSeverity(severity: Diagnostic["severity"]): MarkerSeverity {
  switch (severity) {
    case 2:
      return MarkerSeverity.Warning;
    case 3:
      return MarkerSeverity.Info;
    case 4:
      return MarkerSeverity.Hint;
    default:
      return MarkerSeverity.Error;
  }
}
