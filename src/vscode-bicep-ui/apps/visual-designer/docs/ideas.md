# Visual Designer Ideas

What could the designer tell us that's hard to see in a Bicep file or a JSON diff?
These are ideas to explore, not commitments to build them. The examples are independent;
there's no proposed delivery order or agreed UI.

## Three questions to try with users

- **Which setting am I changing?** A VM can have several disks with the same property names.
  A [property inspector](./designs/property-inspector.md) could help an author find one disk,
  check its current value and review a small edit before applying it.
- **What would these inputs produce?** A single declaration can represent several resources
  or none at all. A [deployment preview](./designs/deployment-preview.md) could show the
  predicted instances for a particular parameters file alongside the template.
- **What changed in this PR?** A reviewer may have only the Git diff of a snapshot.
  A [visual comparison](./designs/change-review.md) could distinguish a changed setting
  from a new resource without asking the reviewer to rebuild either revision.

## Other questions worth exploring

- Could following a value across module boundaries explain why two resources are connected?
- When would it help to rename a symbol or extract a module directly from the graph?
- Would linking a deployment result back to the graph help diagnose a failure, or is the
  Deploy pane enough?

For how the designer works today, see [architecture](./architecture.md) and
[undo and redo](./undo-redo.md).
