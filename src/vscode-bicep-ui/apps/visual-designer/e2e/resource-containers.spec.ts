// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Page } from "@playwright/test";

import { expect, test } from "@playwright/test";
import { clickNodeToolbarButton, loadSampleGraph, openVisualDesigner, waitForStableNodePosition } from "./fixtures";

test.describe("Resource containers", () => {
  async function expectMonitoringToExpandInPlace(page: Page) {
    const monitoring = page.locator('[data-node-id="monitoring"]');
    const center = () =>
      monitoring.evaluate((element) => {
        const { x, y, width, height } = element.getBoundingClientRect();
        return { x: x + width / 2, y: y + height / 2 };
      });
    const before = await center();
    await clickNodeToolbarButton(page, "monitoring", "Expand module monitoring");
    await expect(monitoring).toHaveAttribute("data-node-kind", "compound");
    await waitForStableNodePosition(page, "monitoring");
    const after = await center();
    expect(after.x).toBeCloseTo(before.x, 0);
    expect(after.y).toBeCloseTo(before.y, 0);
  }

  test("monitoring expands in place after reset when its children have already been shown", async ({ page }) => {
    await openVisualDesigner(page, { motionPolicy: "reduce" });
    await loadSampleGraph(page, "resourceContainers");
    await page.getByRole("button", { name: "Hide dev panel" }).click();
    await clickNodeToolbarButton(page, "monitoring", "Collapse module monitoring");
    const monitoring = page.locator('[data-node-id="monitoring"]');
    await expect(monitoring).toHaveAttribute("data-node-kind", "atomic");
    await page.getByTestId("control-reset-layout").click();
    await waitForStableNodePosition(page, "monitoring");
    const frame = await page.locator('[data-node-id="vnet"]').boundingBox();
    const module = await monitoring.boundingBox();
    if (!frame || !module) throw new Error("Expected both the network and monitoring module on the canvas.");
    expect(module.x).toBeGreaterThan(frame.x + frame.width);
    expect(module.y).toBeGreaterThan(frame.y + frame.height);

    await expectMonitoringToExpandInPlace(page);
  });

  test("monitoring expands in place when its children first arrive hidden", async ({ page }) => {
    await openVisualDesigner(page, { motionPolicy: "reduce" });
    await loadSampleGraph(page, "remote");
    await loadSampleGraph(page, "resourceContainers");
    await page.getByRole("button", { name: "Hide dev panel" }).click();
    const monitoring = page.locator('[data-node-id="monitoring"]');
    await expect(monitoring).toHaveAttribute("data-node-kind", "atomic");
    await expectMonitoringToExpandInPlace(page);
  });

  test("draws a resource around its child resources, with its type in the header", async ({ page }) => {
    await openVisualDesigner(page);
    await loadSampleGraph(page, "resourceContainers");

    const vnet = page.locator('[data-node-id="vnet"]');
    await expect(vnet).toHaveAttribute("data-node-kind", "compound");
    await expect(vnet).toContainText("Virtual Networks");
    await expect(page.locator('[data-node-id="subnetApp"]')).toBeVisible();
    // A resource with nothing inside it stays an ordinary node, with no toggle.
    await expect(page.locator('[data-node-id="vm"]')).toHaveAttribute("data-node-kind", "atomic");
    await expect(page.getByRole("button", { name: /resource vm$/ })).toHaveCount(0);
    // The dependency crossing into the container is drawn.
    await expect(page.locator('[data-edge-id="nic->subnetApp"] path')).toHaveAttribute("d", /^M /);
  });

  test("collapses and expands a resource container, ending crossing edges at the container", async ({ page }) => {
    await openVisualDesigner(page);
    await loadSampleGraph(page, "resourceContainers");
    await page.getByRole("button", { name: "Hide dev panel" }).click();
    await waitForStableNodePosition(page, "subnetApp");

    await page.locator('[data-node-id="vnet"]').hover();
    await clickNodeToolbarButton(page, "vnet", "Collapse resource vnet");

    await expect(page.locator('[data-node-id="vnet"]')).toHaveAttribute("data-node-kind", "atomic");
    await expect(page.locator('[data-node-id="subnetApp"]')).toHaveCount(0);
    await expect(page.locator('[data-edge-id="nic->vnet"] path')).toHaveAttribute("d", /^M /);
    const card = page.getByRole("group", { name: "vnet", exact: true });
    await expect(card.getByTitle("2 children")).toHaveText("2");

    await clickNodeToolbarButton(page, "vnet", "Expand resource vnet");

    await expect(page.locator('[data-node-id="vnet"]')).toHaveAttribute("data-node-kind", "compound");
    await expect(page.locator('[data-node-id="subnetApp"]')).toBeVisible();
    await expect(card.getByTestId("layers-codicon")).toHaveCount(0);
  });

  test("combines child counts with the frame's own diagnostics only", async ({ page }) => {
    await openVisualDesigner(page, { motionPolicy: "reduce" });
    await loadSampleGraph(page, "nestedResourceContainers");
    await page.getByRole("button", { name: "Hide dev panel" }).click();
    const service = page.getByRole("group", { name: "blobService", exact: true });
    await expect(service).toHaveAccessibleDescription("1 error, 1 warning");
    await clickNodeToolbarButton(page, "blobService", "Collapse resource blobService");
    await expect(service).toHaveAccessibleDescription("1 error, 1 warning, 2 children");
    await clickNodeToolbarButton(page, "storage", "Collapse resource storage");
    await expect(page.getByRole("group", { name: "storage", exact: true })).toHaveAccessibleDescription("1 child");
  });

  test("nests resource containers and keeps an edge into them above their frames", async ({ page }) => {
    await openVisualDesigner(page);
    await loadSampleGraph(page, "nestedResourceContainers");
    await waitForStableNodePosition(page, "uploads");

    const zIndex = (selector: string) =>
      page.locator(selector).evaluate((element) => Number(getComputedStyle(element).zIndex));
    const edge = await zIndex('[data-edge-id="worker->uploads"]');

    expect(edge).toBeGreaterThan(await zIndex('[data-node-id="storage"]'));
    expect(edge).toBeGreaterThan(await zIndex('[data-node-id="blobService"]'));
    expect(edge).toBeLessThan(await zIndex('[data-node-id="uploads"]'));
  });

  test("keeps the gap below children as a nested frame's footer grows and shrinks", async ({ page }) => {
    await openVisualDesigner(page, { motionPolicy: "reduce" });
    await loadSampleGraph(page, "nestedResourceContainers");
    const frame = page.getByRole("group", { name: "blobService", exact: true });
    const footer = frame.getByText("1", { exact: true }).first().locator("..");
    const child = page.getByRole("group", { name: "logs", exact: true });
    const outer = page.getByRole("group", { name: "storage", exact: true });
    const height = () => outer.evaluate((element) => element.clientHeight);
    const checkGap = async () => {
      const childBox = await child.boundingBox();
      const stripBox = await footer.boundingBox();
      if (!childBox || !stripBox) throw new Error("Expected the nested child and footer.");
      const scale = stripBox.width / (await footer.evaluate((element) => element.clientWidth));
      const gap = stripBox.y - (childBox.y + childBox.height);
      expect(gap / scale).toBeCloseTo(24, 0);
      expect((childBox.x - stripBox.x) / scale).toBeCloseTo(24, 0);
      const outerBox = await outer.boundingBox();
      const frameBox = await frame.boundingBox();
      if (!outerBox || !frameBox) throw new Error("Expected both nested frames.");
      const gapWithoutFooter = outerBox.y + outerBox.height - (frameBox.y + frameBox.height);
      const border = await outer.evaluate((element) => parseFloat(getComputedStyle(element).borderBottomWidth));
      expect(gapWithoutFooter / scale - border).toBeCloseTo(28, 0);
      const diagnostic = await footer.getByText("1", { exact: true }).first().boundingBox();
      if (!diagnostic) throw new Error("Expected the frame's diagnostic indicator.");
      expect(diagnostic.x).toBeCloseTo(childBox.x, 0);
      const icon = await frame.locator(":scope > :first-child > :first-child").boundingBox();
      if (!icon) throw new Error("Expected the frame's header icon.");
      expect(icon.x).toBeCloseTo(childBox.x, 0);
    };
    await waitForStableNodePosition(page, "logs");
    const before = await height();
    const original = await child.boundingBox();
    await checkGap();
    const initialHeight = await footer.evaluate((element) => parseFloat(getComputedStyle(element).height));
    for (const growth of [26, 220]) {
      const style = await page.addStyleTag({
        content: `[data-node-id="blobService"] [data-selected] > :last-child { min-height: ${initialHeight + growth}px; }`,
      });
      await expect.poll(height).toBe(before + growth);
      await checkGap();
      expect(await child.boundingBox()).toEqual(original);
      await style.evaluate((element) => element.parentNode?.removeChild(element));
      await expect.poll(height).toBe(before);
      await checkGap();
    }
  });

  test("intrinsic regions match the child bounds through nested frames and local CSS zoom", async ({ page }) => {
    await openVisualDesigner(page, { motionPolicy: "reduce" });
    await loadSampleGraph(page, "nestedResourceContainers");
    await waitForStableNodePosition(page, "logs");
    const node = (id: string) => page.locator(`[data-node-id="${id}"]`);
    const checkRegion = async (parent: string, first: string, last: string) => {
      const frame = node(parent);
      await expect
        .poll(async () => {
          const region = await frame.getByTestId("graph-child-region").boundingBox();
          const left = await node(first).boundingBox();
          const right = await node(last).boundingBox();
          if (!region || !left || !right) throw new Error("Expected a measured child region and both endpoints.");
          return Math.max(
            Math.abs(region.x - left.x),
            Math.abs(region.y - left.y),
            Math.abs(region.x + region.width - (right.x + right.width)),
            Math.abs(region.y + region.height - (right.y + right.height)),
          );
        })
        .toBeLessThan(1);
    };
    await checkRegion("blobService", "logs", "uploads");
    await checkRegion("storage", "blobService", "blobService");
    await page.addStyleTag({ content: '[data-node-kind="compound"] [data-selected] { zoom: 1.25; }' });
    await checkRegion("blobService", "logs", "uploads");
    await checkRegion("storage", "blobService", "blobService");
  });
});
