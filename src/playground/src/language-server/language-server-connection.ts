// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import type { MonacoLspClient } from "monaco-editor/lsp";
import {
  type Diagnostic,
  type GetDeploymentDataResponse,
  type LanguageServerDocument,
  getDeploymentDataMethod,
  setWorkspaceFilesMethod,
} from "./language-server-protocol";

type MessageTransport = ConstructorParameters<typeof MonacoLspClient>[0];
type Message = Parameters<MessageTransport["send"]>[0];
type MessageListener = Parameters<MessageTransport["setListener"]>[0];
type ConnectionState = MessageTransport["state"]["value"];
type RequestId = number | string;

type JsonRpcMessage = {
  jsonrpc: "2.0";
  id?: RequestId | null;
  method?: string;
  params?: unknown;
  result?: unknown;
  error?: { code: number; message: string; data?: unknown };
};

type PendingRequest = {
  resolve: (result: unknown) => void;
  reject: (error: Error) => void;
};

export type DocumentResolver = (
  uri: string,
) => LanguageServerDocument | undefined;

export type DiagnosticsListener = (
  diagnostics: ReadonlyMap<string, readonly Diagnostic[]>,
) => void;

const privateRequestIdPrefix = "playground:";
const internalErrorCode = -32603;
const documentSyncMethods = new Set([
  "textDocument/didOpen",
  "textDocument/didChange",
  "textDocument/didClose",
]);
// Server-to-client requests that Monaco's LSP client implements. The connection answers all others.
const monacoClientRequests = new Set([
  "client/registerCapability",
  "client/unregisterCapability",
  "workspace/inlayHint/refresh",
]);

// Monaco's LSP client throws on registrations for methods outside this list, which drops the whole batch.
const monacoCapabilityMethods = new Set([
  "textDocument/didOpen",
  "textDocument/didChange",
  "textDocument/didClose",
  "textDocument/didSave",
  "textDocument/willSave",
  "textDocument/willSaveWaitUntil",
  "textDocument/completion",
  "textDocument/hover",
  "textDocument/signatureHelp",
  "textDocument/declaration",
  "textDocument/definition",
  "textDocument/typeDefinition",
  "textDocument/implementation",
  "textDocument/references",
  "textDocument/documentHighlight",
  "textDocument/documentSymbol",
  "textDocument/codeAction",
  "textDocument/codeLens",
  "textDocument/documentLink",
  "textDocument/documentColor",
  "textDocument/colorPresentation",
  "textDocument/formatting",
  "textDocument/rangeFormatting",
  "textDocument/rangesFormatting",
  "textDocument/onTypeFormatting",
  "textDocument/rename",
  "textDocument/foldingRange",
  "textDocument/selectionRange",
  "textDocument/linkedEditingRange",
  "textDocument/prepareCallHierarchy",
  "textDocument/prepareTypeHierarchy",
  "textDocument/semanticTokens/full",
  "textDocument/semanticTokens/full/delta",
  "textDocument/moniker",
  "textDocument/inlineValue",
  "textDocument/inlayHint",
  "textDocument/diagnostic",
  "textDocument/inlineCompletion",
  "workspace/symbol",
  "workspace/executeCommand",
  "workspace/didChangeConfiguration",
  "workspace/didChangeWatchedFiles",
  "workspace/didCreateFiles",
  "workspace/didRenameFiles",
  "workspace/didDeleteFiles",
  "workspace/willCreateFiles",
  "workspace/willRenameFiles",
  "workspace/willDeleteFiles",
]);

type Registration = { id: string; method: string; registerOptions?: unknown };

/**
 * Registrations use `textDocument/semanticTokens` as the LSP specification requires, but Monaco's
 * client keys semantic token support by `textDocument/semanticTokens/full`.
 */
function toMonacoRegistrations(registrations: Registration[]) {
  return registrations
    .map((registration) =>
      registration.method === "textDocument/semanticTokens"
        ? { ...registration, method: "textDocument/semanticTokens/full" }
        : registration,
    )
    .filter((registration) => monacoCapabilityMethods.has(registration.method));
}

