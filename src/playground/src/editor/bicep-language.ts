// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import { editor, languages, Uri } from "monaco-editor/editor/editor.api";
import { MonacoLspClient } from "monaco-editor/lsp";
import { BicepLanguage } from "../../../monarch/src/bicep";
import type { LanguageServerConnection } from "../language-server/language-server-connection";

// Matches Bicep.Wasm's SetWorkspaceFilesHandler.WorkspaceRootPath.
const workspaceRootPath = "/workspace/";
const bicepLanguageId = "bicep";
// Matches Bicep.Core's LanguageConstants.ParamsLanguageId.
const bicepParamsLanguageId = "bicep-params";

export function getWorkspaceUri(path: string): Uri {
  return Uri.from({ scheme: "file", path: `${workspaceRootPath}${path}` });
}

export function getWorkspacePath(uri: Uri): string | undefined {
  return uri.scheme === "file" && uri.path.startsWith(workspaceRootPath)
    ? uri.path.substring(workspaceRootPath.length)
    : undefined;
}

export function getLanguageId(path: string): string {
  if (path.endsWith(".bicep")) {
    return bicepLanguageId;
  }

  if (path.endsWith(".bicepparam")) {
    return bicepParamsLanguageId;
  }

  return path.endsWith(".json") ? "json" : "plaintext";
}

/**
 * Registers the Bicep languages and connects Monaco's LSP client to the Bicep language server.
 * Only models in the playground workspace are synchronized with the server.
 */
export function registerBicep(connection: LanguageServerConnection) {
  const registrations = [bicepLanguageId, bicepParamsLanguageId].flatMap(
    (id) => {
      languages.register({ id, aliases: [id] });
      return [languages.setMonarchTokensProvider(id, BicepLanguage)];
    },
  );

  connection.setDocumentResolver((uri) => {
    const model = editor
      .getModels()
      .find(
        (candidate) =>
          candidate.uri.toString(true).toLowerCase() === uri.toLowerCase(),
      );
    if (!model || getWorkspacePath(model.uri) === undefined) {
      return undefined;
    }

    return {
      uri: model.uri.toString(),
      languageId: model.getLanguageId(),
      version: model.getVersionId(),
      text: model.getValue(),
    };
  });

  // The client registers its editor features globally and has no disposal API.
  new MonacoLspClient(connection);

  return {
    dispose: () => {
      connection.setDocumentResolver(undefined);
      for (const registration of registrations) {
        registration.dispose();
      }
    },
  };
}
