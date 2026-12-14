# Canvas and navigation

[Scenarios](../scenarios.md#canvas-scope-and-cross-cutting-tasks) · [Roadmap](../roadmap.md)

These viewing tasks work independently of authoring. The proposals for the
[outline](./declarations.md) and [inspector](./property-inspector.md) must preserve them.

## C01: Explore the graph

In Select, click a node or drag a marquee, then move the selection. Switch to Hand to pan from
inside a node without moving it. Use the same gestures with editing on or off. A drag never changes
source, parents, or deployment scope. Undo restores positions without undoing the pan.
See [selection details](../shipped-stages.md#stage-5-navigation-and-selection-complete).

## C02: Navigate into a module

Expand a local module, reveal a child's declaration, then collapse it. External dependencies
remain visible, selection moves from a hidden child to its container, and the camera stays put.
For published modules, [explain unavailable source and offer retry when appropriate](../shipped-stages.md#stage-3-remote-module-expansion-complete).
The proposed [call inspector](./module-authoring.md#m05-inspect-the-call) should not require expansion.

![Move the network module by its body, expand it from the toolbar, then use Go to Source on the selected vnet child.](./mockups/understand/navigate.svg)

## C03: Export a view

Choose the current or an explicit theme. Export the graph, not toolbars, inspector panels, or
transient overlays. Preserve the distinction between a module and a resource container, and,
once available, [deployed and referenced resources](./scopes-and-containment.md).
Check high contrast as well as light and dark exports.

![Export controls sit outside the graph capture. Only the app, plan and connecting edge appear inside the crop.](./mockups/sharing/export.svg)

These illustrations isolate the existing gestures. For proposed selection export and a static
legend, see [sharing](./presentation-and-sharing.md#c05-share-the-right-view).
