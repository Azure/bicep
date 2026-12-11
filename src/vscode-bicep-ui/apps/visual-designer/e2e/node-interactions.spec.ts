// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Page } from "@playwright/test";

import { expect, test } from "@playwright/test";
import {
  getGraphTransform,
  loadSampleGraph,
  nodeCount,
  openVisualDesigner,
  waitForStableNodePosition,
} from "./fixtures";

/** The focused node, or null when no node is focused. */
async function focusedNodeId(page: Page): Promise<string | null> {
  return page.evaluate(() => {
    const focused = Array.from(document.querySelectorAll<HTMLElement>("[data-node-id]")).filter(
      (element) => element.querySelector('[data-focused="true"]') !== null,
    );

    return focused.length > 1 ? "<several>" : (focused[0]?.dataset.nodeId ?? null);
  });
}

/** The node painted above every other node. */
async function topNodeId(page: Page): Promise<string | null> {
  return page.evaluate(() => {
    const nodes = Array.from(document.querySelectorAll<HTMLElement>("[data-node-id]"))
      .map((element) => ({ id: element.dataset.nodeId ?? "", z: Number(getComputedStyle(element).zIndex) || 0 }))
      .sort((a, b) => b.z - a.z);
    const [top, next] = nodes;

    return top && (!next || top.z > next.z) ? top.id : null;
  });
}

