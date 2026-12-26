# Source experience

[Visualization plan](../visualization-plan.md#implementation-sequence) · [Context strip](./context-strip.md) · [Node inspection](./inspection.md)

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
toolbar acts on the node it floats above, the menu on the right-clicked node.
Keep source navigation and module restoration out of the controls themselves.

- Keep the vertical graph controls and passive scope indicator. Change the
  editing-enabled palette launcher to an icon-only **+** with an accessible name.
  Keep the palette, creation behavior and existing editing setting intact.
- Add **Center on Node** to the floating node toolbar and node context menu.
  Preserve Go to Source and the existing container actions.
  Centering pans without changing scale, positions, selection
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
- Keep [document diagnostics](#diagnostics) separate from node errors.
  Change the border color, not its width, and provide an accessible error
  description. Keep ordinary edges neutral. The strip is separate work.

**Not yet:** The declarations button arrives with the explorer (step 3).
Inspect arrives with the working resource inspector (step 4). Defer Help,
including the legend and shortcut reference, to a separate design and PR. Do not
ship placeholder actions, a dock eye, an Undo toast, a view switcher or
deployment inputs. The [inspection design](./inspection.md) is the reference
for steps 4-5; older authoring sketches are not alternative Source layouts.

**Verify this change independently:** Zoom away from 100%, select one node
and right-click another. Center the clicked node and check that scale and undo
history are unchanged. Move a node, select another and check that Undo names
the move. Check Reset Layout, an unavailable source undo, native text-field
undo and reduced motion. In a narrow editor, verify that the dock and error
link remain usable and outside the export.
Update [the shared history test helpers](../../e2e/fixtures.ts) and the
[controls](../../e2e/controls.spec.ts) and [selection](../../e2e/navigation-selection.spec.ts)
tests that currently target the history bar. Preserve the behavioral assertions.
Cover centering in the [node toolbar tests](../../e2e/node-toolbar.spec.ts).
In a component test, supply only Center on Node to the toolbar and menu.
Check that each invokes the supplied action for its target and neither offers
Go to Source. This test needs no document session or VS Code messaging.

## Canvas controls

Select `webVm` to see its actions. Hover over `observability` and its toolbar
temporarily replaces the VM's. Moving away restores the VM's toolbar without
changing selection. The arrow means the VM depends on that module call.
The mockups below show an earlier filename button, error treatment and later
work such as Help. Follow the controls described here and the
[context strip design](./context-strip.md) for node status.

![Selected VM with its node toolbar, passive scope, vertical graph controls, creation dock, errors and Help](./mockups/source/canvas.png)

| Where         | What belongs there                                                                                                                                        |
| ------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Top left      | A compact button opens [file declarations](#file-explorer). The passive scope indicator describes the template's `targetScope`, not an Azure destination. |
| Top right     | Keep the vertical graph controls: Zoom In, Zoom Out, Fit View, Reset Layout, then Export Graph after a divider.                                           |
| On a node     | Offer Inspect, Center on Node and Go to Source in the floating toolbar and node context menu. Containers also have Expand or Collapse.                    |
| Bottom center | Select, Hand and, when editing is enabled, the **+** button for Add. Keep the dock centered on the webview.                                               |
| Bottom left   | Show the document's error count and link to Problems. Show the empty-graph message only when there are no errors. A healthy graph needs no status.        |

Keep zoom and layout out of the creation dock. Fit View changes the camera;
Reset Layout changes node positions and is undoable. Export captures the graph,
not toolbars, the explorer, inspection details, or temporary spacing.

Keep the existing editing gate and palette behavior. The **+** opens the
resource palette above the dock. [Confirmation drafts](./resource-authoring.md)
and [adding modules](./module-authoring.md) are later authoring work. There is
no mode switcher, parameter selector or deployment form in this phase.

## Context menu

Right-clicking a node outside the selection selects it alone. Right-clicking
within a multiple selection keeps the group. Right-clicking the background
never targets a node, even if one is selected.

| Target                                 | Menu, in order                                                   |
| -------------------------------------- | ---------------------------------------------------------------- |
| Single node in Select                  | Go to Source, Expand or Collapse when applicable, Center on Node |
| Background, multiple selection or Hand | Undo and Redo only                                               |

Opening the menu from the keyboard uses the selection, or the background
when nothing is selected. History belongs to the canvas, not an individual
node. Move `webVm`, select `logs` and right-click the background. The menu
offers **Undo: Move webVm**. Name a container drag after the container, not
its children. Use **Undo: Reset Layout** even if only one node moved. Keep blocked actions
visible but disabled. With no step to describe, show just **Undo** or **Redo**.

## Diagnostics

The Problems link uses the document error count, never a count of marked
cards. In the mockup, one error on `nsg` and one outside any declaration
give **2 errors**. Expanding or collapsing a container doesn't change it.

In step 2.5, show the declaration's own error and warning counts in the
[context strip](./context-strip.md#source), whether the node is expanded or collapsed.
Don't infer a parent error from hidden children or turn a module restore
failure into a document diagnostic. Keep the restore explanation and retry
action with the module. Changing diagnostics must not resize the card body
or trigger graph layout.

## File explorer

The VS Code tab identifies the file. Don't repeat its name on the closed
canvas. Give the declarations button a panel icon and an accessible name
such as **Explore declarations**. Toggle it to open a floating list beneath
the controls. Show the filename in the list header. Opening the list should
not move the scope indicator.

![The file button has opened into a declaration list. The observability module is selected and expanded, but its call is not being inspected.](./mockups/source/module-expanded.png)

- List the current file's parameters, variables, resources, module calls and
  outputs. Omit empty groups. Show types where known and mark errors. Do not
  flatten declarations from other files into this list.
- Keep the panel floating, approximately 256 px wide, from below the button to
  just above the bottom controls. Scroll the list under a fixed header.
  Neither opening it nor closing it changes graph layout or zoom.
- Selecting a card highlights its row. Activating a resource or module row
  locates and inspects that declaration. The inspector belongs to the node,
  not to the file panel. Both can be open together. File-only declarations
  need no artificial graph nodes; offer source navigation.
- In a split editor keep the explorer usable instead of shrinking everything
  to fit. When both surfaces won't fit, let inspection temporarily take
  precedence. Keep the declarations button accessible and preserve list position and
  selection when the user returns.

## Selection, history and keyboard

Selection alone never starts inspection. Preserve marquee selection, node
dragging, Hand, Select, temporary pan and double-click to reveal source.
Ordinary selection does not highlight edges.

Keep the designer's [single chronological history](../undo-redo.md). After
undoing creation of the last node, the empty canvas must still offer
**Redo: Create logs** if `logs` was that node. Don't show an Undo toast.

Make every action available by keyboard. Preserve existing shortcuts and
native text editing in text fields. Give icon buttons accessible names.
Dismiss the innermost open surface first and return focus to the invoking
control or node. Respect reduced motion: show
the same end states immediately. Provide a visible focus indicator and don't
rely on color alone in high contrast.

## Checks before moving on

1. With editing off, inspect a resource, reveal its source, reset layout and
   export. Add is absent. With editing on, opening the palette doesn't move
   the graph or hide the error count.
2. Move a node, open and close the explorer, inspect the node, then undo.
   Only the move is reversed. Verify the context menu names that move.
3. Try a long filename, a long list and a narrow split. The declarations button,
   error link and dock remain reachable.

The Source mockups use Azure architecture icons and [VS Code Codicons](https://github.com/microsoft/vscode-codicons)
by Microsoft and contributors. Codicons are scaled and recolored under
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
