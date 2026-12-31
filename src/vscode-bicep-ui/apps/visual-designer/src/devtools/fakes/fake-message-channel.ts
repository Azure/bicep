// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type {
  MessageArgs,
  NotificationDescriptor,
  RequestDescriptor,
  WebviewMessageChannelApi,
  WebviewNotificationCallback,
  WebviewNotificationMessage,
} from "@vscode-bicep-ui/messaging";
import type {
  CreateResourceParams,
  CreateResourceResult,
  GetGraphParams,
  GetGraphResult,
  LayoutGraphParams,
  MotionPolicy,
  ReplaySourceStepParams,
  ReplaySourceStepResult,
  RestoreModuleParams,
  RestoreModuleResult,
  Settings,
  SourceStepReference,
  TargetScope,
} from "@/core";
import type { ListResourceTypesParams, ListResourceTypesResult } from "@/features/palette";
import type { SampleGraph, SampleGraphNode } from "./sample-graphs";

// The fake host implements the whole protocol, so it is the one legitimate consumer of the core's
// and every feature's `api` surface.
import {
  createResource,
  documentDidChange,
  getGraph,
  layoutGraph as layoutGraphRequest,
  ready,
  replaySourceStep,
  restoreModule,
  revealNode,
  settingsDidChange,
} from "@/core";
import { getResourceTypeVersions, listResourceTypes } from "@/features/palette";
import { showProblems } from "@/features/status";
import { getGraphRevision, layoutGraph, toGraph } from "./fake-graph";
import { MODULE_GRAPH } from "./sample-graphs";
import { getCatalogDelayMs, getSampleApiVersions, getSampleResourceTypes } from "./sample-resource-types";

const FAKE_FILE_PATH = "file:///main.bicep";

/** The `motionPolicy` query parameter, which defaults to animating so tests do not depend on the OS setting. */
function readMotionPolicy(value: string | null): MotionPolicy {
  return value === "reduce" || value === "system" ? value : "animate";
}

/**
 * A fake message channel that simulates the VS Code extension host for dev-mode usage.
 * Graph changes are announced with `document/didChange`; the webview then pulls the graph
 * and its layout through the same request flow used in production.
 */
export class FakeMessageChannel implements WebviewMessageChannelApi {
  /** Resources created through the designer, keyed by operation ID, and whether each is currently in source. */
  private readonly createdResources = new Map<string, { node: SampleGraphNode; isInSource: boolean }>();
  private catalogRevision = 0;
  private versionRequestCount = 0;
  private restoreAttemptCount = 0;
  private targetScope: TargetScope = "resourceGroup";
  private colorThemeMatched = new URLSearchParams(window.location.search).get("matchColorTheme") === "true";
  private resourceEditingEnabled = new URLSearchParams(window.location.search).get("resourceEditing") !== "false";
  private motionPolicy: MotionPolicy = readMotionPolicy(
    new URLSearchParams(window.location.search).get("motionPolicy"),
  );
  /** Set by `skipGraphUpdateAfterUndo`: graph updates omit an undone creation until the graph changes again. */
  private isWithholdingUndoneRemoval = false;
  private readonly notificationSubscriptions: Record<string, Set<WebviewNotificationCallback>> = {};
  private readonly onWindowMessage = (event: MessageEvent) => {
    if (
      typeof event.data === "object" &&
      event.data !== null &&
      "method" in event.data &&
      typeof event.data.method === "string"
    ) {
      this.dispatchNotification(event.data.method, "params" in event.data ? event.data.params : undefined);
    }
  };

  constructor() {
    const params = new URLSearchParams(window.location.search);
    const scope = params.get("targetScope");
    if (scope === "subscription" || scope === "managementGroup" || scope === "tenant") {
      this.targetScope = scope;
    }
    window.addEventListener("message", this.onWindowMessage);
  }

  revive() {
    window.addEventListener("message", this.onWindowMessage);
  }

  dispose() {
    window.removeEventListener("message", this.onWindowMessage);
  }

