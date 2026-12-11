// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import {
  expect,
  getCompileRequestCount,
  installCompilerRequestTracker,
  openPlayground,
  test,
} from "./fixtures/playground";
import { getQuickstartsLink } from "../../src/quickstarts/quickstarts";

type WorkerResponse = {
  type: "ready" | "result" | "error";
  requestId?: number;
  code?: string;
};

test.describe("compiler worker", () => {
  test("shows retry UI when initialization times out", async ({ page }) => {
    await page.addInitScript(() => {
      const nativeSetTimeout = window.setTimeout.bind(window);
      window.setTimeout = ((
        handler: TimerHandler,
        timeout?: number,
        ...arguments_: unknown[]
      ) =>
        nativeSetTimeout(
          handler,
          timeout === 30_000 ? 50 : timeout,
          ...arguments_,
        )) as typeof window.setTimeout;

      class UnresponsiveWorker extends EventTarget {
        public postMessage(): void {}
        public terminate(): void {}
      }

      Object.defineProperty(window, "Worker", {
        configurable: true,
        value: UnresponsiveWorker,
      });
    });

    await page.goto("/");

    await expect(
      page.getByRole("heading", { name: "Bicep Playground could not start" }),
    ).toBeVisible();
    await expect(page.getByText("took too long to initialize")).toBeVisible();
    await expect(page.getByRole("button", { name: "Retry" })).toBeVisible();
  });

  test("serves language server requests alongside worker operations", async ({
    page,
    playground,
    request,
  }) => {
    test.setTimeout(90_000);
    const sourcePath =
      "microsoft.desktopvirtualization/azure-virtual-desktop-with-fslogix/main.bicep";
    const quickstartsBaseUrl = getQuickstartsLink("");
    const quickstartResponse = await request.get(
      new URL(sourcePath, quickstartsBaseUrl).href,
    );
    expect(quickstartResponse.ok()).toBe(true);

    await expect
      .poll(() =>
        page.evaluate(() =>
          performance
            .getEntriesByType("resource")
            .map((entry) => entry.name)
            .find((name) => name.includes("compiler.worker")),
        ),
      )
      .toBeTruthy();
    const workerUrl = await page.evaluate(
      () =>
        performance
          .getEntriesByType("resource")
          .map((entry) => entry.name)
          .find((name) => name.includes("compiler.worker")) as string,
    );

    await expect(playground.bicepEditor).toBeVisible();
    const results = await page.evaluate(
      ({
        compilerWorkerUrl,
        initialContent,
        initialSourcePath,
        moduleBaseUrl,
      }) =>
        new Promise<{
          workerResponse: WorkerResponse;
          diagnostics: unknown[];
          deploymentData: { templateJson?: string };
        }>((resolve, reject) => {
          const worker = new Worker(compilerWorkerUrl, { type: "module" });
          const channel = new MessageChannel();
          const uri = "file:///workspace/main.bicep";
          const timeout = window.setTimeout(() => {
            worker.terminate();
            reject(
              new Error("Timed out waiting for compiler worker responses."),
            );
          }, 60_000);
          let workerResponse: WorkerResponse | undefined;
          let diagnostics: unknown[] | undefined;
          let deploymentData: { templateJson?: string } | undefined;
          const settle = () => {
            if (workerResponse && diagnostics && deploymentData) {
              window.clearTimeout(timeout);
              worker.terminate();
              resolve({ workerResponse, diagnostics, deploymentData });
            }
          };
          const send = (message: object) =>
            channel.port1.postMessage({ jsonrpc: "2.0", ...message });

          worker.addEventListener("error", (event) => {
            window.clearTimeout(timeout);
            worker.terminate();
            reject(new Error(event.message));
          });
          channel.port1.addEventListener("message", (event) => {
            const message = event.data;
            if (message.id === 1) {
              send({ method: "initialized", params: {} });
              send({
                method: "textDocument/didOpen",
                params: {
                  textDocument: {
                    uri,
                    languageId: "bicep",
                    version: 1,
                    text: "param location string\noutput value string = location\nvar unused = 1",
                  },
                },
              });
              send({
                id: 2,
                method: "bicep/getDeploymentData",
                params: { textDocument: { uri } },
              });
            } else if (message.id === 2) {
              deploymentData = message.result;
              settle();
            } else if (
              message.method === "textDocument/publishDiagnostics" &&
              message.params.uri === uri
            ) {
              diagnostics = message.params.diagnostics;
              settle();
            } else if (message.method && message.id !== undefined) {
              send({ id: message.id, result: null });
            }
          });
          channel.port1.start();
          worker.addEventListener(
            "message",
            (event: MessageEvent<WorkerResponse>) => {
              if (event.data.type === "ready") {
                send({
                  id: 1,
                  method: "initialize",
                  params: { processId: null, rootUri: null, capabilities: {} },
                });
                worker.postMessage({
                  type: "request",
                  requestId: 1,
                  operation: "loadSample",
                  content: initialContent,
                  path: initialSourcePath,
                });
                return;
              }

              workerResponse = event.data;
              settle();
            },
          );
          worker.postMessage(
            {
              type: "initialize",
              frameworkUrl: new URL("_framework/dotnet.js", document.baseURI)
                .href,
              quickstartsBaseUrl: moduleBaseUrl,
              languageServerPort: channel.port2,
            },
            [channel.port2],
          );
        }),
      {
        compilerWorkerUrl: workerUrl,
        initialContent: await quickstartResponse.text(),
        initialSourcePath: sourcePath,
        moduleBaseUrl: quickstartsBaseUrl,
      },
    );

    expect(results.workerResponse).toMatchObject({
      type: "result",
      requestId: 1,
    });
    expect(results.diagnostics).toContainEqual(
      expect.objectContaining({ code: "no-unused-vars" }),
    );
    expect(results.deploymentData.templateJson).toContain(
      '"value": "[parameters(\'location\')]"',
    );
  });

  test("recovers once after a post-start crash", async ({ page }) => {
    test.setTimeout(90_000);
    await installCompilerRequestTracker(page);
    await page.addInitScript(() => {
      const NativeWorker = window.Worker;
      const workers: Worker[] = [];

      class TrackedWorker extends NativeWorker {
        public constructor(scriptUrl: string | URL, options?: WorkerOptions) {
          super(scriptUrl, options);

          if (scriptUrl.toString().includes("compiler.worker")) {
            workers.push(this);
          }
        }
      }

      Object.defineProperties(window, {
        __playgroundWorkers: {
          value: workers,
        },
        Worker: {
          configurable: true,
          value: TrackedWorker,
        },
      });
    });
    const playground = await openPlayground(page);
    const slowSource = Array.from(
      { length: 1_000 },
      (_, index) => `var value${index} = ${index}`,
    ).join("\n");
    await playground.replaceEditorText(playground.bicepEditor, slowSource);
    await expect.poll(() => getCompileRequestCount(page)).toBeGreaterThan(0);

    await page.evaluate(() => {
      const workers = (
        window as typeof window & { __playgroundWorkers: Worker[] }
      ).__playgroundWorkers;
      workers[0]?.dispatchEvent(
        new ErrorEvent("error", {
          cancelable: true,
          message: "Simulated compiler worker crash.",
        }),
      );
    });

    await expect
      .poll(() =>
        page.evaluate(
          () =>
            (window as typeof window & { __playgroundWorkers: Worker[] })
              .__playgroundWorkers.length,
        ),
      )
      .toBe(2);

    await playground.replaceEditorText(
      playground.bicepEditor,
      "param recovered string = 'yes'",
    );
    await expect
      .poll(() => playground.readEditorText(playground.armTemplate))
      .toContain('"defaultValue": "yes"');
  });
});
