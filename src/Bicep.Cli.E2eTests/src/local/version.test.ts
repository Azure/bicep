// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { spawnSync } from "node:child_process";
import { randomUUID } from "node:crypto";
import { copyFileSync, unlinkSync } from "node:fs";
import path from "path";
import { describe, expect, it } from "vitest";
import { invokingBicepCommand } from "../utils/command";
import { bicepCli } from "../utils/fs";

describe("bicep --version", () => {
  it("should output version information", () => {
    invokingBicepCommand("--version").shouldSucceed().withNonEmptyStdout();
  });

  it.each([
    ["--version", "Bicep CLI version"],
    ["--help", "Bicep CLI"],
  ])("should support %s when downloaded to a hidden executable", (option, expectedOutput) => {
    const executablePath = path.join(path.dirname(bicepCli), `.bicep-download-${randomUUID()}`);
    copyFileSync(bicepCli, executablePath);

    try {
      const result = spawnSync(executablePath, [option], { encoding: "utf-8" });

      expect(result.error).toBeUndefined();
      expect(result).toMatchObject({ status: 0, stderr: "" });
      expect(result.stdout).toContain(expectedOutput);
    } finally {
      unlinkSync(executablePath);
    }
  });
});
