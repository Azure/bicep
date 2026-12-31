// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

// @vitest-environment happy-dom

import type { Root } from "react-dom/client";
import type { GraphHandle, GraphLayout, GraphPositions, GraphProps, MeasuredGraph, ResetOutcome } from "../index";

import { atom, createStore, Provider, useAtomValue } from "jotai";
import { act, createRef } from "react";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { Graph, GraphProvider, useGraph } from "../index";

const node = (id: string, parentId: string | null = null) => ({ id, parentId, data: id });
const place = (graph: MeasuredGraph<string>) => new Map(graph.nodes.map(({ id }, i) => [id, { x: i * 100, y: 0 }]));
const props: GraphProps<string> = {
  nodes: [node("a"), node("b")],
  edges: [],
  layout: place,
  renderNode: ({ data }) => data,
  reduceMotion: true,
};

describe("Graph", () => {
  let root: Root;
  let container: HTMLDivElement;
  beforeEach(() => {
    vi.stubGlobal("IS_REACT_ACT_ENVIRONMENT", true);
    vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => {
      queueMicrotask(() => callback(performance.now()));
      return 1;
    });
    container = document.createElement("div");
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(async () => {
    await act(() => root.unmount());
    container.remove();
    vi.unstubAllGlobals();
  });

  it("isolates each graph's geometry while sharing application state", async () => {
    const label = atom("original");
    const store = createStore();
    function Label() {
      return <span>{useAtomValue(label)}</span>;
    }
    const left = createRef<GraphHandle>();
    const right = createRef<GraphHandle>();
    const edges = [{ id: "link", sourceId: "a", targetId: "b" }];
    await act(() =>
      root.render(
        <Provider store={store}>
          <Graph {...props} edges={edges} ref={left} renderNode={() => <Label />} />
          <Graph {...props} edges={edges} ref={right} />
        </Provider>,
      ),
    );
    const original = right.current?.getPositions().get("a");
    expect(original).toBeDefined();
    await act(() => {
      store.set(label, "updated");
      left.current?.restorePositions(new Map([["a", { x: 30, y: 10 }]]));
    });
    expect(container.textContent).toContain("updated");
    expect(left.current?.getPositions().get("a")).toEqual({ x: 30, y: 10 });
    expect(right.current?.getPositions().get("a")).toEqual(original);
    expect(new Set([...container.querySelectorAll("marker, pattern")].map((el) => el.id)).size).toBe(4);
    const surfaces = container.querySelectorAll("[data-export-graph]");
    expect(surfaces).toHaveLength(2);
    for (const surface of surfaces) {
      const marker = surface.querySelector("marker");
      expect(marker).not.toBeNull();
      expect(surface.querySelector("[data-edge-id] path")?.getAttribute("marker-end")).toBe(`url(#${marker?.id})`);
    }
  });

  it("shares the graph with sibling controls inside an explicit provider", async () => {
    const ref = createRef<GraphHandle>();
    function Controls() {
      const graph = useGraph();
      return <button onClick={() => graph.restorePositions(new Map([["a", { x: 42, y: 10 }]]))}>Restore</button>;
    }
    await act(() =>
      root.render(
        <GraphProvider>
          <Graph {...props} ref={ref} />
          <Controls />
        </GraphProvider>,
      ),
    );
    await act(() => container.querySelector("button")?.click());
    expect(ref.current?.getPositions().get("a")).toEqual({ x: 42, y: 10 });
  });

  it("replaces provisional centers when only edges change during initial layout", async () => {
    const first = Promise.withResolvers<GraphPositions>();
    const layout = vi.fn<GraphLayout<string>>(place).mockReturnValueOnce(first.promise);
    const ref = createRef<GraphHandle>();
    await act(() => root.render(<Graph {...props} ref={ref} layout={layout} />));
    expect(ref.current?.getPositions().size).toBe(0);
    const edges = [{ id: "ab", sourceId: "a", targetId: "b" }];
    await act(() => root.render(<Graph {...props} ref={ref} layout={layout} edges={edges} />));
    expect(layout.mock.calls[0]?.[1].aborted).toBe(true);
    expect(layout).toHaveBeenCalledTimes(2);
    expect(layout.mock.calls[1]?.[0].edges).toEqual(edges);
    await act(() => first.resolve(new Map()));
    const positions = ref.current?.getPositions();
    expect(positions?.get("a")?.x).toBe(-50);
    expect(positions?.get("b")?.x).toBe(50);
  });

  it("shows the latest progress without restarting a pending layout", async () => {
    const pending = Promise.withResolvers<GraphPositions>();
    const layout = vi.fn<GraphLayout<string>>(() => pending.promise);
    const ref = createRef<GraphHandle>();
    for (const data of ["queued", "running", "done"]) {
      await act(() =>
        root.render(<Graph {...props} ref={ref} layout={layout} nodes={[{ id: "a", data }, node("b")]} edges={[]} />),
      );
    }
    expect(container.textContent).toContain("done");
    expect(layout).toHaveBeenCalledTimes(1);
    expect(layout.mock.calls[0]?.[1].aborted).toBe(false);
    await act(() =>
      pending.resolve(
        new Map([
          ["a", { x: 0, y: 0 }],
          ["b", { x: 200, y: 0 }],
        ]),
      ),
    );
    const positions = ref.current?.getPositions();
    expect(positions?.get("a")?.x).toBe(-100);
    expect(positions?.get("b")?.x).toBe(100);
  });

  it("allows another reset after a withdrawn reset without recording an undo step", async () => {
    const layout = vi.fn<GraphLayout<string>>(place);
    const ref = createRef<GraphHandle>();
    const change = vi.fn();
    await act(() => root.render(<Graph {...props} ref={ref} layout={layout} onPositionsChange={change} />));
    layout.mockResolvedValueOnce(null);
    await act(async () => {
      expect(await ref.current?.resetLayout()).toBe("cancelled");
    });
    expect(change).not.toHaveBeenCalled();
    await act(async () => {
      expect(await ref.current?.resetLayout()).toBe("applied");
    });
    expect(change).toHaveBeenCalledTimes(1);
  });

  it("preserves a sibling's move while laying out newly revealed children", async () => {
    const pending = Promise.withResolvers<GraphPositions>();
    const layout = vi.fn<GraphLayout<string>>(place);
    const ref = createRef<GraphHandle>();
    const render = (collapsed: boolean) =>
      root.render(
        <Graph
          {...props}
          ref={ref}
          layout={layout}
          nodes={[{ ...node("group"), collapsed }, node("child", "group"), node("other")]}
        />,
      );
    await act(() => render(true));
    const anchor = ref.current?.getPositions().get("group");
    layout.mockReturnValueOnce(pending.promise);
    await act(() => render(false));
    expect(ref.current?.getPositions().has("child")).toBe(false);
    const moved = { x: 120, y: 90 };
    await act(() => ref.current?.restorePositions(new Map([["other", moved]])));
    expect(layout.mock.calls[1]?.[1].aborted).toBe(false);
    await act(() => pending.resolve(new Map([["child", { x: 40, y: 40 }]])));
    expect(ref.current?.getPositions().get("child")).toEqual(anchor);
    expect(ref.current?.getPositions().get("other")).toEqual(moved);
  });

  it("reports the remaining selection when a container hides selected nodes", async () => {
    const onSelectionChange = vi.fn();
    const render = (collapsed: boolean) =>
      root.render(
        <Graph
          {...props}
          selectedNodeIds={new Set(["child", "other"])}
          onSelectionChange={onSelectionChange}
          nodes={[{ ...node("parent"), collapsed }, node("child", "parent"), node("other")]}
        />,
      );
    await act(() => render(false));
    await act(() => render(true));
    expect(onSelectionChange).toHaveBeenCalledExactlyOnceWith(new Set(["other"]));
  });

  it("aborts a superseded layout and ignores its late result", async () => {
    const first = Promise.withResolvers<GraphPositions>();
    const layout = vi.fn<GraphLayout<string>>(place).mockReturnValueOnce(first.promise);
    const ref = createRef<GraphHandle>();
    await act(() => root.render(<Graph {...props} layout={layout} ref={ref} />));
    await act(() => root.render(<Graph {...props} nodes={[node("b"), node("c")]} layout={layout} ref={ref} />));
    expect(layout.mock.calls[0]?.[1].aborted).toBe(true);
    const latest = ref.current?.getPositions();
    expect(latest?.has("c")).toBe(true);
    await act(() => first.resolve(new Map([["a", { x: 500, y: 500 }]])));
    expect(ref.current?.getPositions()).toEqual(latest);
  });

  it("keeps positions on metadata changes but recomputes them on reset", async () => {
    const layout = vi.fn(place);
    const change = vi.fn();
    const ref = createRef<GraphHandle>();
    const render = (data: string) =>
      root.render(
        <Graph
          {...props}
          layout={layout}
          onPositionsChange={change}
          ref={ref}
          nodes={[{ ...node("a"), data }, node("b")]}
        />,
      );
    await act(() => render("a"));
    await act(() => ref.current?.restorePositions(new Map([["a", { x: 20, y: 55 }]])));
    await act(() => render("changed"));
    expect(layout).toHaveBeenCalledTimes(1);
    expect(change).not.toHaveBeenCalled();
    expect(ref.current?.getPositions().get("a")).toEqual({ x: 20, y: 55 });
    let pending: Promise<ResetOutcome> | undefined;
    await act(() => {
      pending = ref.current?.resetLayout();
    });
    await expect(pending).resolves.toBe("applied");
    expect(layout).toHaveBeenCalledTimes(2);
    expect(change).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ cause: "reset" }));
  });

  it("sizes a replacement child region even when the frame geometry did not change", async () => {
    const nodes = [node("group"), node("a", "group"), node("b", "group")];
    const render = (key: string) =>
      root.render(<Graph {...props} nodes={nodes} renderNode={({ children }) => <div key={key}>{children}</div>} />);
    await act(() => render("first"));
    const region = () => container.querySelector<HTMLElement>('[data-testid="graph-child-region"]');
    const before = region();
    expect(before?.style.width).toBe("100px");
    await act(() => render("second"));
    expect(region()).not.toBe(before);
    expect(region()?.style.width).toBe("100px");
  });

  it("reopens at the folded center after a hidden child is removed, preserving sibling offsets", async () => {
    const layout = vi.fn(place);
    const ref = createRef<GraphHandle>();
    const render = (collapsed: boolean, children: string[]) =>
      root.render(
        <Graph
          {...props}
          ref={ref}
          layout={layout}
          nodes={[{ ...node("group"), collapsed }, ...children.map((id) => node(id, "group")), node("other")]}
        />,
      );
    await act(() => render(false, ["a", "b", "c"]));
    await act(() => render(true, ["a", "b", "c"]));
    const folded = ref.current?.getPositions();
    await act(() => render(true, ["a", "b"]));
    await act(() => render(false, ["a", "b"]));
    const after = ref.current?.getPositions();
    const a = after?.get("a");
    const b = after?.get("b");
    if (!a || !b) throw new Error("Expected both surviving children.");
    expect((a.x + b.x) / 2).toBe(folded?.get("group")?.x);
    expect(b.x - a.x).toBe(100);
    expect(after?.get("other")).toEqual(folded?.get("other"));
    expect(layout).toHaveBeenCalledTimes(1);
  });

  it("lays out children added during collapse without moving siblings", async () => {
    const layout = vi.fn(place);
    const ref = createRef<GraphHandle>();
    const render = (collapsed: boolean, extra: boolean) =>
      root.render(
        <Graph
          {...props}
          ref={ref}
          layout={layout}
          nodes={[
            { ...node("group"), collapsed },
            node("child", "group"),
            ...(extra ? [node("new", "group")] : []),
            node("other"),
          ]}
        />,
      );
    await act(() => render(true, false));
    const original = ref.current?.getPositions().get("other");
    await act(() => render(true, true));
    expect(layout).toHaveBeenCalledTimes(1);
    expect(container.textContent).not.toContain("child");
    await act(() => render(false, true));
    expect(layout.mock.calls[1]?.[0].nodes.map((n) => n.id)).toEqual(["group", "child", "new"]);
    expect(ref.current?.getPositions().get("other")).toEqual(original);
    expect(container.textContent).toContain("child");
  });

  it("keeps restored positions and records no undo step when a reset finishes late", async () => {
    const pending = Promise.withResolvers<GraphPositions>();
    const layout = vi.fn<GraphLayout<string>>(place);
    const changed = vi.fn();
    const ref = createRef<GraphHandle>();
    await act(() => root.render(<Graph {...props} ref={ref} layout={layout} onPositionsChange={changed} />));
    layout.mockReturnValueOnce(pending.promise);
    let reset: Promise<ResetOutcome> | undefined;
    await act(() => {
      reset = ref.current?.resetLayout();
    });
    const restored = new Map([["a", { x: 72, y: 27 }]]);
    await act(() => ref.current?.restorePositions(restored));
    await expect(reset).resolves.toBe("cancelled");
    expect(layout.mock.calls[1]?.[1].aborted).toBe(true);
    await act(() => pending.resolve(new Map()));
    expect(ref.current?.getPositions().get("a")).toEqual(restored.get("a"));
    expect(changed).not.toHaveBeenCalled();
  });

  it("reports a failed layout and reveals children at the container's center", async () => {
    const failed = vi.fn();
    const ref = createRef<GraphHandle>();
    const layout = vi.fn<GraphLayout<string>>(place);
    const render = (collapsed: boolean) =>
      root.render(
        <Graph
          {...props}
          layout={layout}
          onLayoutError={failed}
          ref={ref}
          nodes={[{ id: "module", data: "A", collapsed }, node("child", "module")]}
        />,
      );
    await act(() => render(true));
    const center = ref.current?.getPositions().get("module");
    expect(center).toBeDefined();
    const error = new Error("Layout unavailable");
    layout.mockRejectedValueOnce(error);
    await act(() => render(false));
    expect(failed).toHaveBeenCalledExactlyOnceWith(error);
    expect(ref.current?.getPositions().get("child")).toEqual(center);
  });

  it("places a new node without requesting layout or pinning it in place", async () => {
    const layout = vi.fn(place);
    const ref = createRef<GraphHandle>();
    const dropped = { ...node("new"), position: { x: 30, y: 40 } };
    await act(() => root.render(<Graph {...props} ref={ref} layout={layout} />));
    const render = () => root.render(<Graph {...props} ref={ref} layout={layout} nodes={[...props.nodes, dropped]} />);
    await act(() => render());
    expect(ref.current?.getPositions().get("new")).toEqual(dropped.position);
    const restored = { x: 50, y: 60 };
    await act(() => ref.current?.restorePositions(new Map([["new", restored]])));
    await act(() => render());
    expect(ref.current?.getPositions().get("new")).toEqual(restored);
    expect(layout).toHaveBeenCalledTimes(1);
  });

  it("cancels a pending layout on unmount", async () => {
    const pending = Promise.withResolvers<GraphPositions>();
    const layout = vi.fn<GraphLayout<string>>(() => pending.promise);
    await act(() => root.render(<Graph {...props} layout={layout} />));
    await act(() => root.render(null));
    expect(layout.mock.calls[0]?.[1].aborted).toBe(true);
    pending.resolve(new Map());
  });

  it("restarts a reset when topology changes and cancels it on unmount", async () => {
    const layout = vi.fn<GraphLayout<string>>(place);
    const ref = createRef<GraphHandle>();
    const pending = Promise.withResolvers<GraphPositions>();
    const change = vi.fn();
    const render = (ids: string[]) =>
      root.render(
        <Graph {...props} ref={ref} layout={layout} nodes={ids.map((id) => node(id))} onPositionsChange={change} />,
      );
    await act(() => render(["a", "b"]));
    layout.mockReturnValue(pending.promise);
    const reset = ref.current?.resetLayout();
    await act(() => render(["a", "b", "c"]));
    expect(layout.mock.calls[1]?.[1].aborted).toBe(true);
    expect(layout.mock.calls[2]?.[1].aborted).toBe(false);
    await act(() => root.render(null));
    await expect(reset).resolves.toBe("cancelled");
    expect(layout.mock.calls[2]?.[1].aborted).toBe(true);
    await act(() => pending.resolve(new Map()));
    expect(change).not.toHaveBeenCalled();
  });

  it("reports a failed reset without recording an undo step", async () => {
    const ref = createRef<GraphHandle>();
    const layout = vi.fn<GraphLayout<string>>(place);
    const change = vi.fn();
    const failure = vi.fn();
    await act(() =>
      root.render(<Graph {...props} ref={ref} layout={layout} onPositionsChange={change} onLayoutError={failure} />),
    );
    const error = new Error("Host unavailable");
    layout.mockRejectedValueOnce(error);
    await act(async () => {
      expect(await ref.current?.resetLayout()).toBe("failed");
    });
    expect(failure).toHaveBeenCalledExactlyOnceWith(error);
    expect(change).not.toHaveBeenCalled();
  });

  it("passes a function through as node data without calling it", async () => {
    const data = vi.fn();
    await act(() =>
      root.render(
        <Graph
          nodes={[{ ...node("__proto__"), data }]}
          edges={[]}
          layout={() => new Map([["__proto__", { x: 0, y: 0 }]])}
          renderNode={(p) => (p.data === data ? "unchanged" : "changed")}
        />,
      ),
    );
    expect(container.textContent).toBe("unchanged");
    expect(data).not.toHaveBeenCalled();
  });
});
