// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import React, {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
} from "react";
import { version as bicepVersion } from "../package.json";
import { DotnetInterop } from "./compiler/compiler-client";
import type {
  FileDiagnostic,
  FileWorkspace,
} from "./compiler/compiler-protocol";
import type { CompilationStatus } from "./components/BicepEditor";
import type { CodeEditorHandle } from "./components/CodeEditor";
import { AppHeader } from "./components/AppHeader";
import { EditorPane, StatusTone } from "./components/EditorPane";
import { StatusBar } from "./components/StatusBar";
import { AddFileForm, FileTabs } from "./components/FileTabs";
import { getQuickstartsLink } from "./quickstarts/quickstarts";
import {
  getConsoleShareLink,
  getShareLink,
  getFilesShareLink,
  hasFile,
  parseFragment,
  type Fragment,
  type Workspace,
} from "./sharing/share-link";
import { PlaygroundTelemetry } from "./telemetry/playground-telemetry";
import { setColorMode, useColorMode } from "./theme/color-mode";
import "./styles/tokens.css";
import "./styles/layout.css";
import "./styles/components.css";

const maximumDecompileFileSize = 10 * 1024 * 1024;
const markerSeverityError = 8;
const markerSeverityWarning = 4;
const BicepEditor = React.lazy(async () => ({
  default: (await import("./components/BicepEditor")).BicepEditor,
}));
const JsonEditor = React.lazy(async () => ({
  default: (await import("./components/JsonEditor")).JsonEditor,
}));
const ProblemsPanel = React.lazy(async () => ({
  default: (await import("./components/ProblemsPanel")).ProblemsPanel,
}));
const ConsolePanel = React.lazy(async () => ({
  default: (await import("./components/ConsolePanel")).ConsolePanel,
}));

type Operation = {
  id: number;
  label: string;
} | null;

type ActivePane = "bicep" | "arm";

interface Props {
  insights: PlaygroundTelemetry;
  interop: DotnetInterop;
}

