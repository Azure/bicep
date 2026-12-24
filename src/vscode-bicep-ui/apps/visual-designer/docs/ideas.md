# Visual Designer Ideas

These are ideas I'm exploring for building a Bicep template visually, not just viewing it.
The mockups illustrate how that could work. They may change during implementation and
don't represent delivery commitments.

For the next phase, see the [Source experience](./designs/source-experience.md)
and [read-only inspection](./designs/inspection.md). The [visualization plan](./visualization-plan.md)
separates those decisions from the longer-term ideas below.

## Authoring on the canvas

Today, dragging a resource from the palette onto the canvas inserts a declaration.
I'd like to separate **placing** something on the canvas from **changing** the Bicep file.
That would give authors a chance to choose what belongs at the drop point before writing code.

- [Drag and drop a resource](./designs/resource-authoring.md). Pick a type or start with a
  placeholder, then create a resource or reference an existing one.
- [Recognize referenced resources and scopes](./designs/scopes-and-containment.md).
  See which resources the template deploys and which it only uses.
- [Drag and drop a module](./designs/module-authoring.md). Reuse a workspace file or create
  one alongside its first call.
- [Rename a symbol inline](./designs/rename.md). Update references without losing track
  of the node or its connections.
- [Edit properties](./designs/property-inspector.md). Find a nested setting, change it
  and check the resulting Bicep before applying the edit.

## Other ideas

- **Deployment preview** ([#17614](https://github.com/Azure/bicep/issues/17614)). Show the
  resources predicted for a parameters file, including individual loop instances and
  resources excluded by conditions.
- **Snapshot diffs.** Open a Git diff of `*.snapshot.json` as a graph and jump from a
  changed resource to the corresponding JSON, without rebuilding either revision.
- **Value tracing.** Follow a property through module inputs and outputs to the expression
  that supplies its value.
- **Extract to module.** Select related resources and preview the inputs and outputs
  needed to move them into a separate file.
- **Deployment results.** Link a failed operation in the Deploy pane to its declaration
  on the canvas.

For current behavior, see [architecture](./architecture.md) and [undo and redo](./undo-redo.md).