class ConnectionStateValue {
  private readonly listeners = new Set<(state: ConnectionState) => void>();
  private current: ConnectionState = { state: "connecting" };

  public get value() {
    return this.current;
  }

  public set value(state: ConnectionState) {
    this.current = state;
    for (const listener of this.listeners) {
      listener(state);
    }
  }

  public get onChange() {
    return (listener: (state: ConnectionState) => void) => {
      this.listeners.add(listener);
      return { dispose: () => void this.listeners.delete(listener) };
    };
  }
}

/**
 * Connects Monaco's LSP client to the Bicep language server in the compiler worker.
 *
 * Monaco synchronizes every editor model and lowercases document URIs, so this transport only forwards
 * documents that belong to the playground workspace and restores their original URIs. It also answers
 * server requests that Monaco does not implement, exposes playground-specific requests, and replays the
 * session to a restarted compiler worker.
 */
export class LanguageServerConnection implements MessageTransport {
  public readonly state = new ConnectionStateValue();
  private readonly diagnosticsListeners = new Set<DiagnosticsListener>();
  private readonly diagnostics = new Map<string, readonly Diagnostic[]>();
  // Maps the lowercased URIs used by Monaco's LSP client to the workspace document URIs.
  private readonly openDocuments = new Map<string, string>();
  private readonly documentOpenWaiters = new Map<string, Array<() => void>>();
  private readonly pendingClientRequests = new Set<RequestId>();
  private readonly pendingPrivateRequests = new Map<string, PendingRequest>();
  private readonly queuedMessages: JsonRpcMessage[] = [];
  private listener: MessageListener;
  private documentResolver: DocumentResolver | undefined;
  private port: MessagePort | undefined;
  private ready = false;
  private connectionCount = 0;
  private nextPrivateRequestId = 0;
  private initializeParams: unknown;
  private workspaceFiles: Record<string, string> | undefined;

  /**
   * Sets the callback that identifies workspace documents. Monaco models it doesn't resolve, such as
   * the console input and generated template, are hidden from the language server.
   */
  public setDocumentResolver(resolver: DocumentResolver | undefined) {
    this.documentResolver = resolver;
  }

  /**
   * Attaches a newly started language server. Servers after the first are initialized with the
   * original client parameters and receive the current workspace before any queued client messages.
   */
  public connect(port: MessagePort) {
    this.port?.close();
    this.port = port;
    this.ready = false;
    ++this.connectionCount;
    port.addEventListener("message", (event: MessageEvent<JsonRpcMessage>) => {
      if (this.port === port) {
        this.handleServerMessage(event.data);
      }
    });
    port.start();
    this.state.value = { state: "open" };

    if (this.initializeParams === undefined) {
      this.ready = true;
      this.flushQueuedMessages(false);
      return;
    }

    void this.reinitialize(port);
  }

  /**
   * Detaches the current language server and fails the requests that it can no longer answer.
   */
  public disconnect(error: Error) {
    this.port?.close();
    this.port = undefined;
    this.ready = false;

    for (const id of this.pendingClientRequests) {
      this.dispatch({
        jsonrpc: "2.0",
        id,
        error: { code: internalErrorCode, message: error.message },
      });
    }
    this.pendingClientRequests.clear();
    for (const pending of this.pendingPrivateRequests.values()) {
      pending.reject(error);
    }
    this.pendingPrivateRequests.clear();
    this.queuedMessages.length = 0;
  }

  public dispose() {
    this.disconnect(new Error("The Bicep language server was disposed."));
    this.listener = undefined;
    this.diagnosticsListeners.clear();
    this.state.value = { state: "closed", error: undefined };
  }

  /**
   * Gets the compiled template for a workspace document, after Monaco has opened it on the server.
   */
  public async getDeploymentData(uri: string) {
    if (!this.isOpen(uri)) {
      await new Promise<void>((resolve) => {
        const waiters = this.documentOpenWaiters.get(uri) ?? [];
        waiters.push(resolve);
        this.documentOpenWaiters.set(uri, waiters);
      });
    }

    return await this.sendRequest<GetDeploymentDataResponse>(
      getDeploymentDataMethod,
      { textDocument: { uri } },
    );
  }

