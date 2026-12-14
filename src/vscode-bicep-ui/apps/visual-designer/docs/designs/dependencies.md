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

## D02: Connect two properties

**Property-level dependencies (stage 15).** Dragging from one node to another binds a property of the
target to a property of the source, such as a network interface's subnet ID to a subnet's `id`: the user
picks both properties, and the designer writes the reference expression. Edges then need to know their
source and target properties. That is the largest language-server change in this list: dependency
analysis today reports which declarations a declaration depends on, not through which properties. Edges
would carry those property paths, and the canvas could show them when an edge is selected.

**Acceptance:** support the same choice through the [expression picker](./expression-editor.md)
without a drag. Reject cycles and incompatible types. Preview replacing an existing value and
undo the expression and resulting edge together. A connection never implies containment.
