// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { describe, expect, it } from "vitest";
import { Example } from "./example";

describe("msbuild", () => {
  it("should build and clean project with single Bicep file", () => {
    const example = new Example("simple");
    example.cleanProjectDir();

    const buildResult = example.build();
    expect(buildResult.stderr).toBe("");
    const templateRelativePath = "bin/Debug/net472/empty.json";
    example.expectTemplate(templateRelativePath);
    const skippedFileRelativePath = "bin/Debug/net472/skip.json";
    example.expectNoFile(skippedFileRelativePath);

    const cleanResult = example.clean();
    expect(cleanResult.stderr).toBe("");
    example.expectNoFile(templateRelativePath);

    example.cleanProjectDir();

    const publishResult = example.publish(null);
    expect(publishResult.stderr).toBe("");

    // both build and publish outputs should be present
    example.expectTemplate(templateRelativePath);
    example.expectTemplate("bin/Debug/net472/publish/empty.json");

    // skipped file must not be present in either build or publish output directory
    example.expectNoFile(skippedFileRelativePath);
    example.expectNoFile("bin/Debug/net472/publish/skip.json");
  });

  it.each([
    { useRpc: true, task: "BicepRpcCompile", otherTask: "Bicep" },
    { useRpc: false, task: "Bicep", otherTask: "BicepRpcCompile" },
    { useRpc: undefined, task: "Bicep", otherTask: "BicepRpcCompile" },
  ])("should compile using the $task task (BicepBatchCompilation=$useRpc)", ({ useRpc, task, otherTask }) => {
    const example = new Example("simple");
    example.cleanProjectDir();

    // MSBuild logs which tasks are executed at detailed verbosity
    const result = example.build(true, [
      "-v:d",
      ...(useRpc === undefined ? [] : [`/p:BicepBatchCompilation=${useRpc}`]),
    ]);

    expect(result.stdout).toContain(`Using "${task}" task from assembly`);
    expect(result.stdout).not.toContain(`Using "${otherTask}" task from assembly`);
    example.expectTemplate("bin/Debug/net472/empty.json");
  });
});
