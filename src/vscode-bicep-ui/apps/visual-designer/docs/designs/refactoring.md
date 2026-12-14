# Refactoring

[Scenarios](../scenarios.md#canvas-scope-and-cross-cutting-tasks) · [Roadmap](../roadmap.md) · [Undo requirements](../undo-redo.md#extending-the-transaction-contract)

## F01: Rename a resource or module

With resource editing enabled, add Rename to the [node toolbar](../shipped-stages.md#stage-6a-node-toolbar-complete)
and context menu for resources and modules in writable files. A registry-module declaration in a
local file is editable; a declaration inside its published source isn't. `F2` opens the same editor
for a single eligible selection in Select with canvas focus. Don't intercept typing, composition,
focused controls, or modified shortcuts.

Select the current symbolic name in place, including in a container header. Keep the node's size
while drafting. Enter commits once; Escape and clicking away cancel. A failed commit keeps the
draft, focus, and an inline error. Double-click still reveals source. A second click on a selected
node must not start editing or interfere with dragging.

![An invalid rename to webApp keeps the editor open. A valid hostingPlan rename also updates the app's serverFarmId reference.](./mockups/refactoring/rename.svg)

Use the [bound web app](./property-bindings.md#d02-drag-from-a-field) after Apply. Check
that the symbolic reference becomes `hostingPlan.id` while the deployed name stays `shop-plan`.

Resolve the declaration and its references in the live compilation as Rename Symbol does. Reject
invalid, reserved, taken, and shadowed names. A resource or module symbol is local to its declaring
file, which may be a local module rather than the visualized document. Recheck the setting, file
writability, document version, and old text at every range before applying a single workspace edit.

Return the old and new graph IDs for **every instance** of that declaration, including descendants
of renamed modules and affected edges. Remap selection, placement, and collapse state, including
hidden descendants, before the graph update arrives. Undo and redo must reverse the source edit
and the ID mapping together so earlier history steps still work without a reflow.

## M12: Extract a module

Implement and test the language-server refactoring first. It must handle references across the
selection boundary, module parameters and outputs, dependencies, scopes, file creation, and stale
documents. Then expose it from a multiple selection of local declarations, in the node toolbar, as a
dialog that names the module and folder and previews the parameters (what the selection reads from the
file), the outputs (what the file reads from the selection), and the edits, applied as one undoable
workspace edit. Dragging resources into a module frame remains a **visual move only** unless the user
explicitly invokes this refactoring.

![Two selected resources and an extraction preview showing the new file, module name, location input and siteId output.](./mockups/refactoring/extract.svg)

In this variant both resources read a `location` parameter and a caller output reads `webApp.id`.
Review the new file and the replacement call before applying. The caller must now read
`web.outputs.siteId`. Cancel leaves both declarations and the selection in place. Undo follows
the [file safety rules](./module-authoring.md#m03-create-a-module-file).
