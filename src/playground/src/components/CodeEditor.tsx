// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// The package-root entry point registers every Monaco contribution as a side
// effect, so bundlers cannot tree-shake unused features. Start with the API-only
// entry point and explicitly import only the contributions the playground uses.
import * as monaco from "monaco-editor/editor/editor.api";
import { forwardRef, useEffect, useImperativeHandle, useRef } from "react";
import { useColorMode } from "../theme/color-mode";

let editorThemesDefined = false;

interface Props {
  options: monaco.editor.IStandaloneEditorConstructionOptions;
  initialContent: string;
  /**
   * An externally owned model to display. When omitted, the editor owns a model created from
   * `initialContent`.
   */
  model?: monaco.editor.ITextModel;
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
  const { options, initialContent, model, onContentChange, onKeyDown } = props;
  const containerRef = useRef<HTMLDivElement>(null);
  const editorRef = useRef<monaco.editor.IStandaloneCodeEditor>(undefined);
  const modelRef = useRef<monaco.editor.ITextModel>(undefined);
  const ownedModelRef = useRef<monaco.editor.ITextModel>(undefined);
  const viewStatesRef = useRef(
    new WeakMap<
      monaco.editor.ITextModel,
      monaco.editor.ICodeEditorViewState | null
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
      ownedModelRef.current?.dispose();
      ownedModelRef.current = undefined;
      editorRef.current = undefined;
      modelRef.current = undefined;
    };
  }, []);

  useEffect(() => {
    const editor = editorRef.current;
    // An external model can be replaced (and disposed) before its owner re-renders with the new one.
    if (!editor || model?.isDisposed()) {
      return;
    }

    const nextModel =
      model ??
      (ownedModelRef.current ??= monaco.editor.createModel(
        initialContent,
        initialOptionsRef.current.language,
      ));
    const currentModel = editor.getModel();
    if (currentModel === nextModel) {
      return;
    }

    if (currentModel) {
      viewStatesRef.current.set(currentModel, editor.saveViewState());
    }
    modelRef.current = nextModel;
    editor.setModel(nextModel);
    editor.restoreViewState(viewStatesRef.current.get(nextModel) ?? null);
    // initialContent only seeds the owned model; later changes are applied by the effect below.
  }, [model]);

  useEffect(() => {
    const ownedModel = ownedModelRef.current;
    if (ownedModel && ownedModel.getValue() !== initialContent) {
      ownedModel.setValue(initialContent);
    }
  }, [initialContent]);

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