export const App: React.FC<Props> = ({ insights, interop }) => {
  const [initialFragment] = useState(() => parseFragment(window.location.hash));
  const initialWorkspace =
    initialFragment.kind === "editor"
      ? initialFragment
      : { files: { "main.bicep": "" }, entryPoint: "main.bicep" };
  const [jsonContent, setJsonContent] = useState("");
  const [files, setFiles] = useState<FileWorkspace>(initialWorkspace.files);
  const [activeFile, setActiveFile] = useState(initialWorkspace.entryPoint);
  const [addingFile, setAddingFile] = useState(false);
  const [entryPoint, setEntryPoint] = useState(initialWorkspace.entryPoint);
  const [contentRevision, setContentRevision] = useState(0);
  const [sourcePath, setSourcePath] = useState<string>();
  const [sampleLoadingPath, setSampleLoadingPath] = useState<string>();
  const [copied, setCopied] = useState(false);
  const [activeOperation, setActiveOperation] = useState<Operation>(null);
  const [operationError, setOperationError] = useState<string>();
  const [compilationError, setCompilationError] = useState<string>();
  const [compilationStatus, setCompilationStatus] =
    useState<CompilationStatus>("pending");
  const [compilationDurationMs, setCompilationDurationMs] = useState<number>();
  const [diagnostics, setDiagnostics] = useState<FileDiagnostic[]>([]);
  const [problemsOpen, setProblemsOpen] = useState(false);
  const [activeWorkspace, setActiveWorkspace] = useState<Workspace>(
    initialFragment.workspace,
  );
  const [consoleOpened, setConsoleOpened] = useState(
    initialFragment.workspace === "console",
  );
  const [consoleHistory, setConsoleHistory] = useState<readonly string[]>([]);
  const [consoleBusy, setConsoleBusy] = useState(false);
  const [sharedConsoleCommands, setSharedConsoleCommands] =
    useState<readonly string[]>();
  const [activePane, setActivePane] = useState<ActivePane>("bicep");
  const [announcement, setAnnouncement] = useState("");
  const [editorReady, setEditorReady] = useState(false);
  const colorMode = useColorMode();
  const uploadInputRef = useRef<HTMLInputElement>(null);
  const sampleSelectRef = useRef<HTMLSelectElement>(null);
  const bicepEditorRef = useRef<CodeEditorHandle>(null);
  const copiedTimeoutRef = useRef<number>(undefined);
  const operationIdRef = useRef(0);
  const sampleRequestRef = useRef<AbortController>(undefined);
  const filesRef = useRef(files);
  filesRef.current = files;

  const applyWorkspace = useCallback((workspace: Workspace) => {
    setActiveWorkspace(workspace);
    if (workspace === "console") {
      setConsoleOpened(true);
    }
  }, []);

  const replaceFiles = useCallback(
    (nextFiles: FileWorkspace, nextEntryPoint: string, samplePath?: string) => {
      setFiles(nextFiles);
      setActiveFile(nextEntryPoint);
      setEntryPoint(nextEntryPoint);
      setSourcePath(samplePath);
      setAddingFile(false);
      setContentRevision((revision) => revision + 1);
    },
    [],
  );

  useEffect(() => {
    let disposed = false;
    let registration: { dispose(): void } | undefined;
    void import("./editor/monaco-environment")
      .then(() => import("./components/CodeEditor"))
      .then(({ registerBicep }) => {
        if (!disposed) {
          registration = registerBicep(interop, (model) =>
            model.uri.scheme === "bicep-playground"
              ? {
                  files: filesRef.current,
                  entryPoint: model.uri.path.substring(1),
                }
              : {
                  files: { "main.bicep": model.getValue() },
                  entryPoint: "main.bicep",
                },
          );
          setEditorReady(true);
        }
      })
      .catch((error) => {
        if (!disposed) {
          setOperationError(
            error instanceof Error
              ? `The code editor could not be loaded: ${error.message}`
              : "The code editor could not be loaded.",
          );
        }
      });

    return () => {
      disposed = true;
      registration?.dispose();
      interop.dispose();
    };
  }, [interop]);

  useEffect(() => {
    const applyFragment = (fragment: Fragment) => {
      switch (fragment.kind) {
        case "console":
          setSharedConsoleCommands(fragment.commands);
          break;
        case "editor":
          insights.trackEvent({ name: "openSharedLink" });
          replaceFiles(fragment.files, fragment.entryPoint);
          break;
        case "invalid":
          setOperationError(fragment.message);
          break;
      }
      applyWorkspace(fragment.workspace);
      if (fragment.kind !== "workspace" || !window.location.hash) {
        history.replaceState(null, "", `#${fragment.workspace}`);
      }
    };

    const handleHashChange = () =>
      applyFragment(parseFragment(window.location.hash));
    window.addEventListener("hashchange", handleHashChange);
    applyFragment(initialFragment);

    return () => {
      window.removeEventListener("hashchange", handleHashChange);
    };
  }, [applyWorkspace, initialFragment, insights, replaceFiles]);

  useEffect(() => {
    setCopied(false);
    if (copiedTimeoutRef.current !== undefined) {
      window.clearTimeout(copiedTimeoutRef.current);
    }
  }, [activeWorkspace, consoleHistory]);

  useEffect(() => {
    if (!compilationError && diagnostics.length === 0) {
      setProblemsOpen(false);
    }
  }, [compilationError, diagnostics]);

  useEffect(() => {
    return () => {
      sampleRequestRef.current?.abort();

      if (copiedTimeoutRef.current !== undefined) {
        window.clearTimeout(copiedTimeoutRef.current);
      }
    };
  }, []);

  function navigateWorkspace(workspace: Workspace) {
    applyWorkspace(workspace);
    if (window.location.hash !== `#${workspace}`) {
      window.location.hash = workspace;
    }
  }

  async function runOperation(label: string, action: () => Promise<void>) {
    const id = ++operationIdRef.current;
    setActiveOperation({ id, label });
    setOperationError(undefined);

    try {
      await action();
    } catch (error) {
      if (error instanceof DOMException && error.name === "AbortError") {
        return;
      }

      if (operationIdRef.current === id) {
        setOperationError(
          error instanceof Error ? error.message : `${label} failed.`,
        );
      }
    } finally {
      setActiveOperation((operation) =>
        operation?.id === id ? null : operation,
      );
    }
  }

  async function loadExample(filePath: string, focusSampleSelect: boolean) {
    sampleRequestRef.current?.abort();
    const controller = new AbortController();
    sampleRequestRef.current = controller;
    setOperationError(undefined);
    setSampleLoadingPath(filePath);

    try {
      const response = await fetch(getQuickstartsLink(filePath), {
        signal: controller.signal,
      });

      if (!response.ok) {
        throw new Error(
          `The sample template could not be loaded (${response.status} ${response.statusText}).`,
        );
      }

      const bicepText = await response.text();
      const sampleFiles = await interop.loadSample(filePath, bicepText);
      if (controller.signal.aborted) {
        return;
      }
      insights.trackEvent({ name: "loadExample" }, { path: filePath });
      replaceFiles(sampleFiles, filePath, filePath);
      navigateWorkspace("editor");
      setActivePane("bicep");
    } catch (error) {
      if (error instanceof DOMException && error.name === "AbortError") {
        return;
      }

      if (sampleRequestRef.current === controller) {
        setOperationError(
          error instanceof Error
            ? error.message
            : "Loading sample template failed.",
        );
      }
    } finally {
      if (sampleRequestRef.current === controller) {
        sampleRequestRef.current = undefined;
        setSampleLoadingPath(undefined);
        if (focusSampleSelect) {
          window.requestAnimationFrame(() => sampleSelectRef.current?.focus());
        }
      }
    }
  }

  async function handleCopyLink() {
    setOperationError(undefined);

    try {
      let shareLink: string;
      if (activeWorkspace === "console") {
        if (!editorReady || consoleBusy) {
          throw new Error(
            "Wait for the console to finish before sharing its history.",
          );
        }
        shareLink = getConsoleShareLink(consoleHistory);
      } else {
        shareLink =
          Object.keys(files).length === 1 &&
          activeFile === "main.bicep" &&
          !sourcePath
            ? getShareLink(files[activeFile])
            : getFilesShareLink(files, entryPoint);
      }
      await navigator.clipboard.writeText(shareLink);

      insights.trackEvent({
        name:
          activeWorkspace === "console" ? "copyConsoleLink" : "copySharedLink",
      });
      setCopied(true);
      setAnnouncement("Share link copied to the clipboard.");

      if (copiedTimeoutRef.current !== undefined) {
        window.clearTimeout(copiedTimeoutRef.current);
      }

      copiedTimeoutRef.current = window.setTimeout(
        () => setCopied(false),
        2_000,
      );
    } catch (error) {
      setCopied(false);
      setOperationError(
        error instanceof Error
          ? `The share link could not be copied: ${error.message}`
          : "The share link could not be copied.",
      );
    }
  }

  async function handleDecompile(file: File) {
    sampleRequestRef.current?.abort();
    sampleRequestRef.current = undefined;
    setSampleLoadingPath(undefined);

    await runOperation("Decompiling ARM template", async () => {
      if (file.size > maximumDecompileFileSize) {
        throw new Error("Select an ARM template smaller than 10 MB.");
      }

      const jsonContents = await file.text();
      const { entrypoint, files, error } =
        await interop.decompile(jsonContents);

      if (
        error !== null ||
        entrypoint === null ||
        files?.[entrypoint] === undefined
      ) {
        throw new Error(error ?? "The ARM template could not be decompiled.");
      }

      insights.trackEvent({ name: "decompileJson" });
      replaceFiles(
        { [entrypoint]: files[entrypoint], ...files },
        entrypoint,
      );
      navigateWorkspace("editor");
      setActivePane("bicep");
    });
  }

  async function handleCopyArmTemplate() {
    if (!armOutputIsCurrent) {
      setOperationError(
        "Compile the current Bicep source before copying ARM output.",
      );
      return;
    }

    try {
      await navigator.clipboard.writeText(jsonContent);
      setAnnouncement("ARM template copied to the clipboard.");
    } catch (error) {
      setOperationError(
        error instanceof Error
          ? `The ARM template could not be copied: ${error.message}`
          : "The ARM template could not be copied.",
      );
    }
  }

  function handleDownloadArmTemplate() {
    if (!armOutputIsCurrent) {
      setOperationError(
        "Compile the current Bicep source before downloading ARM output.",
      );
      return;
    }

    const objectUrl = URL.createObjectURL(
      new Blob([jsonContent], { type: "application/json" }),
    );
    const link = document.createElement("a");
    link.href = objectUrl;
    link.download =
      entryPoint
        .split("/")
        .pop()
        ?.replace(/\.bicep$/, ".json") ?? "main.json";
    link.click();
    URL.revokeObjectURL(objectUrl);
    setAnnouncement("ARM template download started.");
  }

  function handleDiagnosticsChange(nextDiagnostics: FileDiagnostic[]) {
    setDiagnostics(nextDiagnostics);
    if (nextDiagnostics.length > 0) {
      setProblemsOpen(true);
    }
  }

  function handleCompilationError(message: string | undefined) {
    setCompilationError(message);
    if (message) {
      setProblemsOpen(true);
    }
  }

  function focusDiagnostic(diagnostic: FileDiagnostic) {
    navigateWorkspace("editor");
    setActivePane("bicep");
    if (diagnostic.filePath && hasFile(files, diagnostic.filePath)) {
      selectFile(diagnostic.filePath);
    }

    window.requestAnimationFrame(() =>
      bicepEditorRef.current?.focusAt(
        diagnostic.startLineNumber,
        diagnostic.startColumn,
      ),
    );
  }

  function selectFile(path: string) {
    setActiveFile(path);
    if (path.endsWith(".bicep")) {
      setEntryPoint(path);
    }
  }

  function removeFile(path: string) {
    const remaining = Object.keys(files).filter(
      (candidate) => candidate !== path,
    );
    const nextCompilationFile = remaining.find((candidate) =>
      candidate.endsWith(".bicep"),
    );
    if (!nextCompilationFile) {
      setOperationError("Keep at least one Bicep file in the workspace.");
      return;
    }
    const nextActiveFile =
      activeFile === path
        ? remaining[
            Math.min(Object.keys(files).indexOf(path), remaining.length - 1)
          ]
        : activeFile;
    setFiles(
      Object.fromEntries(
        Object.entries(files).filter(([candidate]) => candidate !== path),
      ),
    );
    setActiveFile(nextActiveFile);
    if (entryPoint === path) {
      setEntryPoint(
        nextActiveFile.endsWith(".bicep")
          ? nextActiveFile
          : nextCompilationFile,
      );
    }
    setAnnouncement(`${path} removed from the workspace.`);
    window.requestAnimationFrame(() => {
      const tab = document.getElementById(
        `file-tab-${encodeURIComponent(nextActiveFile)}`,
      );
      if (tab) {
        tab.focus();
      } else {
        bicepEditorRef.current?.focus();
      }
    });
  }

  function closeProblems() {
    setProblemsOpen(false);
    window.requestAnimationFrame(() =>
      document.getElementById("compilation-status-summary")?.focus(),
    );
  }

  function handlePaneTabKeyDown(event: React.KeyboardEvent<HTMLButtonElement>) {
    let nextPane: ActivePane | undefined;
    switch (event.key) {
      case "ArrowLeft":
      case "ArrowUp":
      case "Home":
        nextPane = "bicep";
        break;
      case "ArrowRight":
      case "ArrowDown":
      case "End":
        nextPane = "arm";
        break;
      default:
        return;
    }

    event.preventDefault();
    setActivePane(nextPane);
    window.requestAnimationFrame(() =>
      document.getElementById(`${nextPane}-tab`)?.focus(),
    );
  }

  const errorCount = useMemo(
    () =>
      diagnostics.filter(
        (diagnostic) => diagnostic.severity === markerSeverityError,
      ).length,
    [diagnostics],
  );
  const warningCount = useMemo(
    () =>
      diagnostics.filter(
        (diagnostic) => diagnostic.severity === markerSeverityWarning,
      ).length,
    [diagnostics],
  );
  const hasProblems = diagnostics.length > 0 || compilationError !== undefined;
  const armOutputIsCurrent =
    compilationStatus === "upToDate" && jsonContent.length > 0;
  const sourceName = activeFile.split("/").pop() ?? activeFile;
  const sourceSubtitle = sourcePath ? activeFile : `/${activeFile}`;
  const filePaths = Object.keys(files);
  const armPaneStatus = getArmPaneStatus(compilationStatus);

  return (
    <div className="app-shell">
      <AppHeader
        editorMode={activeWorkspace === "editor"}
        activeOperation={activeOperation?.label}
        colorMode={colorMode}
        copied={copied}
        copyLinkDisabled={
          activeWorkspace === "console" && (!editorReady || consoleBusy)
        }
        sampleSelectRef={sampleSelectRef}
        selectedSample={sampleLoadingPath ?? sourcePath}
        uploadInputRef={uploadInputRef}
        onCopyLink={() => void handleCopyLink()}
        onDecompile={(file) => void handleDecompile(file)}
        onSampleChange={(path) => void loadExample(path, true)}
        onToggleColorMode={() =>
          setColorMode(colorMode === "dark" ? "light" : "dark")
        }
        workspaceTabs={
          <div
            className="workspace-tabs"
            role="tablist"
            aria-label="Playground workspace"
          >
            {(["editor", "console"] as const).map((workspace) => (
              <button
                key={workspace}
                id={`${workspace}-workspace-tab`}
                className="button workspace-tab"
                type="button"
                role="tab"
                aria-selected={activeWorkspace === workspace}
                aria-controls={`${workspace}-workspace`}
                onClick={() => {
                  navigateWorkspace(workspace);
                }}
              >
                {workspace === "editor" ? "Editor" : "Console"}
              </button>
            ))}
          </div>
        }
      />

      <main className="workspace-content" aria-label="Playground workspace">
        <div
          id="editor-workspace"
          className="editor-workspace"
          role="tabpanel"
          aria-labelledby="editor-workspace-tab"
          hidden={activeWorkspace !== "editor"}
        >
          <div className="mobile-tabs" role="tablist" aria-label="Editor panes">
            <button
              id="bicep-tab"
              className="mobile-tab"
              type="button"
              role="tab"
              aria-selected={activePane === "bicep"}
              aria-controls="bicep-pane"
              tabIndex={activePane === "bicep" ? 0 : -1}
              onClick={() => setActivePane("bicep")}
              onKeyDown={handlePaneTabKeyDown}
            >
              Bicep
            </button>
            <button
              id="arm-tab"
              className="mobile-tab"
              type="button"
              role="tab"
              aria-selected={activePane === "arm"}
              aria-controls="arm-pane"
              tabIndex={activePane === "arm" ? 0 : -1}
              onClick={() => setActivePane("arm")}
              onKeyDown={handlePaneTabKeyDown}
            >
              ARM template
            </button>
          </div>

          <div
            className="workspace"
            data-active-pane={activePane}
            data-problems-open={problemsOpen && hasProblems}
            aria-label="Bicep compilation workspace"
          >
            <EditorPane
              id="bicep-pane"
              labelId="bicep-pane-title"
              pane="bicep"
              title="Bicep"
              subtitle={sourceSubtitle}
              ariaBusy={sampleLoadingPath !== undefined}
              tabs={
                filePaths.length > 1 ? (
                  <FileTabs
                    paths={filePaths}
                    activeFile={activeFile}
                    onSelect={selectFile}
                    onRemove={removeFile}
                  />
                ) : undefined
              }
              actions={
                <>
                  <button
                    type="button"
                    className="pane-action"
                    aria-label="Add file"
                    title="Add file"
                    onClick={() => setAddingFile(true)}
                  >
                    <svg aria-hidden="true" viewBox="0 0 24 24" fill="none">
                      <path
                        d="M12 5v14M5 12h14"
                        stroke="currentColor"
                        strokeWidth="1.8"
                        strokeLinecap="round"
                      />
                    </svg>
                  </button>
                  {sourcePath ? (
                    <button
                      type="button"
                      className="pane-action"
                      disabled={activeOperation !== null}
                      aria-label="Reload selected sample"
                      title="Restore Bicep file from selected sample"
                      onClick={() => void loadExample(sourcePath, false)}
                    >
                      <svg aria-hidden="true" viewBox="0 0 24 24" fill="none">
                        <path
                          d="M19 12a7 7 0 0 1-11.8 5.1L5 15m0 4v-4h4M5 12A7 7 0 0 1 16.8 6.9L19 9m0-4v4h-4"
                          stroke="currentColor"
                          strokeWidth="1.8"
                          strokeLinecap="round"
                          strokeLinejoin="round"
                        />
                      </svg>
                    </button>
                  ) : undefined}
                </>
              }
            >
              {addingFile && (
                <AddFileForm
                  exists={(path) => hasFile(files, path)}
                  onCancel={() => setAddingFile(false)}
                  onAdd={(path) => {
                    setFiles((current) => ({ ...current, [path]: "" }));
                    selectFile(path);
                    setAddingFile(false);
                    window.requestAnimationFrame(() =>
                      bicepEditorRef.current?.focus(),
                    );
                  }}
                />
              )}
              <div
                id="bicep-file-editor"
                className="file-editor"
                role={filePaths.length > 1 ? "tabpanel" : undefined}
                aria-labelledby={
                  filePaths.length > 1
                    ? `file-tab-${encodeURIComponent(activeFile)}`
                    : undefined
                }
              >
                {editorReady ? (
                  <React.Suspense fallback={<EditorLoading />}>
                    <BicepEditor
                      ref={bicepEditorRef}
                      interop={interop}
                      onBicepChange={(path, content) =>
                        setFiles((current) =>
                          current[path] === content
                            ? current
                            : { ...current, [path]: content },
                        )
                      }
                      onJsonChange={setJsonContent}
                      onDiagnosticsChange={handleDiagnosticsChange}
                      onCompilationError={handleCompilationError}
                      onCompilationDurationChange={setCompilationDurationMs}
                      onCompilationStatusChange={setCompilationStatus}
                      files={files}
                      activeFile={activeFile}
                      entryPoint={entryPoint}
                      contentRevision={contentRevision}
                    />
                  </React.Suspense>
                ) : (
                  <EditorLoading />
                )}
              </div>
            </EditorPane>

            <EditorPane
              id="arm-pane"
              labelId="arm-pane-title"
              pane="arm"
              title="ARM template"
              subtitle="Generated JSON"
              status={armPaneStatus.label}
              statusTone={armPaneStatus.tone}
              isStale={compilationStatus !== "upToDate"}
              ariaBusy={compilationStatus === "compiling"}
              busyLabel={
                compilationStatus === "compiling"
                  ? "Compiling ARM template..."
                  : undefined
              }
              actions={
                <>
                  <button
                    type="button"
                    className="pane-action"
                    disabled={!armOutputIsCurrent}
                    aria-label="Copy ARM template"
                    title={
                      armOutputIsCurrent
                        ? "Copy ARM template"
                        : "Compile the current source before copying"
                    }
                    onClick={() => void handleCopyArmTemplate()}
                  >
                    <svg aria-hidden="true" viewBox="0 0 24 24" fill="none">
                      <rect
                        x="8"
                        y="8"
                        width="11"
                        height="11"
                        rx="2"
                        stroke="currentColor"
                        strokeWidth="1.8"
                      />
                      <path
                        d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"
                        stroke="currentColor"
                        strokeWidth="1.8"
                      />
                    </svg>
                  </button>
                  <button
                    type="button"
                    className="pane-action"
                    disabled={!armOutputIsCurrent}
                    aria-label="Download ARM template"
                    title={
                      armOutputIsCurrent
                        ? "Download ARM template"
                        : "Compile the current source before downloading"
                    }
                    onClick={handleDownloadArmTemplate}
                  >
                    <svg aria-hidden="true" viewBox="0 0 24 24" fill="none">
                      <path
                        d="M12 4v11m0 0 4-4m-4 4-4-4M5 19h14"
                        stroke="currentColor"
                        strokeWidth="1.8"
                        strokeLinecap="round"
                        strokeLinejoin="round"
                      />
                    </svg>
                  </button>
                </>
              }
            >
              {editorReady ? (
                <React.Suspense fallback={<EditorLoading />}>
                  <JsonEditor content={jsonContent} />
                </React.Suspense>
              ) : (
                <EditorLoading />
              )}
            </EditorPane>

            {activeOperation && (
              <div
                className="operation-overlay"
                role="status"
                aria-live="polite"
              >
                <span className="spinner" aria-hidden="true" />
                <span>{activeOperation.label}...</span>
              </div>
            )}
          </div>

          {problemsOpen && hasProblems && (
            <React.Suspense fallback={null}>
              <ProblemsPanel
                compilationError={compilationError}
                diagnostics={diagnostics}
                sourceName={sourceName}
                onClose={closeProblems}
                onSelect={focusDiagnostic}
              />
            </React.Suspense>
          )}
        </div>
        <div
          id="console-workspace"
          className="console-workspace"
          role="tabpanel"
          aria-labelledby="console-workspace-tab"
          hidden={activeWorkspace !== "console"}
        >
          {consoleOpened && editorReady && (
            <React.Suspense
              fallback={<div role="status">Loading console...</div>}
            >
              <ConsolePanel
                interop={interop}
                open={activeWorkspace === "console"}
                initialCommands={sharedConsoleCommands}
                history={consoleHistory}
                setHistory={setConsoleHistory}
                busy={consoleBusy}
                setBusy={setConsoleBusy}
              />
            </React.Suspense>
          )}
        </div>
      </main>

      <StatusBar
        editorMode={activeWorkspace === "editor"}
        compilationStatus={compilationStatus}
        durationMs={compilationDurationMs}
        errorCount={errorCount}
        hasProblems={hasProblems}
        problemsOpen={problemsOpen}
        version={bicepVersion}
        warningCount={warningCount}
        onToggleProblems={() => {
          navigateWorkspace("editor");
          setProblemsOpen((open) => !open);
        }}
      />

      {operationError && (
        <div
          className="playground-alert"
          role="alert"
          aria-label="Playground error"
        >
          <span>{operationError}</span>
          <button
            type="button"
            className="pane-action"
            aria-label="Dismiss error"
            onClick={() => setOperationError(undefined)}
          >
            <svg aria-hidden="true" viewBox="0 0 24 24" fill="none">
              <path
                d="m7 7 10 10M17 7 7 17"
                stroke="currentColor"
                strokeWidth="1.8"
                strokeLinecap="round"
              />
            </svg>
          </button>
        </div>
      )}

      <div className="visually-hidden" aria-live="polite">
        {announcement}
      </div>
    </div>
  );
};

const EditorLoading: React.FC = () => (
  <div className="editor-loading" role="status">
    Loading editor...
  </div>
);

function getArmPaneStatus(status: CompilationStatus): {
  label: string;
  tone: StatusTone;
} {
  switch (status) {
    case "compiling":
      return { label: "Compiling", tone: "neutral" };
    case "upToDate":
      return { label: "Up to date", tone: "success" };
    case "failed":
    case "pending":
      return { label: "Out of date", tone: "warning" };
  }
}
