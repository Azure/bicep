// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { stripVTControlCharacters } from "node:util";
import { spawnSync } from "cross-spawn";
import { expect } from "vitest";
import { bicepCli } from "./fs";
import { EnvironmentOverrides } from "./liveTestEnvironments";
import { logStdErr } from "./log";

class StdoutAssertionBuilder {
  constructor(private readonly stdout: string) {}

  withStdout(expectedStdout: string | RegExp, stripAnsiCodes?: boolean): void {
    const output = stripAnsiCodes ? stripVTControlCharacters(this.stdout) : this.stdout;
    if (typeof expectedStdout === "string") {
      expect(output).toBe(expectedStdout);
    } else {
      expect(output).toMatch(expectedStdout);
    }
  }

  withStdoutContaining(contents: string, stripAnsiCodes?: boolean): StdoutAssertionBuilder {
    const output = stripAnsiCodes ? stripVTControlCharacters(this.stdout) : this.stdout;
    expect(output).toContain(contents);

    return this;
  }

  withEmptyStdout(): void {
    expect(this.stdout).toHaveLength(0);
  }

  withNonEmptyStdout(): void {
    expect(this.stdout.length).toBeGreaterThan(0);
  }
}

class StderrAssertionBuilder {
  constructor(private readonly stderr: string) {}

  withStderr(expectedStderr: string | RegExp): void {
    if (typeof expectedStderr === "string") {
      expect(this.stderr).toBe(expectedStderr);
    } else {
      expect(this.stderr).toMatch(expectedStderr);
    }
  }

  withNonEmptyStderr(): void {
    expect(this.stderr.length).toBeGreaterThan(0);
  }

  withStderrContaining(contents: string): StderrAssertionBuilder {
    expect(this.stderr).toContain(contents);

    return this;
  }
}

class BicepCommandTestRunner {
  private environmentOverrides: EnvironmentOverrides = {};
  private cwd?: string;

  constructor(private readonly args: string[]) {}

  withEnvironmentOverrides(environmentOverrides: EnvironmentOverrides): BicepCommandTestRunner {
    this.environmentOverrides = environmentOverrides;
    return this;
  }

  withCwd(cwd: string): BicepCommandTestRunner {
    this.cwd = cwd;
    return this;
  }

  shouldSucceed(): StdoutAssertionBuilder {
    const result = this.runCommand();
    logStdErr(result.stderr);

    expect(result.status).toBe(0);

    return new StdoutAssertionBuilder(result.stdout);
  }

  shouldFail(): StderrAssertionBuilder {
    const result = this.runCommand();

    expect(result.status).toBe(1);

    return new StderrAssertionBuilder(result.stderr);
  }

  private runCommand() {
    const result = spawnSync(bicepCli, this.args, {
      stdio: "pipe",
      encoding: "utf-8",
      cwd: this.cwd,
      // overrides take precedence over inherited env vars
      env: { ...process.env, ...this.environmentOverrides },
    });

    expect(result).toBeTruthy();

    if (result.status == null) {
      throw new Error(`Process terminated prematurely. result = ${JSON.stringify(result)}`);
    }

    return result;
  }
}

export function invokingBicepCommand(...args: string[]): BicepCommandTestRunner {
  return new BicepCommandTestRunner(args);
}