  sendRequest<T>(requestMessage: { method: string; params?: unknown }): Promise<T> {
    const catalogId = `dev-catalog-${this.catalogRevision}-${this.targetScope}`;
    if (requestMessage.method === listResourceTypes.method) {
      const { knownCatalogId } = (requestMessage.params ?? {}) as ListResourceTypesParams;
      const result: ListResourceTypesResult = {
        catalogId,
        resourceTypes:
          knownCatalogId === catalogId ? null : getSampleResourceTypes(this.catalogRevision, this.targetScope),
      };

      return new Promise<T>((resolve) => {
        setTimeout(() => resolve(result as T), getCatalogDelayMs(200));
      });
    }
    if (requestMessage.method === getResourceTypeVersions.method) {
      const { fullyQualifiedType } = requestMessage.params as { fullyQualifiedType: string };
      const params = new URLSearchParams(window.location.search);
      const shouldFail = this.versionRequestCount++ < Number(params.get("versionFailures") ?? 0);
      const delay = Number(params.get("versionsDelay") ?? 200);
      return new Promise<T>((resolve, reject) => {
        setTimeout(
          () => {
            if (shouldFail) {
              reject(new Error("Failed to load API versions."));
            } else {
              resolve({ catalogId, apiVersions: getSampleApiVersions(fullyQualifiedType, this.catalogRevision) } as T);
            }
          },
          Number.isFinite(delay) && delay >= 0 ? delay : 200,
        );
      });
    }

    if (requestMessage.method === getGraph.method) {
      const { sourceSteps } = requestMessage.params as GetGraphParams;
      const isWithholding =
        this.isWithholdingUndoneRemoval ||
        (new URLSearchParams(window.location.search).get("withholdGraphUpdatesAfterCreation") === "true" &&
          [...this.createdResources.values()].some((creation) => creation.isInSource));
      if (!isWithholding) {
        this.servedGraph = this.currentGraph;
      }

      const graph = toGraph(this.servedGraph);

      return Promise.resolve({
        graph,
        revision: getGraphRevision(graph),
        targetScope: this.servedGraph ? this.targetScope : null,
        errorCount: this.servedGraph?.errorCount ?? 0,
        replayableSourceSteps: sourceSteps.filter((step) => this.canReplay(step)),
      } satisfies GetGraphResult as T);
    }

    if (requestMessage.method === layoutGraphRequest.method) {
      const { graph, revision } = requestMessage.params as LayoutGraphParams;
      // Read when the host answers, so a layout held open by `layoutDelay` sees later graph changes.
      const answer = () => layoutGraph(graph, revision, this.servedGraph) as T;
      const delay = Number(new URLSearchParams(window.location.search).get("layoutDelay") ?? 0);

      return Number.isFinite(delay) && delay > 0
        ? new Promise<T>((resolve) => setTimeout(() => resolve(answer()), delay))
        : Promise.resolve(answer());
    }
    if (requestMessage.method === createResource.method) {
      // Like the extension, which rechecks the setting before applying an edit.
      if (!this.resourceEditingEnabled) {
        return Promise.reject({ code: "editingDisabled", message: "Resource editing is disabled." });
      }
      const request = requestMessage.params as CreateResourceParams;
      if (this.createdResources.has(request.operationId)) {
        return Promise.reject({ code: "duplicateOperation", message: "This creation was already applied." });
      }
      window.dispatchEvent(new CustomEvent("dev-resource-create", { detail: request.resourceType }));
      const current = this.currentGraph ?? { nodes: [], edges: [], errorCount: 0 };
      const baseName = request.resourceType.fullyQualifiedType.split("/").slice(-1)[0]?.replace(/s$/, "") ?? "resource";
      let symbolicName = baseName.charAt(0).toLocaleLowerCase() + baseName.slice(1);
      let suffix = 1;
      const existingIds = new Set(current.nodes.map((node) => node.id));
      while (existingIds.has(symbolicName)) {
        symbolicName = `${baseName}${suffix}`;
        suffix++;
      }

      const createDelay = Number(new URLSearchParams(window.location.search).get("createDelay") ?? 300);

      return new Promise<T>((resolve) => {
        setTimeout(() => {
          const node: SampleGraphNode = {
            id: symbolicName,
            type: request.resourceType.fullyQualifiedType,
            isCollection: false,
            hasChildren: false,
            hasError: true,
          };
          this.pushGraph({
            ...current,
            nodes: [...current.nodes, node],
          });
          this.createdResources.set(request.operationId, { node, isInSource: true });

          resolve({
            version: 1,
            operationId: request.operationId,
            expectedNodeId: symbolicName,
            unresolvedRequiredProperties: ["name"],
          } satisfies CreateResourceResult as T);
        }, createDelay);
      });
    }

    if (requestMessage.method === replaySourceStep.method) {
      const request = requestMessage.params as ReplaySourceStepParams;
      const creation = this.createdResources.get(request.operationId);
      const isUndo = request.direction === "undo";
      const current = this.currentGraph;
      if (!creation || !current || !this.canReplay(request)) {
        return Promise.reject({ code: "replayUnavailable", message: "The graph changed outside the designer." });
      }

      this.pushGraph({
        ...current,
        nodes: isUndo
          ? current.nodes.filter((node) => node.id !== creation.node.id)
          : [...current.nodes, creation.node],
      });
      creation.isInSource = !isUndo;
      this.isWithholdingUndoneRemoval =
        isUndo && new URLSearchParams(window.location.search).get("skipGraphUpdateAfterUndo") === "true";
      const result = {
        version: 1,
        operationId: request.operationId,
        direction: request.direction,
      } satisfies ReplaySourceStepResult as T;
      const delay = Number(new URLSearchParams(window.location.search).get("replayDelay") ?? 0);
      return delay > 0
        ? new Promise<T>((resolve) => setTimeout(() => resolve(result), delay))
        : Promise.resolve(result);
    }

    if (requestMessage.method === restoreModule.method) {
      const { nodeId } = requestMessage.params as RestoreModuleParams;
      const params = new URLSearchParams(window.location.search);
      const delay = Number(params.get("restoreDelay") ?? 300);

      // `restoreFailures` makes that many restores fail first, so a test can retry.
      const fails = this.restoreAttemptCount++ < Number(params.get("restoreFailures") ?? 0);

      return new Promise<T>((resolve) => {
        setTimeout(() => resolve(this.restoreModule(nodeId, fails) as T), delay);
      });
    }

    return Promise.reject(new Error(`FakeMessageChannel does not support request: ${requestMessage.method}`));
  }

