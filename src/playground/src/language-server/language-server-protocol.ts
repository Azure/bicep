// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

// Implemented by Bicep.LangServer's GetDeploymentDataHandler.
export const getDeploymentDataMethod = "bicep/getDeploymentData";

// Implemented by Bicep.Wasm's SetWorkspaceFilesHandler.
export const setWorkspaceFilesMethod = "bicepPlayground/setWorkspaceFiles";

export type GetDeploymentDataResponse = {
  localDeployEnabled: boolean;
  templateJson?: string | null;
  parametersJson?: string | null;
  errorMessage?: string | null;
};

export type Position = { line: number; character: number };

export type Diagnostic = {
  range: { start: Position; end: Position };
  severity?: 1 | 2 | 3 | 4;
  code?: number | string;
  message: string;
};

export type LanguageServerDocument = {
  uri: string;
  languageId: string;
  version: number;
  text: string;
};
