// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// The package-root entry point registers every Monaco contribution as a side
// effect, so bundlers cannot tree-shake unused features. Start with the API-only
// entry point and explicitly import only the contributions the playground uses.
import * as monaco from "monaco-editor/editor/editor.api";
import "monaco-editor/editor/contrib/semanticTokens/browser/documentSemanticTokens";
import { forwardRef, useEffect, useImperativeHandle, useRef } from "react";
import { BicepLanguage } from "../../../monarch/src/bicep";
import {
  CompilerRequestSupersededError,
  DotnetInterop,
} from "../compiler/compiler-client";
import { useColorMode } from "../theme/color-mode";
import type { WorkspaceSnapshot } from "../compiler/compiler-protocol";

let editorThemesDefined = false;

interface Props {
  options: monaco.editor.IStandaloneEditorConstructionOptions;
  initialContent: string;
  contentRevision?: number;
  modelKey?: string;
  modelKeys?: readonly string[];
  onContentChange?: (model: monaco.editor.ITextModel, content: string) => void;
  onKeyDown?: (
    event: monaco.IKeyboardEvent,
    editor: monaco.editor.IStandaloneCodeEditor,
  ) => void;
}

export interface CodeEditorHandle {
  focus(): void;
  focusAt(lineNumber: number, column: number): void;
  setValue(content: string): void;
}

export const CodeEditor = forwardRef<CodeEditorHandle, Props>((props, ref) => {
  const {
    options,
    initialContent,
    contentRevision,
    modelKey,
    modelKeys,
    onContentChange,
    onKeyDown,
  } = props;
  const containerRef = useRef<HTMLDivElement>(null);
  const editorRef = useRef<monaco.editor.IStandaloneCodeEditor>(undefined);
  const modelRef = useRef<monaco.editor.ITextModel>(undefined);
  const modelKeyRef = useRef<string>(undefined);
  const modelRevisionRef = useRef(contentRevision);
  const modelsRef = useRef(
    new Map<
      string,
      {
        model: monaco.editor.ITextModel;
        viewState: monaco.editor.ICodeEditorViewState | null;
      }
    >(),
  );
  const onContentChangeRef = useRef(onContentChange);
  const onKeyDownRef = useRef(onKeyDown);
  onKeyDownRef.current = onKeyDown;
  const initialOptionsRef = useRef(options);
  const colorMode = useColorMode();

  useImperativeHandle(
    ref,
    () => ({
      focus: () => editorRef.current?.focus(),
      focusAt: (lineNumber, column) => {
        const editor = editorRef.current;
        if (!editor) {
          return;
        }

        editor.setPosition({ lineNumber, column });
        editor.revealPositionInCenter({ lineNumber, column });
        editor.focus();
      },
      setValue: (content) => {
        const editor = editorRef.current;
        const model = modelRef.current;
        if (editor && model) {
          model.setValue(content);
          const position = model.getPositionAt(content.length);
          editor.setPosition(position);
          editor.revealPosition(position);
        }
      },
    }),
    [],
  );

  onContentChangeRef.current = onContentChange;

  useEffect(() => {
    const container = containerRef.current;
    if (!container) {
      throw new Error("The Monaco editor container was not mounted.");
    }

    defineEditorThemes();
    const editor = monaco.editor.create(container, {
      ...initialOptionsRef.current,
      theme: getEditorTheme(colorMode),
      model: null,
    });

    const contentChangeSubscription = editor.onDidChangeModelContent(() => {
      const currentModel = editor.getModel();
      if (currentModel) {
        onContentChangeRef.current?.(currentModel, currentModel.getValue());
      }
    });
    const keyDownSubscription = editor.onKeyDown((event) => {
      onKeyDownRef.current?.(event, editor);
    });

    editorRef.current = editor;

    return () => {
      contentChangeSubscription.dispose();
      keyDownSubscription.dispose();
      editor.dispose();
      for (const entry of modelsRef.current.values()) {
        entry.model.dispose();
      }
      modelsRef.current.clear();
      editorRef.current = undefined;
      modelRef.current = undefined;
      modelKeyRef.current = undefined;
    };
  }, []);

  useEffect(() => {
    const editor = editorRef.current;
    if (!editor) {
      return;
    }
    const current = modelsRef.current.get(modelKeyRef.current ?? "");
    if (current) {
      current.viewState = editor.saveViewState();
    }
    const reset =
      modelKey !== undefined && modelRevisionRef.current !== contentRevision;
    modelRevisionRef.current = contentRevision;
    for (const [key, entry] of modelsRef.current) {
      if (reset || (modelKeys && !modelKeys.includes(key))) {
        if (entry.model === modelRef.current) {
          editor.setModel(null);
        }
        entry.model.dispose();
        modelsRef.current.delete(key);
      }
    }
    const key = modelKey ?? "";
    let entry = modelsRef.current.get(key);
    if (!entry) {
      entry = {
        model: monaco.editor.createModel(
          initialContent,
          options.language,
          modelKey === undefined
            ? undefined
            : monaco.Uri.from({
                scheme: "bicep-playground",
                path: `/${modelKey}`,
              }),
        ),
        viewState: null,
      };
      modelsRef.current.set(key, entry);
    }
    if (modelRef.current !== entry.model) {
      modelRef.current = entry.model;
      modelKeyRef.current = key;
      editor.setModel(entry.model);
      editor.restoreViewState(entry.viewState);
      onContentChangeRef.current?.(entry.model, entry.model.getValue());
    }
  }, [modelKey, modelKeys, contentRevision]);

  useEffect(() => {
    const model = modelRef.current;
    if (model && model.getValue() !== initialContent) {
      model.setValue(initialContent);
    }
  }, [contentRevision, initialContent]);

  useEffect(() => {
    monaco.editor.setTheme(getEditorTheme(colorMode));
    editorRef.current?.updateOptions(options);
  }, [colorMode, options]);

  return (
    <div
      ref={containerRef}
      role="region"
      aria-label={options.ariaLabel}
      style={{ height: "100%", width: "100%" }}
    />
  );
});