  /**
   * Like the language server, fill the "module cache" without announcing a document change: the designer fetches
   * the graph itself once the restore settles. A sample module supplies its children, or reports an error and can be
   * restored again.
   */
  private restoreModule(nodeId: string, fails: boolean): RestoreModuleResult {
    const current = this.currentGraph;
    const module = current?.nodes.find((node) => node.id === nodeId);
    if (!current || !module?.restoredSubgraph) {
      return { restored: false };
    }

    const subgraph = module.restoredSubgraph;
    this.currentGraph = fails
      ? {
          ...current,
          nodes: current.nodes.map((node) =>
            node.id === nodeId
              ? { ...module, sourceStatus: "error", sourceError: `Unable to restore the module "${nodeId}".` }
              : node,
          ),
        }
      : {
          ...current,
          nodes: [
            ...current.nodes.map((node) =>
              node.id === nodeId
                ? {
                    ...module,
                    hasChildren: true,
                    sourceStatus: undefined,
                    sourceError: undefined,
                    restoredSubgraph: undefined,
                  }
                : node,
            ),
            ...subgraph.nodes,
          ],
          edges: [...current.edges, ...subgraph.edges],
        };

    return { restored: !fails };
  }

  /** The last graph pushed, so mutations can build on top of it. */
  private currentGraph: SampleGraph | null = null;

  /** The graph last returned by `graph/get`, which lags `currentGraph` while an update is withheld. */
  private servedGraph: SampleGraph | null = null;

  /** Like the language server: undo needs the created node present, redo needs its id to be free. */
  private canReplay({ operationId, direction }: SourceStepReference): boolean {
    // Simulates the created declarations having been edited in the Bicep file.
    if (new URLSearchParams(window.location.search).get("sourceReplay") === "unavailable") {
      return false;
    }

    const creation = this.createdResources.get(operationId);
    const isUndo = direction === "undo";
    const isInGraph = this.currentGraph?.nodes.some((node) => node.id === creation?.node.id) ?? false;
    return creation !== undefined && creation.isInSource === isUndo && isInGraph === isUndo;
  }

