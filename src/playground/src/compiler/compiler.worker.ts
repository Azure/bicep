// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
import {
  CompilerRequest,
  CompilerResponse,
  CompilerResult,
} from "./compiler-protocol";

type WorkerMethods = {
  ResetConsole(): string;
  EvaluateConsole(content: string, sessionId: string): string;
  LoadSample(path: string, content: string): Promise<string>;
  Decompile(content: string): Promise<string>;
  StartLanguageServer(): Promise<void>;
  SendLanguageServerMessage(message: string): void;
};

type AssemblyExports = {
  Bicep: {
    Wasm: {
      WorkerInterop: WorkerMethods;
    };
  };
};

type DotnetRuntime = {
  getAssemblyExports(assemblyName: string): Promise<AssemblyExports>;
  getConfig(): {
    mainAssemblyName: string;
  };
  setModuleImports(moduleName: string, imports: Record<string, unknown>): void;
};

type DotnetModule = {
  dotnet: {
    create(): Promise<DotnetRuntime>;
  };
};

let workerMethods: WorkerMethods | undefined;
const requestQueue: Array<Extract<CompilerRequest, { type: "request" }>> = [];
let processingRequests = false;

self.addEventListener("message", (event: MessageEvent<CompilerRequest>) => {
  handleMessage(event.data);
});

function handleMessage(request: CompilerRequest) {
  if (request.type === "initialize") {
    void initialize(
      request.frameworkUrl,
      request.quickstartsBaseUrl,
      request.languageServerPort,
    );
    return;
  }

  enqueueRequest(request);
}

function enqueueRequest(
  request: Extract<CompilerRequest, { type: "request" }>,
) {
  requestQueue.push(request);
  void processRequestQueue();
}

async function processRequestQueue() {
  if (processingRequests) {
    return;
  }

  processingRequests = true;

  try {
    let request = requestQueue.shift();
    while (request) {
      await processRequest(request);
      request = requestQueue.shift();
    }
  } finally {
    processingRequests = false;
  }
}

async function processRequest(
  request: Extract<CompilerRequest, { type: "request" }>,
) {
  if (!workerMethods) {
    postResponse({
      type: "error",
      requestId: request.requestId,
      message: "The Bicep compiler worker is not initialized.",
    });
    return;
  }

  try {
    let result: CompilerResult;

    switch (request.operation) {
      case "resetConsole":
        result = JSON.parse(workerMethods.ResetConsole()) as string;
        break;
      case "evaluateConsole":
        result = JSON.parse(
          workerMethods.EvaluateConsole(request.content, request.sessionId),
        ) as CompilerResult;
        break;
      case "loadSample":
        result = JSON.parse(
          await workerMethods.LoadSample(request.path, request.content),
        ) as CompilerResult;
        break;
      case "decompile":
        result = JSON.parse(
          await workerMethods.Decompile(request.content),
        ) as CompilerResult;
        break;
    }

    postResponse({
      type: "result",
      requestId: request.requestId,
      result,
    });
  } catch (error) {
    postResponse({
      type: "error",
      requestId: request.requestId,
      message:
        error instanceof Error ? error.message : "The compiler request failed.",
    });
  }
}

async function initialize(
  frameworkUrl: string,
  quickstartsBaseUrl: string,
  languageServerPort: MessagePort,
) {
  try {
    const { dotnet } = (await import(
      /* @vite-ignore */ frameworkUrl
    )) as DotnetModule;
    const runtime = await dotnet.create();

    runtime.setModuleImports("bicepWorker", {
      loadQuickstart: async (filePath: string) => {
        const response = await fetch(new URL(filePath, quickstartsBaseUrl));

        return response.ok ? await response.text() : null;
      },
      sendLanguageServerMessage: (message: string) => {
        languageServerPort.postMessage(JSON.parse(message));
      },
    });

    const config = runtime.getConfig();
    const exports = await runtime.getAssemblyExports(config.mainAssemblyName);
    const methods = exports.Bicep.Wasm.WorkerInterop;
    workerMethods = methods;

    methods.StartLanguageServer().catch((error: unknown) => {
      // Surface the failure as a worker error so that the client restarts the worker.
      setTimeout(() => {
        throw error instanceof Error
          ? error
          : new Error("The Bicep language server stopped unexpectedly.");
      });
    });
    languageServerPort.addEventListener("message", (event: MessageEvent) => {
      methods.SendLanguageServerMessage(JSON.stringify(event.data));
    });
    languageServerPort.start();

    postResponse({ type: "ready" });
  } catch (error) {
    postResponse({
      type: "error",
      message:
        error instanceof Error
          ? error.message
          : "The Bicep compiler worker failed to start.",
    });
  }
}

function postResponse(response: CompilerResponse) {
  self.postMessage(response);
}
