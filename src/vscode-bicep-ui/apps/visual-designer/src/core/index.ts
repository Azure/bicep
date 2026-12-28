// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

export { GraphActionsProvider } from "./components/GraphActionsProvider";
export { useGraphActions } from "./context/GraphActionsContext";
export { useDocumentSync } from "./hooks/use-document-sync";
export { useIsMotionReduced } from "./hooks/use-is-motion-reduced";
export { useSettingsSync } from "./hooks/use-settings-sync";
export {
  canRedoAtom,
  canUndoAtom,
  undoDescriptionAtom,
  redoDescriptionAtom,
  canvasElementAtom,
  documentErrorCountAtom,
  documentUriAtom,
  focusedNodeIdAtom,
  graphDataAtom,
  graphHasNodesAtom,
  graphReceivedAtom,
  isGraphChangeInProgressAtom,
  isColorThemeMatchedSettingAtom,
  isResourceEditingEnabledAtom,
  motionPolicyAtom,
  pendingResourcesAtom,
  restoringModuleIdsAtom,
  selectedNodeIdsAtom,
  selectNodeAtom,
  targetScopeAtom,
} from "./atoms";
export * from "./api";
export type { BicepNodeData } from "./atoms";
export * from "./types";