  sendNotification(notificationMessage: WebviewNotificationMessage) {
    if (notificationMessage.method === ready.method) {
      this.sendSettings();
      // Simulate async response from the extension host: after a short delay, or `initialGraphDelay`, present the
      // sample deployment graph.
      const delay = Number(new URLSearchParams(window.location.search).get("initialGraphDelay") ?? 50);
      setTimeout(
        () => {
          this.pushGraph(MODULE_GRAPH);
        },
        Number.isFinite(delay) && delay >= 0 ? delay : 50,
      );
    } else if (notificationMessage.method === revealNode.method) {
      // The real host would resolve the node's source location via the language server and reveal it.
      console.log("[FakeMessageChannel] revealNode:", notificationMessage.params);
    } else if (notificationMessage.method === showProblems.method) {
      console.log("[FakeMessageChannel] showProblems: would open VS Code Problems panel");
    }
  }

  request<TParams, TResult>(
    descriptor: RequestDescriptor<TParams, TResult>,
    ...args: MessageArgs<TParams>
  ): Promise<TResult> {
    return this.sendRequest<TResult>({ method: descriptor.method, params: args[0] });
  }

  notify<TParams>(descriptor: NotificationDescriptor<TParams>, ...args: MessageArgs<TParams>): void {
    this.sendNotification({ method: descriptor.method, params: args[0] });
  }

  setState<T>(state: T): T {
    return state;
  }

  /** Returns the most recently pushed graph (for mutations). */
  getCurrentGraph(): SampleGraph | null {
    return this.currentGraph;
  }

  getTargetScope(): TargetScope {
    return this.targetScope;
  }

  setTargetScope(scope: TargetScope) {
    this.targetScope = scope;
    this.pushGraph(this.currentGraph);
  }

  changeCatalog() {
    this.catalogRevision++;
    this.pushGraph(this.currentGraph);
  }

  isColorThemeMatched(): boolean {
    return this.colorThemeMatched;
  }

  /** Simulate changing `bicep.visualizer.matchColorTheme`. */
  setColorThemeMatched(matched: boolean) {
    this.colorThemeMatched = matched;
    this.sendSettings();
  }

  isResourceEditingEnabled(): boolean {
    return this.resourceEditingEnabled;
  }

  /** Simulate changing `bicep.experimental.visualizer.enableResourceEditing`. */
  setResourceEditingEnabled(enabled: boolean) {
    this.resourceEditingEnabled = enabled;
    this.sendSettings();
  }

  getMotionPolicy(): MotionPolicy {
    return this.motionPolicy;
  }

  /** Simulate a change of the effective motion policy. */
  setMotionPolicy(motionPolicy: MotionPolicy) {
    this.motionPolicy = motionPolicy;
    this.sendSettings();
  }

  private sendSettings() {
    this.dispatchNotification(settingsDidChange.method, {
      motionPolicy: this.motionPolicy,
      isResourceEditingEnabled: this.resourceEditingEnabled,
      isColorThemeMatched: this.colorThemeMatched,
    } satisfies Settings);
  }

  /** Simulate the extension host announcing that the graph may have changed. */
  pushGraph(graph: SampleGraph | null) {
    this.currentGraph = graph;
    this.isWithholdingUndoneRemoval = false;
    this.dispatchNotification(documentDidChange.method, {
      documentUri: FAKE_FILE_PATH,
    });

    // `backgroundRestore` simulates the language server restoring the modules a document references on its own,
    // then recompiling it, which announces a change.
    const backgroundRestoreDelay = Number(new URLSearchParams(window.location.search).get("backgroundRestore"));
    const restorableIds = graph?.nodes.filter((node) => node.restoredSubgraph).map((node) => node.id) ?? [];
    if (backgroundRestoreDelay > 0 && restorableIds.length > 0) {
      setTimeout(() => {
        restorableIds.forEach((nodeId) => this.restoreModule(nodeId, false));
        this.pushGraph(this.currentGraph);
      }, backgroundRestoreDelay);
    }
  }

  subscribeToNotification(method: string, callback: WebviewNotificationCallback) {
    this.notificationSubscriptions[method] ??= new Set();
    this.notificationSubscriptions[method].add(callback);
  }

  unsubscribeFromNotification(method: string, callback: WebviewNotificationCallback) {
    this.notificationSubscriptions[method]?.delete(callback);
  }

  private dispatchNotification(method: string, params: unknown) {
    const callbacks = this.notificationSubscriptions[method];
    if (callbacks) {
      for (const callback of callbacks) {
        callback(params);
      }
    }
  }
}
