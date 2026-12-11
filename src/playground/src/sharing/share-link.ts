// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import { deflate, inflate } from "pako";
import type { FileWorkspace } from "../compiler/compiler-protocol";

export type Workspace = "editor" | "console";

export type Fragment =
  | { kind: "workspace"; workspace: Workspace }
  | {
      kind: "editor";
      workspace: "editor";
      files: FileWorkspace;
      entryPoint: string;
    }
  | { kind: "console"; workspace: "console"; commands: readonly string[] }
  | { kind: "invalid"; workspace: Workspace; message: string };

const consoleSharePrefix = "console/";
const editorSharePrefix = "editor/";
const filesSharePrefix = "editor/files/";

export function isWorkspaceFilePath(path: string): boolean {
  return (
    !path.startsWith("/") &&
    !path.includes("\\") &&
    !path.includes(":") &&
    !path.includes("?") &&
    !path.includes("#") &&
    path
      .split("/")
      .every(
        (segment) => segment.length > 0 && segment !== "." && segment !== "..",
      )
  );
}

export function parseFragment(hash: string): Fragment {
  const rawHash = hash.startsWith("#") ? hash.substring(1) : hash;
  if (!rawHash || rawHash === "editor" || rawHash === "console") {
    return {
      kind: "workspace",
      workspace: rawHash === "console" ? "console" : "editor",
    };
  }
  const workspace = rawHash.startsWith(consoleSharePrefix)
    ? "console"
    : "editor";
  try {
    if (rawHash.startsWith(filesSharePrefix)) {
      return decodeFileWorkspace(rawHash.substring(filesSharePrefix.length));
    }
    if (workspace === "console") {
      return {
        kind: "console",
        workspace,
        commands: decodeConsoleHistory(
          decodeJson(rawHash.substring(consoleSharePrefix.length)),
        ),
      };
    }
    return {
      kind: "editor",
      workspace,
      files: {
        "main.bicep": decodeHash(
          rawHash.startsWith(editorSharePrefix)
            ? rawHash.substring(editorSharePrefix.length)
            : rawHash,
        ),
      },
      entryPoint: "main.bicep",
    };
  } catch {
    return {
      kind: "invalid",
      workspace,
      message:
        workspace === "console"
          ? "The shared console history is invalid."
          : "The shared editor source is invalid.",
    };
  }
}

export function getShareLink(content: string) {
  const contentHash = encodeHash(content);
  return `${getShareBaseUrl()}#${editorSharePrefix}${contentHash}`;
}

export function getFilesShareLink(
  files: FileWorkspace,
  entryPoint: string,
): string {
  return `${getShareBaseUrl()}#${filesSharePrefix}${encodeJson({ files, entryPoint })}`;
}

function isFileWorkspace(value: unknown): value is FileWorkspace {
  return (
    typeof value === "object" &&
    value !== null &&
    !Array.isArray(value) &&
    Object.entries(value).every(
      ([path, content]) =>
        isWorkspaceFilePath(path) && typeof content === "string",
    )
  );
}

function decodeFileWorkspace(payload: string): Fragment {
  const value = decodeJson(payload);
  if (
    typeof value !== "object" ||
    value === null ||
    !("files" in value) ||
    !isFileWorkspace(value.files) ||
    !("entryPoint" in value) ||
    typeof value.entryPoint !== "string" ||
    !value.entryPoint.endsWith(".bicep") ||
    !hasFile(value.files, value.entryPoint)
  ) {
    throw new Error("Expected a file workspace.");
  }
  return {
    kind: "editor",
    workspace: "editor",
    files: value.files,
    entryPoint: value.entryPoint,
  };
}

export function hasFile(files: FileWorkspace, path: string): boolean {
  return Object.prototype.hasOwnProperty.call(files, path);
}

export function getConsoleShareLink(commands: readonly string[]): string {
  return `${getShareBaseUrl()}#${consoleSharePrefix}${encodeJson(commands)}`;
}

function encodeJson(value: unknown): string {
  const data = deflate(new TextEncoder().encode(JSON.stringify(value)));
  return btoa(Array.from(data, (byte) => String.fromCharCode(byte)).join(""));
}

function decodeJson(payload: string): unknown {
  const data = Uint8Array.from(atob(payload), (char) => char.charCodeAt(0));
  return JSON.parse(
    new TextDecoder("utf-8", { fatal: true }).decode(inflate(data)),
  );
}

function decodeConsoleHistory(commands: unknown): string[] {
  if (
    !Array.isArray(commands) ||
    !commands.every(
      (command): command is string =>
        typeof command === "string" && command.trim().length > 0,
    )
  ) {
    throw new Error("Expected an array of console commands.");
  }

  return commands;
}

function getShareBaseUrl(): string {
  let href = document.location.href.split("#")[0];
  if (href === "https://azure.github.io/bicep/") {
    // use aka.ms for the official site
    href = "https://aka.ms/bicepdemo";
  }

  return href;
}

function encodeHash(content: string): string {
  const deflatedData = deflate(
    new Uint8Array(content.split("").map((c) => c.charCodeAt(0))),
  );
  const deflatedString = String.fromCharCode(...deflatedData);
  const base64Encoded = btoa(deflatedString);

  return base64Encoded;
}

function decodeHash(base64Encoded: string): string {
  const deflatedString = atob(base64Encoded);
  const deflatedData = new Uint8Array(
    deflatedString.split("").map((c) => c.charCodeAt(0)),
  );
  const content = inflate(deflatedData);

  return String.fromCharCode(...content);
}
