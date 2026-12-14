# Dependencies

[Scenarios](../scenarios.md#canvas-scope-and-cross-cutting-tasks) · [Roadmap](../roadmap.md)

## D01: Trace a dependency

The graph already connects declarations. To answer *why* a network interface depends on a subnet,
select the edge and show its contributing expressions. If several fields refer to the same subnet,
list all paths and reveal each in source. For collapsed containers, navigate to the actual declaration
before offering a field edit. An explicit `dependsOn` need not have a property binding.

See [the full view](./graph-exploration.md#g02-find-a-declaration). The arrow points from the
consumer to its dependency. Don't infer orchestration order from the diagram. External rollout
dependencies [requested in #17614](https://github.com/Azure/bicep/issues/17614#issuecomment-3230279912)
would need a separately labeled layer and data source, not invented Bicep edges.

![Select a compiled relationship to see its contributing field and navigate to source. Change and Remove are available only with editing enabled.](./mockups/bindings/inspect-edge.svg)

## D02: Connect two properties

For example, connect a network interface and a subnet. The proposed edit sets the interface's
subnet ID to `subnet.id`. The arrow points to the subnet regardless of which node was selected first.
See [bind a field](./property-bindings.md#d02-bind-a-field-to-a-resource-property),
[connect two nodes](./property-bindings.md#d03-connect-from-the-canvas) and
[edit a contributor](./property-bindings.md#d05-change-or-remove-a-binding).

**Acceptance:** support the same choice through the [expression picker](./expression-editor.md)
without a drag. Reject cycles and incompatible types. Preview replacing an existing value and
undo the expression and resulting edge together. A connection never implies containment.