function defineEditorThemes(): void {
  if (editorThemesDefined) {
    return;
  }

  monaco.editor.defineTheme("bicep-light", {
    base: "vs",
    inherit: true,
    rules: [],
    colors: {
      "editor.background": "#FFFFFF",
      "editorGutter.background": "#FFFFFF",
      "editor.lineHighlightBackground": "#0F172A0A",
      "editorStickyScroll.background": "#FFFFFF",
    },
  });
  monaco.editor.defineTheme("bicep-dark", {
    base: "vs-dark",
    inherit: true,
    rules: [],
    colors: {
      "editor.background": "#101218",
      "editorGutter.background": "#101218",
      "editor.lineHighlightBackground": "#FFFFFF0D",
      "editorStickyScroll.background": "#101218",
    },
  });
  editorThemesDefined = true;
}

function getEditorTheme(colorMode: "dark" | "light"): string {
  return colorMode === "dark" ? "bicep-dark" : "bicep-light";
}

export function registerBicep(
  interop: DotnetInterop,
  getSourceContext: (model: monaco.editor.ITextModel) => WorkspaceSnapshot,
) {
  monaco.languages.register({
    id: "bicep",
    extensions: [".bicep"],
    aliases: ["bicep"],
  });

  const tokenizationRegistration = monaco.languages.setMonarchTokensProvider(
    "bicep",
    BicepLanguage,
  );
  const semanticTokensRegistration =
    monaco.languages.registerDocumentSemanticTokensProvider("bicep", {
      getLegend: () => interop.getSemanticTokensLegend(),
      provideDocumentSemanticTokens: async (model) => {
        try {
          const workspace = getSourceContext(model);
          return await interop.getSemanticTokens({
            ...workspace,
            files: {
              ...workspace.files,
              [workspace.entryPoint]: model.getValue(),
            },
          });
        } catch (error) {
          if (error instanceof CompilerRequestSupersededError) {
            return null;
          }

          throw error;
        }
      },
      releaseDocumentSemanticTokens: () => {
        return;
      },
    });

  return {
    dispose: () => {
      tokenizationRegistration.dispose();
      semanticTokensRegistration.dispose();
    },
  };
}
