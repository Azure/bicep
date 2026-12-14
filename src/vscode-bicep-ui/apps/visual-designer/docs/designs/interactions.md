# Shared interactions

These rules apply across the [proposed designs](../roadmap.md#delivery-plan). Mockups illustrate
individual states, not separate implementations. For current behavior see the
[shipped viewer](../shipped-stages.md).

The mockups embed the designer's [Azure icons](../../../../packages/components/src/azure-icon/useAzureSvg.ts)
and [hand cursor](../../src/ui/cursors.ts). [VS Code Codicons](https://github.com/microsoft/vscode-codicons)
by Microsoft and contributors are scaled and colored under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
Keep SVGs self-contained so they render without the extension's icon font.

**Working from a scenario.** Pick a [user goal](../scenarios.md), then read the linked
task before implementing. Prototype unresolved interactions before committing to a layout.
A paired illustration shows two states or alternatives, not two
simultaneous inspectors. Full views establish anchors; panel details show content, not placement.
Use the app's theme tokens and controls rather than copying SVG geometry into product code.
Check entry, success, cancellation and recovery with the same example. When a decision changes,
update the scenario, any illustration and the relevant acceptance check together. Keep earlier
IDs and inbound links stable.

## Selection and source ownership

- **Template** owns all visual authoring. Deployment previews, comparisons and What-If results are read-only.
  Switching away with a dirty inspector follows the [draft rules](#drafts-and-validation).
  Preserve each view's camera and selection separately. Only transfer a selection between views
  with a verified source mapping; let the user choose among multiple instances.
- Select a graph node or an outline entry to inspect **one declaration**. Show its symbol and
  declaring file. Highlight uses on demand without selecting consumers or rearranging the graph.
  **Back** returns to the previous selection and panel state. Multiple selection offers only
  explicit group actions, not a mixed property form.
- The outline belongs to the file being inspected. Selecting a module call shows its **bindings**
  in the caller. **View definition** crosses into the module; label the new file and preserve
  the route back. Never silently retarget a draft when the same module appears twice.
- Keep viewing, searching, and source navigation available with editing off. Hide mutation actions
  in that mode and for published definitions. A writable call to a published module can still be
  edited. For unsupported expressions show the original Bicep and a link to its exact source range.
- Use the [same value editor](./expression-editor.md) for properties, defaults, and arguments,
  but resolve names and validate expressions in the context of the file and field being edited.

## Focus and accessibility

Opening a panel by keyboard moves focus to its first relevant control. Escape dismisses the
innermost picker first; closing a panel returns focus to its launcher. Announce selection, field
errors, and the number of pending changes without moving focus. Provide keyboard alternatives to
dragging, visible focus in both high-contrast themes, and reduced-motion transitions. Use text as
well as color to distinguish required, missing, overridden, and read-only values. Keep the
[meaning of borders](./scopes-and-containment.md#s01-distinguish-references-from-deployments)
independent of selection.

**X04.** From a focused [Add result](./mockups/resources/add-panel.svg), press Enter to open
[the centered form](./mockups/resources/new.svg). Tab through the fields. Enter chooses an
open picker item without submitting. Escape dismisses the picker before the draft. After
confirmation, focus the new node and make its inspector reachable without using the pointer.

## Panels and navigation

**Keep canvas controls in place.** Anchor zoom, Fit View, Reset Layout and Export to the top
right of the designer, with Undo and Redo below when available. Open the [inspector](./graph-exploration.md#g02-find-a-declaration)
or [preview picker](./deployment-preview.md#p01-open-a-preview) to the **left** of that column.
Keep the view switch at top center, the tool dock at bottom center and Help at bottom right.
The [graph legend](./onboarding-and-discoverability.md#h01-read-the-legend) opens above Help,
not in the inspector. Opening, replacing or closing a panel doesn't move these controls.

Size a short results panel to its contents. Long panels scroll between their header and footer.
Keep panel actions inside their panel, not floating over the graph. Opening a panel doesn't
rearrange nodes or trigger a zoom. **Fit View** uses the space clear of panels and controls.

On a narrow editor, show one side panel at a time. While confirming a drop, give the form priority:
flip it to the other side or let it scroll rather than moving the camera. Restore the previous panel
and its scroll position on dismissal.

**Scroll between related fields.** Use one vertical scroll area for the inspector body. Keep the
resource name, search, and pending actions visible. Wheel and touchpad gestures over the inspector
never zoom or pan the canvas, even at the ends of the list. Tabbing to a field brings it fully into
view. No scrollbars inside individual sections or arrays.

## Drafts and validation

Keep one draft per active declaration. Show **Review**, **Discard**, and **Apply** in a fixed
footer when dirty. Count changed values, not interactions. **Review** includes offscreen and
filtered edits; revisiting a field or reverting its change preserves the others. A single field
can be applied directly from its inline preview. See the [batch example](./property-inspector.md#r06-review-changes-across-sections).

**Apply together or not at all.** Moving focus, choosing a suggestion, and scrolling never write to
source. Validate the whole draft, including interactions between fields. Link errors to their fields
even in collapsed sections. Apply one version-checked workspace edit with minimal changes to the
declaring file. Merge edits under a missing parent into one insertion; never replace the entire
resource body. One undo restores the whole batch, including original expressions and formatting.

**Protect unfinished work.** Discard clears the draft. Before changing the selected declaration or
closing a dirty inspector, offer **Apply**, **Discard**, or **Keep editing**. If the document changed,
block Apply and keep the draft available for comparison with the current source. Let the author
copy their proposed values before reloading the declaration and reapplying the changes they still
want. Never replay a change against a different array item just because it now occupies the same index.

![A hidden disk size error blocks the batch. A separate stale draft compares the old size, current source and proposed size before reloading.](./mockups/inspector/recovery.svg)

**X01 and X02.** For the first case, activate the error to reveal and focus the disk size even
if the current search hides it. For the second, copy the proposed value before reloading.
Neither resolving a filter nor copying a draft creates a history step.

## Property diffs

Use the same visual grammar for [draft review](./property-inspector.md#r06-review-changes-across-sections)
and [read-only comparison](./change-review.md#v03-inspect-a-difference). Keep the actions distinct.

- Group by field. Show the parent path once, then the property and its value in monospace.
  Use contiguous, square-edged rows across the available width with a fixed `-` / `+` gutter.
  Tint the row lightly and emphasize the changed value, not the unchanged key. In split view align
  before and after on one baseline. Use just one row for a pure addition or removal.
- Wrap long values under the start of the code, not under the sign. Keep the path available when
  drilling into nested objects. Show surrounding lines only when needed to identify the change.
  Announce Before, After and the full field path. Preserve signs and labels in high contrast.
- A draft shows Bicep source; **Revert** restores one field, not one line. Comparison shows
  evaluated properties or graph changes; source navigation is read-only within the review.

## Undo and redo

- Creations (resources, `existing` references, module references, and new module files), Declare as
  existing resource, renames, applied property batches, node drags, folds, and Reset Layout share one
  chronological undo history.
  A source action applies a normal VS Code edit; undo/redo applies a _new_ minimal
  version- and content-checked edit to the bound Bicep document. This does not pop the native
  editor's original undo element. Direct source changes invalidate designer source replay;
  unaffected layout steps remain available. Reconciliation reads the document, never a
  synthetic webview graph edit. See [Undo and redo](../undo-redo.md).
- A node drag and Reset/Tidy Layout each contribute one layout step at gesture boundaries, not
  per pointer event or animation frame. Keep redo snapshots for nodes absent because their
  designer creation was undone; discard stale IDs after unrelated graph changes. Undo/redo of
  layout steps animates positions without moving the camera, or snaps under reduced motion.
  History lasts for the visualizer session unless persistent layout is separately designed.
- Pan, zoom, focus/selection, opening a drop form, and cancelling an uncommitted placeholder are not
  undo steps. Inline text fields retain normal text-entry undo while focused.
- Do not forward Ctrl/Cmd+Z from a focused webview to VS Code's global Undo: it might affect a
  different editor. While the designer has focus, Ctrl/Cmd+Z calls designer Undo directly, Ctrl/Cmd+Shift+Z
  (or Ctrl+Y on Windows/Linux) calls designer Redo. Do not intercept shortcuts in text fields or
  the source editor. Designer replay is disabled at a conflicting source step after external
  changes; it never guesses which editor undo entry belongs to the designer.
- A rename is a typed reversible transaction: undo renames back and redo renames again, each prepared
  against the current document. New module files (stage 9) and Extract to module (stage 11) span files
  and need multi-file validation before they can join the timeline.

![X03: after creating and moving archive, the first Undo restores its position. The next removes the declaration.](./mockups/understand/history.svg)

Redo both steps after panning. Check that the declaration returns before the move and the
viewport never jumps back. Repeat with focus in a text field to check local text undo.

## Validation and release gates

- **Viewer:** with editing off, the Add tool and every source edit are absent, and navigation,
  selection, graph interactions, export, and double-click-to-source still work. Stage 7's dashed
  resources and frames show with editing on or off.
- **Gestures:** one-pixel pointer moves accumulating past the threshold do not select; true
  clicks select; cancelled drags do not; Hand never moves nodes; V/H/A do not fire while typing.
  Double-click reveals source in Select with editing on or off; a second click on a selected node does
  not rename, and a second click that becomes a drag only moves it. Toolbar buttons, inline inputs and
  drop forms must not start a node move, pan or marquee.
- **Node actions:** one bar follows the hovered node or a single selection without changing layout or
  camera, remains usable under zoom and near viewport edges, and is absent from exports, Hand, active
  gestures, and a multiple selection the pointer is not on; a hovered node's bar settles before it
  shows, and outlasts the trip into it. Its fold button and the context menu share one action and its
  states, and containers keep only their status icons. Rename entry points share eligibility checks;
  Enter commits, Escape/click-away cancel without edits, and failures preserve an editable draft with
  an explicit error. Keyboard focus and text-entry undo remain local.
- **Creation/layout:** a drop form cancelled under pan/zoom creates no file edit, graph node, or
  layout request. Enter alone adds a dropped type with valid defaults. Exercise the
  [mockup flow](./resource-authoring.md#r02-reference-an-existing-resource) by drag and keyboard: picking a parameter must not submit;
  confirmation must write exactly the declaration shown, once. Undo removes only that reference.
  Placing an independent resource doesn't move the camera; module children and edge changes follow
  the documented structural-layout policy.
- **Mutations:** rename, `existing` creation, Declare as existing resource, module references, and new
  module files handle stale documents and invalid input explicitly, preserve correct graph metadata,
  and undo/redo through VS Code. Check interleaving with visual drags and direct edits in the source
  editor.
- **Inspector:** exercise the [single edits](./property-inspector.md#r05-edit-nested-values) and the
  [three-field batch](./property-inspector.md#r06-review-changes-across-sections). Check that scroll, search, and Back preserve
  the draft and camera. Revert one field and apply the other two; one undo restores both, preserving
  comments and untouched expressions. An invalid hidden field, a stale document, or Discard must
  leave every field unchanged in source.
- **Presentation:** light/dark custom themes, both high-contrast modes, export overrides, dashed
  `existing` resources, and referenced frames remain legible, stay distinct from drag previews, and
  reflect actual source state.
- **Scope identity:** whitespace-only edits between tokens keep the same frame. Different subscriptions,
  two instances of the same module, or distinct loop bindings must never merge. A group declared
  `existing` stays dashed after collapse and expansion.
- **Module presentation (stage 2):** available module children can be manually collapsed and expanded
  without source edits. Collapsed modules are recognizable as modules, with accessible names and
  controls, and stay legible in themes and exports. Toggles animate, respect reduced motion, and
  preserve boundary dependencies, camera context, and unaffected node positions.
- **Remote modules (stage 3):** linked remote source supplies child resources with working source links
  and the same collapse/expand controls as local modules. Unavailable source is explained explicitly,
  graph refreshes respect the user's collapsed state, and remote modules carry the cloud emblem.
- **Resource containers (stage 4):** containers follow the agreed containment rules, including nested
  containers, and remain distinct from modules. Node IDs survive reparenting, edges that cross a
  container boundary stay visible and lay out sensibly, and containers stay legible in themes and
  exports with editing disabled. A resource without children stays a resource node.

Use focused language-server and extension tests for source edits and gates; Vitest for graph
metadata, layout, and history; and Playwright for viewer compatibility, pointer/keyboard
interactions, theme/export, and source/visual undo scenarios.