  /**
   * Mirrors the workspace into the language server's file system. Send this before opening documents
   * so that references between files resolve on the first compilation.
   */
  public setWorkspaceFiles(files: Record<string, string>) {
    this.workspaceFiles = files;
    this.post({
      jsonrpc: "2.0",
      method: setWorkspaceFilesMethod,
      params: { files },
    });
  }

  public onDiagnostics(listener: DiagnosticsListener) {
    this.diagnosticsListeners.add(listener);
    listener(this.diagnostics);
    return { dispose: () => void this.diagnosticsListeners.delete(listener) };
  }

  public setListener(listener: MessageListener) {
    this.listener = listener;
  }

  public async send(message: Message) {
    const clientMessage = message as JsonRpcMessage;
    if (clientMessage.method === undefined) {
      this.post(clientMessage);
      return;
    }

    if (clientMessage.method === "initialize") {
      this.initializeParams = clientMessage.params;
    }

    const serverMessage = this.toServerMessage(clientMessage);
    if (!serverMessage) {
      if (clientMessage.id !== undefined && clientMessage.id !== null) {
        this.dispatch({ jsonrpc: "2.0", id: clientMessage.id, result: null });
      }
      return;
    }

    if (serverMessage.id !== undefined && serverMessage.id !== null) {
      this.pendingClientRequests.add(serverMessage.id);
    }
    this.post(serverMessage);
  }

  public toString() {
    return "BicepLanguageServerConnection";
  }

  private toServerMessage(message: JsonRpcMessage): JsonRpcMessage | undefined {
    const params = message.params as
      { textDocument?: { uri?: string } } | undefined;
    const uri = params?.textDocument?.uri;
    if (uri === undefined) {
      return message;
    }

    let documentUri = this.openDocuments.get(uri);
    if (message.method === "textDocument/didOpen") {
      documentUri = this.documentResolver?.(uri)?.uri;
      if (documentUri !== undefined) {
        this.openDocuments.set(uri, documentUri);
        const waiters = this.documentOpenWaiters.get(documentUri);
        this.documentOpenWaiters.delete(documentUri);
        // Resolve after the didOpen notification is posted so that requests follow it.
        queueMicrotask(() => waiters?.forEach((resolve) => resolve()));
      }
    } else if (message.method === "textDocument/didClose") {
      this.openDocuments.delete(uri);
    }

    if (documentUri === undefined) {
      return undefined;
    }

    const serverParams: Record<string, unknown> = {
      ...params,
      textDocument: { ...params?.textDocument, uri: documentUri },
    };
    if (message.method === "textDocument/didChange") {
      // Monaco always sends incremental changes, but the Bicep language server uses full document
      // synchronization. Full-content changes are valid for any server.
      const text = this.documentResolver?.(uri)?.text;
      if (text === undefined) {
        return undefined;
      }
      serverParams.contentChanges = [{ text }];
    }

    return { ...message, params: serverParams };
  }

  private async reinitialize(port: MessagePort) {
    try {
      await this.sendPrivateRequest(
        "initialize",
        this.initializeParams,
        this.postNow,
      );
      if (this.port !== port) {
        return;
      }

      this.postNow({ jsonrpc: "2.0", method: "initialized", params: {} });
      if (this.workspaceFiles) {
        this.postNow({
          jsonrpc: "2.0",
          method: setWorkspaceFilesMethod,
          params: { files: this.workspaceFiles },
        });
      }
      for (const [modelUri, documentUri] of this.openDocuments) {
        const document = this.documentResolver?.(modelUri);
        if (document) {
          this.postNow({
            jsonrpc: "2.0",
            method: "textDocument/didOpen",
            params: { textDocument: { ...document, uri: documentUri } },
          });
        }
      }

      this.ready = true;
      this.flushQueuedMessages(true);
    } catch (error) {
      if (this.port === port) {
        this.disconnect(
          error instanceof Error
            ? error
            : new Error("The Bicep language server failed to restart."),
        );
      }
    }
  }

