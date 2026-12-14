# Graph exploration

[Scenarios](../scenarios.md#understand-and-share) · [Roadmap](../roadmap.md) · [Canvas basics](./canvas-and-navigation.md)

These proposals work without editing enabled. Use one left panel for overview, declarations and
search results. Keep the right inspector for the selection. On narrow editors, show one panel
at a time and preserve the return path.

## G01: Size up an unfamiliar deployment

Open **Overview** to see target scope, resources, references, calls, required inputs, outputs
and errors. Each count opens the matching list. State the counting boundary: one entry per
declaration in each loaded call path, regardless of folds. Explain missing module source.
Never turn a stack into an estimated instance count. For [preview](./deployment-preview.md)
switch to predicted resources by scope and call out incomplete results.

![Two states of the left panel. The resource count includes vnet even when its network call is folded. Find shows its call path before revealing it.](./mockups/understand/overview.svg)

In the [network example](./module-authoring.md#m04-inspect-the-definition), select the resource
count and find `vnet`. Count the child resource once and the call separately. Label counts of
inputs and outputs that refer only to `main.bicep`.

## G02: Find a declaration

**Find in graph** searches this graph, not the Add catalog. Search symbols, resource types and
module paths. Offer filters for scope, references and errors. Show the file and call path for
duplicate names. Find loaded children inside collapsed modules; mark unavailable source rather
than reporting a definitive zero. Don't restore remote modules just to search.

Choose `sites` in the [shop example](./deployment-preview.md#example-a-parameter-only-change).
**Focus** keeps its one dependency visible. The inspector explains the relationship without
leaving the file.

![Full designer with graph search on the left, sites and plan in focus on the canvas and a dependency explanation on the right.](./mockups/understand/focus.svg)

## G03: Focus on a neighborhood

In **Relationships**, choose **Depends on**, **Used by** or both. Keep the active direction and
**Exit focus** together in the panel. Start one hop away. Offer **Expand one level** when
there is more to see. Keep the containing frames, dim unrelated nodes, and don't rearrange the
graph. Provide the same relationships as keyboard-navigable lists. Selecting an entry reveals
the [contributing expressions](./dependencies.md#d01-trace-a-dependency) when available, not an
inferred deployment sequence. **Exit focus** restores the prior view without closing the panel.
Closing Relationships also exits focus. Neither action clears the search.

## G04: Return to where I was

Back and Forward revisit deliberate jumps, not every keystroke or pan. Restore the file, call
path, selection, viewport, temporary reveals and panel state. If a symbol disappeared, return to
its surviving container and explain the change. Temporary reveals don't enter Undo; explicit
folds and node moves still do. Respect [pending drafts](./interactions.md#drafts-and-validation).

![Back restores a search with a folded call. Problems offers field navigation for a missing argument and a source location for a file-only error.](./mockups/understand/return.svg)

## G05: Step through problems

From the error count, offer **Next**, **Previous** and the existing VS Code Problems link.
Reveal the affected node and field when known. Keep diagnostics without a node in the list with
a file and range. After a fix, retain the current problem if it survives; otherwise advance to
the next one. Don't treat snapshot diagnostics as source compilation errors.

## G06: Zoom out without losing context

At overview scale prioritize scope and module names, node icons and relationships. Restore
symbols at normal scale and optional type detail closer in. Keep positions, accessible names,
selection, error indicators and reference marks stable. Never make zooming the only way to
read a detail.

![The same collection and dependency at two zoom levels. Overview keeps icons and the active selection; detail restores names and types.](./mockups/understand/zoom.svg)
