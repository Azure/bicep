// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import { useState, type KeyboardEvent } from "react";
import { isWorkspaceFilePath } from "../sharing/share-link";

export function AddFileForm({
  exists,
  onAdd,
  onCancel,
}: {
  exists(path: string): boolean;
  onAdd(path: string): void;
  onCancel(): void;
}) {
  const [path, setPath] = useState("");
  const [error, setError] = useState<string>();

  return (
    <form
      className="add-file-form"
      onSubmit={(event) => {
        event.preventDefault();
        const trimmed = path.trim();
        if (!isWorkspaceFilePath(trimmed)) {
          setError(
            "Enter a relative file path without empty, . or .. segments.",
          );
        } else if (exists(trimmed)) {
          setError("A file with this path already exists.");
        } else {
          onAdd(trimmed);
        }
      }}
    >
      <label htmlFor="new-bicep-file">File path</label>
      <input
        id="new-bicep-file"
        autoFocus
        value={path}
        placeholder="module.bicep"
        aria-describedby={error ? "file-path-error" : undefined}
        aria-invalid={!!error}
        onChange={(event) => setPath(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Escape") onCancel();
        }}
      />
      <button type="submit" className="button">
        Add
      </button>
      <button type="button" className="button" onClick={onCancel}>
        Cancel
      </button>
      {error && (
        <span id="file-path-error" role="alert">
          {error}
        </span>
      )}
    </form>
  );
}

interface Props {
  paths: string[];
  activeFile: string;
  onSelect(path: string): void;
  onRemove(path: string): void;
}

export function FileTabs({ paths, activeFile, onSelect, onRemove }: Props) {
  const bicepFiles = paths.filter((path) => path.endsWith(".bicep"));
  const canRemove = (path: string) =>
    !path.endsWith(".bicep") || bicepFiles.length > 1;
  function handleKeyDown(
    event: KeyboardEvent<HTMLButtonElement>,
    index: number,
  ) {
    let nextIndex: number;
    switch (event.key) {
      case "Delete":
        if (canRemove(paths[index])) {
          event.preventDefault();
          onRemove(paths[index]);
        }
        return;
      case "ArrowLeft":
        nextIndex = (index + paths.length - 1) % paths.length;
        break;
      case "ArrowRight":
        nextIndex = (index + 1) % paths.length;
        break;
      case "Home":
        nextIndex = 0;
        break;
      case "End":
        nextIndex = paths.length - 1;
        break;
      default:
        return;
    }
    event.preventDefault();
    onSelect(paths[nextIndex]);
    const tabs = event.currentTarget
      .closest(".file-tabs")
      ?.querySelectorAll<HTMLButtonElement>('[role="tab"]');
    tabs?.[nextIndex].focus();
  }

  return (
    <div className="file-tabs" role="tablist" aria-label="Bicep files">
      {paths.map((path, index) => (
        <div
          className="file-tab-group"
          key={path}
          role="presentation"
          data-active={path === activeFile}
        >
          <button
            id={`file-tab-${encodeURIComponent(path)}`}
            type="button"
            className="file-tab"
            role="tab"
            title={path}
            aria-label={path}
            aria-selected={path === activeFile}
            aria-controls="bicep-file-editor"
            tabIndex={path === activeFile ? 0 : -1}
            onClick={() => onSelect(path)}
            onKeyDown={(event) => handleKeyDown(event, index)}
          >
            {path.split("/").pop()}
          </button>
          <button
            type="button"
            className="file-remove pane-action"
            aria-label={`Remove ${path}`}
            title={
              canRemove(path)
                ? `Remove ${path} from workspace`
                : "Keep at least one Bicep file"
            }
            disabled={!canRemove(path)}
            onClick={() => onRemove(path)}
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
      ))}
    </div>
  );
}
