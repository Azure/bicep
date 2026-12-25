# Source experience

[Visualization plan](../visualization-plan.md#implementation-sequence) · [Node inspection](./inspection.md)

Source shows the declarations in a Bicep template, not the resources predicted
for a deployment. Open it without signing in, choosing parameters or enabling
editing. This is the proposed next phase of the existing Visualizer. For
current behavior see [architecture](../architecture.md) on the implementation
branch.

## First change (step 2)

Start from `main` after [the graph extraction](https://github.com/Azure/bicep/pull/20760).
Keep the current canvas mounted. The first change is about the controls around
it, not a new shell or an inspector.

Start [composing the controls](../visualization-plan.md#build-composable-components-from-step-2)
in this change. Have Source supply the actions for a given node to both the
toolbar and context menu. Share the action handlers, not the target: the
toolbar and `F` act on the selection, the menu on the right-clicked node.
Keep source navigation and module restoration out of the controls themselves.

- Keep the vertical graph controls and passive scope indicator. Change the
  editing-enabled palette launcher to an icon-only **+** with an accessible name.
  Keep the palette, creation behavior and existing editing setting intact.
- Add **Center on Node** to the floating node toolbar and node context menu,
  plus `F` for a single selected node. Preserve Go to Source and the existing
  container actions. Centering pans without changing scale, positions, selection
  or history. On `main`, `useGraph().focusNode` fits the node's bounds and can
  change scale. Don't use that behavior as a substitute for centering.
- Move Undo and Redo from the history bar into the canvas context menu. Keep
  them reachable on empty canvas and with no selection, including by keyboard.
  The existing node menu alone is insufficient: undoing creation of the last
  node must still leave a way to redo it. Keep the existing shortcuts and
  replay checks. Describe the next history step,
  not the current selection. The existing `LayoutStep` stores before/after
  positions for both moves and resets. Capture the action when recording it
  rather than guessing from the number of nodes that moved.
- Keep document diagnostics separate from node errors. Place the error mark
  inside the card and add labeled Help with a graph legend and shortcuts.
  Keep ordinary edges neutral.

**Not yet:** The filename button and `D` arrive with the explorer (step 3).
Inspect and `I` arrive with the working resource inspector (step 4). Do not
ship placeholder actions, a dock eye, an Undo toast, a view switcher or
deployment inputs. The [inspection design](./inspection.md) is the reference
for steps 4-5; older authoring sketches are not alternative Source layouts.

**Verify this change independently:** Zoom away from 100%, select one node
and right-click another. Center the clicked node and check that scale and undo
history are unchanged. Move a node, select another and check that Undo names
the move. Check Reset Layout, an unavailable source undo, native text-field
undo, reduced motion and keyboard dismissal of Help. In a narrow editor,
verify that the dock, error link and Help remain usable and outside the export.
Update [the shared history test helpers](../../e2e/fixtures.ts) and the
[controls](../../e2e/controls.spec.ts) and [selection](../../e2e/navigation-selection.spec.ts)
tests that currently target the history bar. Preserve the behavioral assertions.
Cover centering in the [node toolbar tests](../../e2e/node-toolbar.spec.ts).
In a component test, supply only Center on Node to the toolbar and menu.
Check that each invokes the supplied action for its target and neither offers
Go to Source. This test needs no document session or VS Code messaging.

## Canvas controls

Select `webVm` to see its actions. The graph stays in place until the author
chooses an action. The arrow to `observability` means the VM depends on that
module call. The module's children are currently hidden.

![Selected VM with its node toolbar, passive scope, vertical graph controls, creation dock, errors and Help](./mockups/source/canvas.png)

| Where         | What belongs there                                                                                                                                               |
| ------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Top left      | The filename opens [file declarations](#file-explorer). The adjacent scope indicator describes the template's `targetScope`, not an Azure target. It is passive. |
| Top right     | Keep the vertical graph controls: Zoom In, Zoom Out, Fit View, Reset Layout, then Export Graph after a divider.                                                  |
| On a node     | Offer Inspect, Center on Node and Go to Source in the floating toolbar and node context menu. Containers also have Expand or Collapse.                           |
| Bottom center | Select, Hand and, when editing is enabled, the **+** button for Add. Keep the dock centered on the webview.                                                      |
| Bottom left   | Show the document's error count and link to Problems. Show the empty-graph message only when there are no errors. A healthy graph needs no status.               |
| Bottom right  | A question mark and **Help**, styled like the status indicator. Open the legend and shortcuts above the button.                                                  |

Keep zoom and layout out of the creation dock. Fit View changes the camera;
Reset Layout changes node positions and is undoable. Export captures the graph,
not toolbars, the explorer, inspection details, or temporary spacing. An error
badge sits **inside** a card so it can't cover a dependency arrow. The example
has one error on `nsg` and one outside any declaration, so the count is two.

Keep the existing editing gate and palette behavior. The **+** opens the
resource palette above the dock. [Confirmation drafts](./resource-authoring.md)
and [adding modules](./module-authoring.md) are later authoring work. There is
no mode switcher, parameter selector or deployment form in this phase.

## File explorer

Click **main.bicep** or press `D`. The button grows into the left panel and
becomes its header. The file icon and name stay anchored; don't repeat the
filename, add a dropdown chevron or introduce a separate Explorer button.
Toggle the header again to close it. The passive scope label moves alongside it.

![The file button has opened into a declaration list. The observability module is selected and expanded, but its call is not being inspected.](./mockups/source/module-expanded.png)

- List the current file's parameters, variables, resources, module calls and
  outputs. Omit empty groups. Show types where known and mark errors. Do not
  flatten declarations from other files into this list.
- Keep the panel floating, approximately 256 px wide, from the top inset to
  just above the bottom controls. Scroll the list under a fixed header.
  Neither opening it nor closing it changes graph layout or zoom.
- Selecting a card highlights its row. Activating a resource or module row
  locates and inspects that declaration. The inspector belongs to the node,
  not to the file panel. Both can be open together. File-only declarations
  need no artificial graph nodes; offer source navigation.
- In a split editor keep the explorer usable instead of shrinking everything
  to fit. When both surfaces won't fit, let inspection temporarily take
  precedence. Keep the filename accessible and preserve list position and
  selection when the user returns.

## Selection, history and keyboard

Selection alone never starts inspection. Preserve marquee selection, node
dragging, Hand (`H`), Select (`V`), temporary pan with Space and double-click
to reveal source. Ordinary selection does not highlight edges. The legend
can explain their direction without changing selection.

Keep the designer's [single chronological history](../undo-redo.md). Replace
the dedicated history buttons with shortcuts and descriptive canvas context
menu items, for example **Undo move of webVm** and **Redo creation of logs**.
Disable unavailable steps. Don't show a temporary Undo notification.

| Shortcut                                        | Action with the canvas focused                 |
| ----------------------------------------------- | ---------------------------------------------- |
| `D`                                             | Toggle the file explorer                       |
| `I`                                             | Inspect the selected node or close its details |
| `F`                                             | Center the selected node without changing zoom |
| `Ctrl/Cmd+Z`                                    | Undo the last designer action                  |
| `Ctrl/Cmd+Shift+Z` or `Ctrl+Y` on Windows/Linux | Redo a designer action                         |
| `Escape`                                        | Dismiss the innermost open surface first       |

Keep native editing shortcuts in text fields. Make the toolbar and context
menu keyboard accessible, give icon buttons accessible names and return focus
to the invoking control or node on dismissal. Respect reduced motion: show
the same end states immediately. Provide a visible focus indicator and don't
rely on color alone in high contrast.

## Checks before moving on

1. With editing off, inspect a resource, reveal its source, reset layout and
   export. Add is absent. With editing on, opening the palette doesn't move
   the graph or hide the error count.
2. Move a node, open and close the explorer, inspect the node, then undo.
   Only the move is reversed. Verify the context menu names that move.
3. Try a long filename, a long list and a narrow split. The filename, Help,
   error link and dock remain reachable. Opening Help doesn't replace the
   inspector or move the camera.

The Source mockups use Azure architecture icons and [VS Code Codicons](https://github.com/microsoft/vscode-codicons)
by Microsoft and contributors. Codicons are scaled and recolored under
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