  private flushQueuedMessages(workspaceReplayed: boolean) {
    for (const message of this.queuedMessages.splice(0)) {
      // The replayed workspace and documents already include these changes.
      if (
        workspaceReplayed &&
        message.method !== undefined &&
        (documentSyncMethods.has(message.method) ||
          message.method === setWorkspaceFilesMethod)
      ) {
        continue;
      }

      this.postNow(message);
    }
  }

  private sendRequest<TResult>(method: string, params: unknown) {
    return this.sendPrivateRequest(
      method,
      params,
      this.post,
    ) as Promise<TResult>;
  }

  private sendPrivateRequest(
    method: string,
    params: unknown,
    post: (message: JsonRpcMessage) => void,
  ) {
    const id = `${privateRequestIdPrefix}${++this.nextPrivateRequestId}`;

    return new Promise<unknown>((resolve, reject) => {
      this.pendingPrivateRequests.set(id, { resolve, reject });
      post({ jsonrpc: "2.0", id, method, params });
    });
  }

  private readonly post = (message: JsonRpcMessage) => {
    if (this.ready) {
      this.postNow(message);
    } else {
      this.queuedMessages.push(message);
    }
  };

  private readonly postNow = (message: JsonRpcMessage) => {
    this.port?.postMessage(message);
  };

  private handleServerMessage(message: JsonRpcMessage) {
    if (message.method === undefined) {
      this.handleServerResponse(message);
    } else if (message.id !== undefined && message.id !== null) {
      this.handleServerRequest(message);
    } else if (message.method === "textDocument/publishDiagnostics") {
      const { uri, diagnostics } = message.params as {
        uri: string;
        diagnostics: Diagnostic[];
      };
      if (diagnostics.length > 0) {
        this.diagnostics.set(uri, diagnostics);
      } else {
        this.diagnostics.delete(uri);
      }
      for (const listener of this.diagnosticsListeners) {
        listener(this.diagnostics);
      }
      // The server clears diagnostics after Monaco has disposed a closed document's model.
      if (this.isOpen(uri)) {
        this.dispatch(message);
      }
    }
  }

  private handleServerResponse(message: JsonRpcMessage) {
    const id = message.id ?? undefined;
    if (typeof id === "string" && id.startsWith(privateRequestIdPrefix)) {
      const pending = this.pendingPrivateRequests.get(id);
      this.pendingPrivateRequests.delete(id);
      if (message.error) {
        pending?.reject(new Error(message.error.message));
      } else {
        pending?.resolve(message.result);
      }
      return;
    }

    if (id !== undefined) {
      this.pendingClientRequests.delete(id);
    }
    this.dispatch(message);
  }

  private handleServerRequest(message: JsonRpcMessage) {
    // Monaco keeps the capabilities registered by the first server, so a restarted server's registrations are acknowledged here.
    if (
      monacoClientRequests.has(message.method ?? "") &&
      this.connectionCount === 1
    ) {
      this.dispatch(
        message.method === "client/registerCapability"
          ? {
              ...message,
              params: {
                registrations: toMonacoRegistrations(
                  (message.params as { registrations: Registration[] })
                    .registrations,
                ),
              },
            }
          : message.method === "client/unregisterCapability"
            ? {
                ...message,
                params: {
                  // The LSP specification misspells this property.
                  unregisterations: toMonacoRegistrations(
                    (message.params as { unregisterations: Registration[] })
                      .unregisterations,
                  ),
                },
              }
            : message,
      );
      return;
    }

    const result =
      message.method === "workspace/configuration"
        ? (message.params as { items: unknown[] }).items.map(() => null)
        : null;
    this.postNow({ jsonrpc: "2.0", id: message.id, result });
  }

  private isOpen(documentUri: string) {
    return [...this.openDocuments.values()].includes(documentUri);
  }

  private dispatch(message: JsonRpcMessage) {
    this.listener?.(message as Message);
  }
}
