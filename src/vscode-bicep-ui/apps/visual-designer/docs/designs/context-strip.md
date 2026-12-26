# One optional strip below the card

[Visualization plan](../visualization-plan.md#implementation-sequence) · [Source experience](./source-experience.md) · [Node inspection](./inspection.md)

The body identifies the resource. The strip tells the author what matters
in the current task. Keep the icon, symbolic name and type in their usual
positions. If there's nothing to report, draw just the card.

## Source

![Source graph: ordersApi has two errors and one warning, vnet also has three children, and assets has one warning. Healthy leaves have no strip.](./mockups/context-strip/source.png)

Read the middle row from left to right:

- **monitoring** is a module. Its folder already signals containment. Don't
  add a child count. Keep the cloud folder for remote modules. Show the
  module path in inspection, not in place of the type.
- **vnet** hides three immediate children: two subnets and a peering. Say
  **3 children**, not **3 subnets**. Count direct graph children before
  collapsing, not descendants, loop iterations or resources found in Azure.
  Omit the count when expanded, empty or unknown.
- **assets** has a warning. With no child count, use the available width
  for the severity icon and words, such as **1 warning**. With children,
  put the child count on the left and severity icons with counts on the
  right. Omit zero counts. Provide accessible names, not just color.

The strip is informational. Expand and collapse through the screen-sized
node toolbar or node context menu, not a tiny target on a zoomed-out card.
Keep the document-wide [Problems link](./source-experience.md#diagnostics).
Don't sum badges to calculate its count or copy child errors onto a parent.

![After diagnostics clear, only the collapsed virtual network retains a strip, reading 3 children.](./mockups/context-strip/clean.png)

Expanding the VNet removes the child count. Its own diagnostics still
belong at the bottom of the enclosing frame, not on any of the children.

![Expanded VNet containing appSubnet, privateEndpoints and hubPeering, with the VNet's own diagnostics below them.](./mockups/context-strip/expanded.png)

### Keep the body simple

Keep stacked cards for collections and use [dashed borders for existing
references](./scopes-and-containment.md) in step 6. Don't mark conditional
declarations on the graph. A second dashed outline competes with references
and collections, and a question mark can imply an unresolved value.
No corner pill, hierarchy icon or extra header row. User-selectable node
variants are a separate design question.

### Geometry and implementation checks

The mockups keep the standard **76 px** body and extend a **26 px** strip
downward. These are prototype dimensions, not a requirement to hard-code
card sizes. Allow room for a strip during layout without drawing an empty
footer. Edges meet the visible outline, not the reserved space. The mockups
illustrate card content, not a change to edge routing.

1. Start with the collapsed resource count, using the existing graph. Let
   Source supply optional content to the card and container frame. Keep
   measurement and edge geometry independent of Bicep diagnostic semantics.
2. The current graph reports `hasError`, not counts. Extend the graph contract
   for per-declaration errors and warnings. Verify counts against compiler
   diagnostics, including nested declarations and errors outside a node.
3. Introduce and fix diagnostics while typing. Check that only the strip and
   affected edge endpoints move. Preserve body dimensions, neighboring
   positions, selection, zoom, pan and history. With reduced motion, apply
   the final state immediately. Test nested frames, long names, high contrast,
   small zoom levels and export. Folding a container is a separate layout change.

## Other experiences

Replace the contents of the strip rather than stacking rows. The examples
below are for later steps, not additional requirements for the Source PR.

| Experience                                           | What the strip communicates                                                                                                                            |
| ---------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------ |
| [Snapshot](./mockups/context-strip/snapshot.png)     | Combine a collapsed resource's child count with unresolved values. Distinguish incomplete evaluation from compiler warnings.                           |
| [Snapshot diff](./mockups/context-strip/diff.png)    | Added, Changed or Removed, with a property count where useful. Removed means missing from the new prediction, not deleted in Azure.                    |
| [What-If](./mockups/context-strip/whatif.png)        | The reported change and a short summary. Hide unchanged strips by default. A collapsed module can summarize child changes without counting them twice. |
| [Deployment](./mockups/context-strip/deployment.png) | Reported operation state, with timing or a failure summary when available. Keep successful states visible. No report means no strip, not Pending.      |

Keep unmatched results in the change or operation list. In particular, a
deletion may have no node in the proposed graph. The strip complements the
property diff or operation details; it does not replace them.

![What-If: shop-web-01 has three modified properties, shop-api would be created, and unchanged resources have no strip.](./mockups/context-strip/whatif.png)

Mockups use illustrative data and Microsoft Azure architecture icons.
