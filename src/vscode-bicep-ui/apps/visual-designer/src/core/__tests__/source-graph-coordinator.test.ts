// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { describe, expect, it, vi } from "vitest";
import { SourceGraphCoordinator } from "../source-graph-coordinator";

describe("SourceGraphCoordinator", () => {
  it("coalesces notifications during a fetch and publishes only the latest result", async () => {
    const stale = Promise.withResolvers<string>();
    const fetchUpdate = vi.fn(async () => "current").mockImplementationOnce(() => stale.promise);
    const applyUpdate = vi.fn();
    const coordinator = new SourceGraphCoordinator({ fetchUpdate, applyUpdate });
    const first = coordinator.requestUpdate();
    const second = coordinator.requestUpdate();
    const third = coordinator.requestUpdate();
    stale.resolve("stale");
    await Promise.all([first, second, third]);
    expect(fetchUpdate).toHaveBeenCalledTimes(2);
    expect(applyUpdate).toHaveBeenCalledExactlyOnceWith("current");
  });

  it("discards a stale scope before the debounce delay expires", async () => {
    const applyUpdate = vi.fn();
    const coordinator = new SourceGraphCoordinator({
      fetchUpdate: vi.fn(async () => "tenant").mockResolvedValueOnce("subscription"),
      applyUpdate,
    });
    const first = coordinator.requestUpdate();
    coordinator.invalidateUpdate();
    await first;
    expect(applyUpdate).toHaveBeenCalledExactlyOnceWith("tenant");
  });

  it("refetches after an edit rather than publishing a response that overlapped it", async () => {
    const fetch = Promise.withResolvers<string>();
    const applyUpdate = vi.fn();
    const coordinator = new SourceGraphCoordinator({
      fetchUpdate: vi.fn(async () => "edited").mockImplementationOnce(() => fetch.promise),
      applyUpdate,
    });
    const pending = coordinator.requestUpdate();
    const mutation = coordinator.runMutation(async () => {
      fetch.resolve("stale");
      await Promise.resolve();
      expect(applyUpdate).not.toHaveBeenCalled();
    });
    await Promise.all([pending, mutation]);
    expect(applyUpdate).toHaveBeenCalledExactlyOnceWith("edited");
  });

  it("reconciles after a failed edit before starting the next one", async () => {
    const order: string[] = [];
    const coordinator = new SourceGraphCoordinator({
      fetchUpdate: async () => "apply",
      applyUpdate: (result) => {
        order.push(result);
      },
    });
    const failed = coordinator.runMutation(async () => {
      order.push("first");
      throw new Error("edit rejected");
    });
    const next = coordinator.runMutation(async () => {
      order.push("second");
    });
    await expect(failed).rejects.toThrow("edit rejected");
    await next;
    expect(order).toEqual(["first", "apply", "second", "apply"]);
  });

  it("releases a waiting reset when the fetch fails", async () => {
    const coordinator = new SourceGraphCoordinator({
      fetchUpdate: async () => {
        throw new Error("host unavailable");
      },
      applyUpdate: vi.fn(),
    });
    const update = coordinator.requestUpdate();
    const reset = coordinator.whenIdle();
    await expect(update).rejects.toThrow("host unavailable");
    await reset;
  });
});