test.describe("Node interactions", () => {
  test.beforeEach(async ({ page }) => {
    await openVisualDesigner(page);
    await loadSampleGraph(page, "flat");
  });

  test("clicking a node focuses it", async ({ page }) => {
    const target = page.locator('[data-node-id="vnet"]');
    await expect(target).toBeVisible();

    await target.click();

    await expect.poll(() => focusedNodeId(page)).toBe("vnet");
    await expect.poll(() => topNodeId(page)).toBe("vnet");
  });

  test("a click with less than 4px of pointer movement still focuses a node", async ({ page }) => {
    const target = page.locator('[data-node-id="vnet"]');
    await waitForStableNodePosition(page, "vnet");
    const box = (await target.boundingBox())!;
    const start = { x: box.x + box.width / 2, y: box.y + box.height / 2 };

    await page.mouse.move(start.x, start.y);
    await page.mouse.down();
    await page.mouse.move(start.x + 3, start.y + 1, { steps: 3 });
    await page.mouse.up();

    await expect.poll(() => focusedNodeId(page)).toBe("vnet");
  });

  test("diagonal travel beyond 4px does not focus another node", async ({ page }) => {
    await page.locator('[data-node-id="subnet"]').click();
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
    const target = page.locator('[data-node-id="vnet"]');
    await waitForStableNodePosition(page, "vnet");
    const box = (await target.boundingBox())!;
    const start = { x: box.x + box.width / 2, y: box.y + box.height / 2 };

    await page.mouse.move(start.x, start.y);
    await page.mouse.down();
    await page.mouse.move(start.x + 3, start.y + 3, { steps: 3 });
    await page.mouse.up();

    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
  });

  test("travel of exactly 4px is a drag rather than a click", async ({ page }) => {
    await page.locator('[data-node-id="subnet"]').click();
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
    const target = page.locator('[data-node-id="vnet"]');
    await waitForStableNodePosition(page, "vnet");
    const box = (await target.boundingBox())!;
    const start = { x: box.x + box.width / 2, y: box.y + box.height / 2 };

    await page.mouse.move(start.x, start.y);
    await page.mouse.down();
    await page.mouse.move(start.x + 4, start.y, { steps: 4 });
    await page.mouse.up();

    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
  });

  test("clicking blank canvas clears node focus", async ({ page }) => {
    const target = page.locator('[data-node-id="subnet"]');
    await target.click();

    const canvas = page.getByTestId("graph-canvas");
    const box = await canvas.boundingBox();
    expect(box).not.toBeNull();
    // Click far away from any node — top-left corner is usually empty.
    await canvas.click({ position: { x: 10, y: 10 } });

    await expect.poll(() => focusedNodeId(page)).toBeNull();
  });

  test("right-clicking another node selects it and offers its source", async ({ page }) => {
    await page.locator('[data-node-id="subnet"]').click();
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");

    await page.locator('[data-node-id="vnet"]').click({ button: "right" });

    await expect.poll(() => focusedNodeId(page)).toBe("vnet");
    await expect(page.getByRole("menu", { name: "Actions for vnet" })).toBeVisible();
  });

  test("suppresses VS Code's Cut/Copy/Paste menu everywhere except text fields", async ({ page }) => {
    // VS Code's webview host listens here and opens its menu only when the event is not already handled.
    await page.evaluate(() => {
      const events: boolean[] = [];
      (window as Window & { hostContextMenuOpened?: boolean[] }).hostContextMenuOpened = events;
      window.addEventListener("contextmenu", (event) => events.push(!event.defaultPrevented));
    });
    const hostContextMenuOpened = () =>
      page.evaluate(() => (window as Window & { hostContextMenuOpened?: boolean[] }).hostContextMenuOpened);

    await page.getByTestId("graph-canvas").click({ button: "right", position: { x: 8, y: 8 } });
    await page.locator('[data-node-id="vnet"]').click({ button: "right" });
    await page.getByTestId("control-zoom-in").click({ button: "right" });
    expect(await hostContextMenuOpened()).toEqual([false, false, false]);

    await page.getByRole("button", { name: "Add Resources" }).click();
    await page.getByRole("textbox", { name: "Filter resource types" }).click({ button: "right" });
    expect(await hostContextMenuOpened()).toEqual([false, false, false, true]);
  });

  test("slow multi-event panning with the hand tool does not clear focus", async ({ page }) => {
    await page.locator('[data-node-id="subnet"]').click();
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
    await waitForStableNodePosition(page, "subnet");
    // With the select tool a background drag draws a marquee; the hand tool pans.
    await page.keyboard.press("h");

    const canvas = page.getByTestId("graph-canvas");
    const box = (await canvas.boundingBox())!;
    const start = { x: box.x + 40, y: box.y + 40 };
    const transform = await getGraphTransform(page);

    await page.mouse.move(start.x, start.y);
    await page.mouse.down();
    await expect(canvas).toHaveClass(/\bgrabbing\b/);
    for (let step = 1; step <= 10; step++) {
      await page.mouse.move(start.x + step, start.y);
      await page.waitForTimeout(16);
    }
    await page.mouse.up();

    await expect.poll(() => getGraphTransform(page)).not.toBe(transform);
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
    await expect(canvas).not.toHaveClass(/\bgrabbing\b/);
  });

  test("slow multi-event node dragging raises the node without stealing focus", async ({ page }) => {
    await page.locator('[data-node-id="subnet"]').click();
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
    const original = await waitForStableNodePosition(page, "vnet");

    const target = page.locator('[data-node-id="vnet"]');
    const box = (await target.boundingBox())!;
    const start = { x: box.x + box.width / 2, y: box.y + box.height / 2 };

    await page.mouse.move(start.x, start.y);
    await page.mouse.down();
    for (let step = 1; step <= 10; step++) {
      await page.mouse.move(start.x + step, start.y);
      await page.waitForTimeout(16);
    }
    await page.mouse.up();

    await expect.poll(async () => (await target.boundingBox())?.x).toBeGreaterThan(original.x + 4);
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
    await expect.poll(() => topNodeId(page)).toBe("vnet");
  });

  test("a node grabbed while it animates stays under the pointer", async ({ page }) => {
    // Drive animation time by hand, so the node is partway home when grabbed however loaded the machine is.
    await page.clock.install();
    await openVisualDesigner(page);
    await loadSampleGraph(page, "flat");
    await waitForStableNodePosition(page, "vnet");
    const target = page.locator('[data-node-id="vnet"]');
    const settled = (await target.boundingBox())!;
    await page.mouse.move(settled.x + settled.width / 2, settled.y + settled.height / 2);
    await page.mouse.down();
    await page.mouse.move(settled.x + settled.width / 2 + 300, settled.y + settled.height / 2, { steps: 10 });
    await page.mouse.up();
    const dragged = await waitForStableNodePosition(page, "vnet");

    // Undo springs the node back; stop the clock partway.
    await page.clock.pauseAt(await page.evaluate(() => Date.now() + 100));
    await page.keyboard.press("ControlOrMeta+z");
    await page.clock.runFor(150);
    const moving = (await target.boundingBox())!;
    expect(moving.x).toBeLessThan(dragged.x - 30);
    expect(moving.x).toBeGreaterThan(settled.x + 30);

    const grab = { x: moving.x + moving.width / 2, y: moving.y + moving.height / 2 };
    await page.mouse.move(grab.x, grab.y);
    await page.mouse.down();
    await page.mouse.move(grab.x, grab.y + 20);
    await page.clock.runFor(50);
    await page.clock.resume();

    // Once the drag starts, the node stops springing home and follows the pointer.
    const grabbed = await waitForStableNodePosition(page, "vnet");
    await page.mouse.move(grab.x, grab.y + 120, { steps: 10 });
    await page.mouse.up();
    const dropped = await waitForStableNodePosition(page, "vnet");

    expect(Math.abs(grabbed.x - moving.x)).toBeLessThan(2);
    expect(Math.abs(grabbed.y - moving.y - 20)).toBeLessThan(2);
    expect(Math.abs(dropped.x - moving.x)).toBeLessThan(2);
    expect(Math.abs(dropped.y - moving.y - 120)).toBeLessThan(2);
  });

  test("pointercancel discards pending focus and allows the next click", async ({ page }) => {
    await page.locator('[data-node-id="subnet"]').click();
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");
    await waitForStableNodePosition(page, "vnet");

    const box = (await page.locator('[data-node-id="vnet"]').boundingBox())!;
    const x = Math.round(box.x + box.width / 2);
    const y = Math.round(box.y + box.height / 2);
    const canvas = page.getByTestId("graph-canvas");
    const cdp = await page.context().newCDPSession(page);

    // CDP touchCancel produces a browser pointercancel, unlike dispatching a synthetic event.
    await cdp.send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: [{ x, y, id: 1 }] });
    await cdp.send("Input.dispatchTouchEvent", { type: "touchCancel", touchPoints: [] });

    await expect(canvas).not.toHaveClass(/\bgrabbing\b/);
    await expect.poll(() => focusedNodeId(page)).toBe("subnet");

    await page.locator('[data-node-id="nsg"]').click();
    await expect.poll(() => focusedNodeId(page)).toBe("nsg");
  });

  test("double-clicking a node reveals its source without bubbling to pan-zoom", async ({ page }) => {
    // The FakeMessageChannel logs reveal notifications to the console;
    // sniff that channel as a proxy for the outgoing message.
    const reveals: string[] = [];
    page.on("console", (msg) => {
      if (msg.type() === "log" && msg.text().includes("[FakeMessageChannel] revealNode")) {
        reveals.push(msg.text());
      }
    });

    const canvas = page.getByTestId("graph-canvas");
    await canvas.evaluate((element) => {
      element.addEventListener(
        "dblclick",
        () => {
          element.setAttribute("data-node-double-click-bubbled", "true");
        },
        { once: true },
      );
    });

    await page.locator('[data-node-id="nsg"]').dblclick();

    await expect.poll(() => reveals.length, { timeout: 5_000 }).toBeGreaterThan(0);
    expect(reveals[0]).toContain("nsg");
    await expect(canvas).not.toHaveAttribute("data-node-double-click-bubbled");
  });

  test("a graph swap survives multiple updates without losing nodes", async ({ page }) => {
    await loadSampleGraph(page, "module");
    const moduleCount = await nodeCount(page);
    expect(moduleCount).toBeGreaterThan(0);

    await loadSampleGraph(page, "flat");
    await expect(page.getByTestId("graph-node")).toHaveCount(4);
  });

  test("scrolling a node into view does not scroll the viewport container", async ({ page }) => {
    const before = await waitForStableNodePosition(page, "subnet");

    await page.locator('[data-node-id="subnet"]').evaluate((element) => {
      element.scrollIntoView({ block: "start", inline: "start" });
    });

    const scrolls = await page.evaluate(() => {
      const elements = [
        document.querySelector<HTMLElement>('[data-testid="graph-canvas"]'),
        document.querySelector<HTMLElement>('[data-testid="app-root"]'),
        document.getElementById("root"),
        document.body,
        document.documentElement,
      ];

      return elements.map((el) => ({
        top: el?.scrollTop ?? 0,
        left: el?.scrollLeft ?? 0,
      }));
    });

    for (const scroll of scrolls) {
      expect(scroll).toEqual({ top: 0, left: 0 });
    }

    const after = await waitForStableNodePosition(page, "subnet");
    expect(Math.abs(after.x - before.x)).toBeLessThan(1);
    expect(Math.abs(after.y - before.y)).toBeLessThan(1);
  });
});
