# Source experience

[Visualization plan](../visualization-plan.md#source-roadmap) · [Context strip](./context-strip.md) · [Node inspection](./inspection.md)

Source shows declarations, not predicted deployment instances. Open a template
without signing in, choosing parameters or enabling editing. The next change
is the [file declaration explorer](#file-explorer), not a new application.

## Canvas controls

[Canvas controls and node actions](https://github.com/Azure/bicep/pull/20769)
are on `main`. The screenshot shows the Visualizer playground with `myModule`
selected. The DEV and theme buttons belong to the playground, not VS Code.

![The selected module contains two resources. Its toolbar appears above the frame, with view controls at the right and the creation dock below.](./screenshots/canvas.png)

| Location      | Behavior to preserve                                                                                                         |
| ------------- | ---------------------------------------------------------------------------------------------------------------------------- |
| Top left      | The passive scope label describes `targetScope`, not a verified Azure destination.                                           |
| Top right     | Zoom In, Zoom Out, Fit View, Reset Layout and Export Graph. Fit changes the camera; reset changes positions and is undoable. |
| Node          | Go to Source, Expand or Collapse when applicable, and Center on Node. Center pans without zooming or recording history.      |
| Bottom center | Select, Hand and, when editing is enabled, **+** to open the resource palette.                                               |
| Bottom left   | Link document errors to Problems. Show the empty-graph message only if there are no errors.                                  |

The toolbar follows the hovered node, then returns to the selected node.
The menu acts on the right-clicked node. Supply the same actions to both,
but keep their targets independent. Omit unsupported actions and disable
temporarily unavailable ones. See [design principles](../visualization-plan.md#design-principles).

## Context menu

Right-clicking outside the selection selects that node alone. Right-clicking
within a multiple selection preserves the group. Right-clicking the background
never targets a node, even when one is selected.

| Target                                 | Menu                                                             |
| -------------------------------------- | ---------------------------------------------------------------- |
| Single node in Select                  | Go to Source, Expand or Collapse when applicable, Center on Node |
| Background, multiple selection or Hand | Undo and Redo                                                    |

Opening the menu by keyboard uses the selection, or the background when
nothing is selected. History describes the action, not the current selection.
After moving `webVm` and selecting `logs`, the canvas menu offers **Undo:
Move webVm**. A reset is **Undo: Reset Layout** even if only one node moved.
Keep blocked actions visible but disabled.

## Diagnostics

The Problems link reports document errors, not the number of marked cards.
One error on a resource and another outside any declaration give **2 errors**,
regardless of which containers are open.

The [context strip under review](./context-strip.md#source) adds each
declaration's own error and warning counts, plus immediate child counts on
collapsed resources and modules. Keep retry and restore status with the
module, separate from compiler diagnostics.

## File explorer

**Step 3.** Add a compact panel button named **Explore declarations** at
the top left. The VS Code tab already identifies the file. Show its name
only in the open panel header. Don't move the scope label when toggling it.

![Concept for the declaration list with observability selected and expanded. Inspect is a later action.](./mockups/source/module-expanded.png)

- Group this file's parameters, variables, resources, module calls and
  outputs. Omit empty groups. Show types when known and mark errors.
  Don't pull the called module's declarations into the caller's list.
- Float the panel below the button and above the bottom controls. Start
  around 256 px wide. Scroll the list beneath a fixed header. Preserve
  scroll position, selection, zoom and layout when the panel closes.
- Selecting a card highlights its row when one exists. Activating a resource
  or module row locates its graph node. Offer Go to Source for declarations
  without nodes. The list reports activation; the host chooses the action.
- Make the list usable by keyboard in a short, narrow editor. Don't shrink
  the canvas to fit the panel.

## Inspection and navigation

**Steps 4–5.** Add Inspect only when [in-place inspection](./inspection.md)
works. Row activation can then open details for supported declarations.
Selection alone never starts inspection. An open inspector follows single
selection. Keep the explorer and inspector independent; if space is tight,
give details temporary precedence and preserve the list state.

Keep marquee selection, drag, Hand, Select, temporary pan and double-click
to reveal source. Ordinary selection doesn't highlight edges. Dismiss the
innermost surface first and return focus to its invoker. Preserve native
text editing and the designer's [chronological history](../undo-redo.md).
Export the graph, not controls, inspection details or temporary spacing.

Defer Help, a legend, authoring drafts and module creation. Don't introduce
placeholder actions, a mode switcher or deployment inputs in these steps.

## Checks before moving on

1. Navigate a long list by keyboard in a narrow split. Verify the dock,
   error link and declarations button stay reachable in high contrast.
2. Move a node, explore and inspect another node, then undo. Only the move
   is reversed. Undoing the last creation still leaves Redo on empty canvas.
3. Repeat with editing off and on. Inspection stays read-only. With reduced
   motion the same final state appears immediately.

## Icon credits

Source mockups use Microsoft Azure architecture icons and [VS Code Codicons](https://github.com/microsoft/vscode-codicons)
by Microsoft and contributors. Codicons are scaled and recolored under
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
