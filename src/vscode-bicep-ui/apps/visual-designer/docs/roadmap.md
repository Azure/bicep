# Visual Designer Roadmap (Proposed)

This document describes the proposed [authoring experience](#target-experience) and its
[delivery plan](#delivery-plan). Stages 0 through 5 and the node toolbar (6a) have shipped.
The remaining stages are proposals, not release commitments. See [Shipped stages](#shipped-stages)
for the decisions the proposals build on and
[Architecture](./architecture.md) for the current graph, layout, and source-edit contracts.

## Product principles

- Preserve the graph-viewing experience when editing is disabled: pan, zoom, selection, local node
  repositioning, double-click-to-source, reset layout, and export must continue to work.
- Keep Bicep source as the source of truth for resources and modules. Visual graph positions and
  transient creation previews must not silently modify it.
- Keep creation **drag-first, and confirm every drop.** Dropping a resource type, a placeholder, or a
  module opens a small form beside a placeholder at the drop point, and nothing edits Bicep until the
  form is confirmed. Enter accepts valid defaults, so the fast path stays drag and Enter. Do not add
  click-to-create as an alternate mouse gesture.
- **Dashed means referenced, not deployed.** Solid nodes and frames are declarations the file deploys;
  dashed ones are resources it only references (`existing`) and resource groups it reaches into but does
  not declare. A preview has a plus sign, a focus-colored outline, and a tint, never a dashed border.
- Keep forms small. The drop form settles what a declaration is: its type, symbolic name, whether it is
  new or existing, and where it lives. The property inspector edits the rest, and raw Bicep stays one
  click away for anything a form does not model.
- Distinguish local visual-layout changes from Bicep edits in both UI and undo behavior. Do not
  imply that moving a node in the graph changes its deployment scope or module membership.
- Prefer focused, reversible edits with explicit errors and a source preview where the change could
  stop deploying or remove existing configuration.

## Current baseline

- `bicep.visualizer.experimental.enableResourceEditing` defaults to false and controls the
  dock's Resources tool. Resource creation is the only source edit available today. The palette is
  drag-only, with a type catalog, API-version choice, and Featured, Recent (session-local), and All
  browsing views; search covers the whole catalog.
- The dock also offers Select (`V`) and Hand (`H`), whatever the setting: click, modifier-click,
  and marquee multi-selection, moving a selection together, right-drag and hold-Space panning, and
  a node context menu with Go to Source and Collapse/Expand. Hand pans from nodes without moving or
  selecting them.
- A node toolbar floats above the node the pointer rests on, or else the one selected node, with
  Go to Source and, for containers, Collapse/Expand, at screen size whatever the zoom. It replaces
  the fold toggle containers used to draw in their headers, which keep only restore progress and
  error status icons.
- The visualizer follows the VS Code theme **kind** (light, dark, high contrast) using curated graph
  palettes by default. The optional `bicep.visualizer.matchColorTheme` setting instead derives the
  colors from the active color theme, falling back to the curated palette where a theme color is
  missing or lacks contrast. Export offers Current and explicit theme choices.
- A correlated resource drop and undo of its independent creation preserve the other
  nodes' positions and the camera. Edge changes and other topology changes can still reflow the
  graph; automatic layout frames a newly opened graph but keeps the camera for one already shown.
- Node clicks use total pointer travel to distinguish dragging, and cancellation does not change
  focus or selection.
- Bicep source edits use a version-checked `WorkspaceEdit` and VS Code's dirty-file/undo behavior;
  the host also rejects resource creation when editing is disabled. Resource creation, node drags,
  folds, and Reset Layout share a session-local **Undo/Redo** timeline through the history-bar buttons
  and shortcuts while the designer has focus. Source replay validates document version and contents;
  visual layout is not persisted.
- Graph nodes do not currently distinguish deployed from `existing` resources (stage 7 adds this).
  Node IDs contain symbolic names; a rename can look like removal and addition to the graph.
- Local modules, and registry modules whose published Bicep source is in the local module cache,
  expand as containers with child resources and can be collapsed manually to look like resource
  nodes. Collapse state is session-local, survives graph refreshes while IDs remain stable,
  and does not edit Bicep source or move the camera and unrelated nodes. A remote module whose source
  cannot be shown has a disabled fold button that says why, and one whose restore failed can be retried.

These details are documented in [Architecture](./architecture.md), the
[dock](../src/features/dock/components/Dock.tsx),
[graph-layout.ts](../src/core/graph-layout.ts),
[theme palettes](../src/ui/theme/themes.ts),
[color theme matching](../src/ui/theme/color-theme.ts), and the
[graph builder](../../../../Bicep.LangServer/Features/Custom/Visualization/VisualGraphBuilder.cs).

## Target experience

The proposed designer has four regions:

- **The dock** holds Select, Hand, and one **Add** tool (`A`). Its panel has two tabs, **Resources** and
  **Modules**, and replaces the Resources palette. Browse in the panel, then place a draft by drag or
  keyboard and confirm it on the canvas (stages 8 to 10).
- **The canvas** draws the graph. Solid nodes and frames are what the file deploys; dashed nodes are
  `existing` resources, and dashed frames are resource groups the file reaches into without declaring
  them (stage 7). The node toolbar and context menu keep viewing actions first and editing actions after
  a separator: Go to Source, Collapse or Expand, Rename, then actions such as **Declare as existing
  resource** on a dashed frame (stage 8) or **Extract to module** on a multiple selection (stage 11).
- **The declarations outline**, on the left, lists what is not a graph node: parameters, variables,
  outputs, types, functions, and imports (stage 12).
- **The property inspector**, on the right, edits the selected node's properties with forms whose
  values can be literals or references. See [editing a field](#mockups-editing-properties),
  [navigating a large schema](#mockups-navigating-a-large-schema), and
  [applying several changes](#mockups-applying-several-changes).

### Mockups: adding a reference

These are proposed states, not screenshots. In this example a subscription-scoped file already deploys
the `logs` module with `scope: resourceGroup(sharedGroup)`. The author wants to **read** a storage
account in that group, not deploy another one.

**1. Find a type.** Two views of the same Add panel, once workspace modules are available. The grip
starts placement; choosing a version or a source doesn't insert anything. Storage accounts are still
discoverable even though this file can't deploy one directly. The existing `logs` call sets its scope
in source; stage 9 can't supply that scope for a new call.

![Resources shows storageAccounts marked Existing only. Modules lists workspace paths and explains why a file at another scope is disabled.](./mockups/add-panel.svg)

**2. Confirm the reference.** Dropping into the frame suggests its scope. The author can check the
resource group and the destination file before committing. The plus sign distinguishes the draft
from a reference even without color.

![A storage draft beside the logs module. The form shows Existing, the storageName parameter, the sharedGroup parameter, and Add reference.](./mockups/confirm-reference.svg)

**3. Inspect the result.** With the later authoring panels open, the outline shows where the two
values come from. The inspector shows only what can be set on this reference, not a form for
reconfiguring the remote account. The solid module and dashed account share a dashed frame.

![The new sharedStorage reference selected between the declarations outline and its inspector. The logs module is still solid.](./mockups/inspect-reference.svg)

The only source change in this example is:

```bicep
resource sharedStorage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storageName
  scope: resourceGroup(sharedGroup)
}
```

On a narrow editor, show one side panel at a time. While confirming a drop, give the form priority:
flip it to the other side or let it scroll rather than moving the camera. Restore the previous panel
and its scroll position on dismissal.

## Delivery plan

Rather than add separate tools for placeholders, resources, and modules, extend one Add panel in
stages: resources first, then workspace modules, then registry modules. This moves the earlier
placeholder proposal from stage 7 to stage 8. Stage 7 now gives viewers a way to recognize the
references that the drop form will create.

Rename (6b) and referenced resources (7) can proceed independently. The outline (12) needs rename,
not the Add panel. Extraction (11) needs workspace modules but need not wait for registry browsing.

| Stage                           | Deliverable                                                                                   | Depends on | Exit criterion                                                                                    |
| ------------------------------- | --------------------------------------------------------------------------------------------- | ---------- | ------------------------------------------------------------------------------------------------- |
| 0 to 6a (shipped)               | Foundations, theme and palette, modules, containers, navigation, selection, and node toolbar  | —          | See [Shipped stages](#shipped-stages)                                                             |
| 6b. Rename                     | Rename resources and modules from the toolbar, context menu, or `F2`                         | 6a         | A rename and its undo preserve selection, positions, and collapse state across graph ID changes    |
| 7. Referenced resources         | Dashed `existing` resources, and dashed frames for resource groups the file does not declare  | 4          | Dashed always means referenced, never deployed; frames group only identical scope expressions     |
| 8. Add panel: resources         | The Add tool and its Resources tab, replacing the palette; one drop form for new and existing | 7          | Every drop is confirmed in one form; nothing edits Bicep until then; placement keeps the camera   |
| 9. Add panel: workspace modules | The Modules tab for this workspace: reference a Bicep file, or create a new one               | 2, 8       | A new file and its declaration are one undoable action; modules arrive collapsed                  |
| 10. Add panel: registry modules | Modules from `br/public`, `bicepconfig.json` aliases, template specs, and typed references    | 3, 9       | Browsing never reads as configuring a registry; an unreachable source says why and can be retried |
| 11. Extract to module           | Move a multiple selection into a new module file                                              | 5, 9       | One language-server refactoring rewrites files and references, previewed and undone as one step   |
| 12. Declarations outline        | Parameters, variables, outputs, types, functions, and imports beside the graph                | 6b         | All are navigable; only declarations with a safe rename are editable                             |
| 13. Property inspector          | Edit literal or expression values across one declaration                                      | 8, 12      | Apply and undo a batch as one edit, preserving comments, formatting, and unknown properties      |
| 14. Collections and conditions  | Repeat (count or for-each) and deploy-if, from the drop form and the inspector                | 8, 13      | Loops and conditions round-trip without losing source the designer does not understand            |
| 15. Property-level dependencies | Drag between nodes to bind a target property to a source property                             | 13         | Edges know their source and target properties, and dragging writes one reference expression       |

### Stage 6b: rename symbolic names

With resource editing enabled, add Rename to the [node toolbar](#stage-6a-node-toolbar-complete)
and context menu for resources and modules in writable files. A registry-module declaration in a
local file is editable; a declaration inside its published source isn't. `F2` opens the same editor
for a single eligible selection in Select with canvas focus. Don't intercept typing, composition,
focused controls, or modified shortcuts.

Select the current symbolic name in place, including in a container header. Keep the node's size
while drafting. Enter commits once; Escape and clicking away cancel. A failed commit keeps the
draft, focus, and an inline error. Double-click still reveals source. A second click on a selected
node must not start editing or interfere with dragging.

Resolve the declaration and its references in the live compilation as Rename Symbol does. Reject
invalid, reserved, taken, and shadowed names. A resource or module symbol is local to its declaring
file, which may be a local module rather than the visualized document. Recheck the setting, file
writability, document version, and old text at every range before applying a single workspace edit.

Return the old and new graph IDs for **every instance** of that declaration, including descendants
of renamed modules and affected edges. Remap selection, placement, and collapse state, including
hidden descendants, before the graph update arrives. Undo and redo must reverse the source edit
and the ID mapping together so earlier history steps still work without a reflow.

### Stage 7: referenced resources and scopes

Viewer-only: no source edits and no setting.

**Dashed existing resources.** Carry an `isExisting` flag from the declaration through the graph
protocol, graph comparison, and rendering. Changing the flag alone is metadata,
not topology, so it never invalidates layout. Draw a dashed border on the node or expanded container,
with "existing" in its tooltip and accessible name instead of a badge. Keep the dashes visible under
selection, focus and error styling, and in grayscale exports. Selection thickens the existing border
and uses the theme's focus color, without a second outline or a tinted fill. Deployed nodes stay solid;
references keep their dashed borders. Use slightly rounded dash ends and space the dashes evenly around
the outline so each corner gets a single, centered dash. Apply the same treatment to frames.

**Referenced resource groups.** An `existing` resource or a module whose `scope` names a resource group
the file does not declare, such as `resourceGroup(sharedSubscription, 'shared-rg')` or
`resourceGroup(rgName)`, is drawn inside a dashed frame for that resource group. Its header shows the
resource group (a literal, or `param:`/`var:` and a name) and, below it, the subscription or "this
subscription"; the tooltip shows the full scope expression. The frame identifies a reference, not
proof that the group exists in Azure or that this file deploys it. Members keep their own borders,
so a module the file deploys stays solid inside a dashed frame.

Group **within one module instance** by the tokens of the resolved `resourceGroup(...)` call, ignoring
whitespace and comments between tokens, never changing literal contents. Include both arguments when
present. Two different parameters stay separate even if they hold the same value at deployment.
Keep stage 4's parent and declared-scope precedence. Don't group unresolved scopes, `resourceGroup()`
(the current scope), or expressions that depend on loop-local bindings. Frames join layout like
containers; dragging a node in or out stays visual-only, and membership comes only from source. Frames
for subscriptions or management groups are out of scope; the subscription is shown in the label instead.
Give frames their own node kind and stable IDs distinct from declaration IDs. A frame has no declaration
to rename or reveal. Offer Collapse/Expand, not Rename or Go to Source; retain source navigation on
each member.

### Stage 8: Add panel, resources

**The Add tool.** Select and Hand stay visible. Editing adds **Add** (`A`) after the divider.
Its panel opens with **Resources**. Keep whole-catalog search pinned at the top. Directly below it,
offer **Resource placeholder** for authors who want to place a resource before choosing its type.
Keep it above Featured, Recent, and All because it doesn't belong to a particular view. While a query
is active, hide the placeholder and the browse tabs so the first row is a match. Clearing the query
restores the previous view. Keep API version selection as today.

Show the Resources and Modules tabs only once Modules arrives in stage 9. The panel steps aside while
a drop is being confirmed and returns with the same query, version choices, scroll position, and focused row.

**Discoverability.** The [catalog](../../../../Bicep.LangServer/Features/Custom/Visualization/ResourceTypeCatalog.cs)
currently filters by where a type can be deployed. Both the panel and the form must also include types
that can be read at a supported scope. For example, in a subscription-scoped file, show storage
accounts as **Existing only**, select Existing on drop, and explain why New is unavailable. Recheck the
chosen API version before inserting; never silently switch a draft between New and Existing.

**Keyboard placement.** With focus on a result's drag handle, Enter starts a draft at the center of
the visible canvas. This is the keyboard equivalent of dropping, not a shortcut to insert. The same
form opens, with no inferred scope from whatever happens to be under the center point.

**The drop form.** Dropping a type and dropping the placeholder open the same form beside a placeholder
at the drop point, in screen space, following pan and zoom:

- The **type is the form's heading**: a select-only dropdown showing the type's icon and name, with the
  API version beside it. Its searchable list overlays the form, so the form keeps its size, and opens
  upward near the bottom of the window. A dropped type fills it in; for the placeholder, the list opens
  first. The default symbolic name comes from the type, which is why the type comes first.
- **Symbolic name** is the first field, pre-filled from the type and selected, and has focus, so typing
  replaces it and Enter accepts it.
- **New** or **Existing.** Both have a **Name**: for New it follows the symbolic name until edited; for
  Existing it is required and starts empty.
- **Resource group**, for Existing only, since Bicep lets `scope` name another resource group only for
  `existing` resources and modules. It suggests the resource groups the file declares (choosing one
  writes `scope: rg`, so the node lands in that container), and dropping onto a resource group container
  or a referenced frame (stage 7) in the destination file fills it in. Preserve the subscription as
  well as the group. Never substitute the current subscription for an expression the form can't
  represent; show the full scope or require an explicit choice. If the file doesn't declare the group,
  the resource joins the frame with the identical scope, or creates one. In a
  subscription-scoped file the field is required for resource-group-level types.
- **Value fields** take literal text, or `param:` and `var:` to reference the file's declarations: typing
  either suggests the matching declarations (those of a fitting type first; others are marked and
  refused), and choosing one shows it as a chip that keeps focus, so Enter still adds and Backspace
  removes it.
- **Confirm.** Show the destination file and label the action **Add resource** or **Add reference**.
  Enter in an open picker accepts only the highlighted choice; Escape closes that picker first.
  Otherwise Enter submits a valid form once. Cancel, Escape, or a click outside dismisses an unsubmitted
  draft without an edit, layout, or history step. A pan isn't a click. On rejection keep the draft,
  show the reason inline, and return focus to the field that needs attention.

**Language server.** Generate `resource <name> '<type>@<version>' existing = { name: ..., scope: ... }`
through the same version-checked creation, correlated placement, and undo as a new resource. Validate
before inserting: the type can be read at the scope, a referenced parameter or variable exists and is a
string, and the file's target scope allows the resource group (resource-group- or subscription-scoped
files only).

**Declare as existing resource.** For a frame in a writable file, preview the declaration and every affected
`scope` before applying. Only offer the rewrite if the expression is valid at file scope and every
member can use the new symbol without changing its target. The action adds
`resource <name> 'Microsoft.Resources/resourceGroups@<version>' existing = { scope: subscription(...), name: ... }`
and rewrites its members' `scope` to `<name>`. The frame then becomes an ordinary declared resource group
and stage 4's containment applies. The symbolic name comes from the resource group's literal name or its
parameter's name (`'shared-rg'` and `sharedResourceGroup` both become `sharedRg`), avoiding every name in
the file. A resource-group-scoped file can declare it this way too. The resulting declared group is
still `existing`, so its border stays dashed. It is one source edit and one undo step.

Do not convert a deployed resource to `existing` in the form. That would stop deploying the resource
and could require deleting configuration. Leave that change to the source editor.

**Placement and layout.** The placeholder is a temporary overlay outside the authoritative graph:
dragging, choosing, Escape, and cancellation neither modify Bicep nor request graph layout. A committed
form becomes a pending declaration at the drop point, then a position. Dropping inside a container is
visual placement only; it must not set a parent, scope, or network relationship, except through the
Resource group field the user confirms.

| Event                                                       | Intended outcome                                                                                                |
| ----------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| Drag, fill in, or cancel a drop form                        | No graph layout, code edit, or camera movement                                                                  |
| Commit an independent explicitly placed resource            | Place it where dropped; do not reflow or auto-fit                                                               |
| Undo an independent explicitly placed resource              | Remove that node; do not reflow surviving nodes or move the camera                                              |
| Commit edges, a module subtree, or other structural changes | Lay out affected nodes if possible; preserve the drop point and camera, with explicit Tidy Layout as a fallback |
| Reset/Tidy Layout requested by the user                     | Recompute layout as requested, with the existing viewport-preservation contract                                 |

Layout already stays put for an independent resource placed by a drop and removed by undo.
Structural changes, such as a resource joining a frame, can still trigger reflow under a fixed
camera. Review those cases before shipping.

### Stage 9: Add panel, workspace modules

**The Modules tab** has a **Source** picker; this stage adds its first source, **This workspace**. It
lists **New module file** first, then the workspace's other Bicep files as paths relative to the
document (capped, so a large workspace cannot stall the panel). A file that targets another scope is
shown disabled, with the reason.

**Referencing a file.** The drop form confirms the symbolic name, from the file's name, and names the
required parameters that will be inserted empty, rather than asking for values: they are usually
expressions best written in source or the inspector. The language server checks that the path is
relative, the file exists, is not the document, does not reference it, and targets the document's
scope, then inserts `module <name> '<path>' = { params: { ... } }` after the last module or resource.
The module arrives collapsed, with the stage 2 appearance, so the initial layout change stays small.

**New module file.** Ask for the file name and folder. Show the resulting relative path and inherit
the caller's target scope, just as for a workspace reference. A blank Bicep file targets a resource
group; for other targets, show and write the matching `targetScope` declaration. Defer other targets
until the form can also express the module's deployment scope. A module without children is a leaf.

Creating the file and declaring the module are one undo step, but file operations aren't atomic.
Before create or redo, check the parent version and require an unused path. Before undo, verify the
parent edit and that the created file is unchanged and not dirty. Never delete a user's subsequent
work. On partial failure, identify which change succeeded and how to recover; don't report success
or record a completed step.

### Stage 10: Add panel, registry modules

The Source picker adds `br/public`, each registry alias in `bicepconfig.json`, and each template spec
alias. Calling it a source, inside the Modules tab, keeps browsing a registry from reading as adding
one. A registry's modules load as the list scrolls, search filters them, and the search box also accepts
a typed `br:` or `ts:` reference. A module's version is chosen before it is dropped. A source that
cannot be reached says why and offers Retry; template specs need Azure sign-in to list.

Resolve the chosen version's target scope and required parameters before enabling confirmation.
If this needs a restore, make it explicit in the form, with Retry and Cancel. A failed lookup leaves
the draft intact; it must not insert a declaration with guessed parameters. Confirmation inserts
the versioned reference with empty required values, as for a workspace module. The node arrives
collapsed; availability of published Bicep source for expansion is a separate stage 3 concern.

### Stage 11: Extract to module

Implement and test the language-server refactoring first. It must handle references across the
selection boundary, module parameters and outputs, dependencies, scopes, file creation, and stale
documents. Then expose it from a multiple selection of local declarations, in the node toolbar, as a
dialog that names the module and folder and previews the parameters (what the selection reads from the
file), the outputs (what the file reads from the selection), and the edits, applied as one undoable
workspace edit. Dragging resources into a module frame remains a **visual move only** unless the user
explicitly invokes this refactoring.

### Stages 12 to 15: authoring beyond the graph

These are captured now because they shape the canvas layout described in
[Target experience](#target-experience). Each needs its own design before it is built.

**Declarations outline (stage 12).** Parameters, variables, outputs, user-defined types, functions, and
imported members are not graph nodes, but authoring needs them. A collapsible outline lists them with
their types and decorators, reveals them in source, and is where new ones are added. Unlike a resource
symbol, a module parameter or output can have callers in other files. Reuse stage 6 rename only for
file-local changes; defer renames that need coordinated edits until multi-file replay is available.
The language server's semantic model already knows these declarations; the graph protocol does not.

**Property inspector (stage 13).** Selecting a node shows a form generated from its resource type: required
properties first, enums as choices, nested objects and arrays as sections, and descriptions from the type
schema. Each field holds a literal or an **expression**, using the same `param:` and `var:` references as the
drop form (stage 8), extended with other declarations' properties; the expression editor offers parameters,
variables, other declarations' properties, and functions (including `list*` functions on resources that
support them), and raw Bicep remains available. Keep a draft for **one declaration**, not one field
or a selection of resources. List unsupported properties without rewriting them. For `existing`,
offer only properties allowed on the reference, not the deployment form. Keep published source read-only.

#### Mockups: editing properties

Here `archive` is a **deployed** storage account in a resource-group-scoped file, unlike the
[`existing` account above](#mockups-adding-a-reference). Each pair shows the same inspector at two
points in an edit.

**Change a nested value.** Expand **Properties** and choose **Cool** for **Access tier**. Show the
Bicep path and a preview next to the field, not in a second dialog. The inspector can't edit the
individual tags returned by `union(...)`, so it shows the expression and links directly to it in source.

![Required storage account fields and a nested access tier edit. Only properties.accessTier changes from Hot to Cool; the tags expression stays intact.](./mockups/edit-property.svg)

**Replace a literal with a reference.** Choose **fx** beside **Location** to open the expression
picker. Show compatible suggestions first and explain why `locations` can't be used. Choosing
`param: location` previews an unquoted identifier, not the string `'location'`. Switching back to
**Literal** before applying restores the original `westus2` draft.

![The Location picker offers parameters, variables, resource properties and functions. Choosing the location parameter previews replacing the westus2 literal before Apply.](./mockups/bind-expression.svg)

#### Mockups: navigating a large schema

**Scroll between related fields.** Use one vertical scroll area for the inspector body. Keep the
resource name, search, and pending actions visible. Wheel and touchpad gestures over the inspector
never zoom or pan the canvas, even at the ends of the list. Tabbing to a field brings it fully into
view. No scrollbars inside individual sections or arrays.

**Find a field without scrolling through the whole schema.** Start with configured properties and
missing required fields. **All** also shows optional fields. Search both labels and Bicep paths across
the schema, including collapsed and unset fields. Show each result's parent path, not just its name.
Opening a result reveals the field; Back restores the query, focus, and scroll position. Browsing an
unset object creates nothing in source.

![A VM inspector scrolled to storage settings and data disks. Searching storageAccountType distinguishes the OS disk from two data disks by name and LUN.](./mockups/browse-properties.svg)

Keep short groups inline. Open a large object or array item at full panel width with a breadcrumb
and Back, rather than indenting fields at every level. Load children on demand. Preserve drafts and
expanded sections when moving between levels.

| Property shape | Example | Editor |
| --- | --- | --- |
| Boolean | Boot diagnostics `enabled` | True or False; distinguish an omitted optional value from `false` |
| Integer | OS disk `diskSizeGB` | Number field with units and inline validation; write a number, not a string |
| Enum | `accessTier` | Choice list, with an expression alternative |
| String array | VNet `addressSpace.addressPrefixes` | One editable CIDR per row, e.g. `10.0.0.0/16`; preserve order |
| Object array | VM `storageProfile.dataDisks` | Summarize by name and LUN; open one disk to edit it |
| Dictionary | `tags` | Key/value rows for a literal object; flag duplicate keys |
| Discriminated object | A typed object with a `kind` discriminator | Show fields for the active variant; use source if switching would discard values |
| Computed collection | `dataDisks: [for disk in disks: ...]` | Show the expression and **Edit in source**, not editable rows for inferred instances |

#### Mockups: applying several changes

**Edit across sections.** In `webVm`, increase the OS disk size, enable boot diagnostics, and update
an environment tag. The footer counts changed values, not keystrokes. Restoring a value removes it
from the count. **Review** shows each path and its Bicep change, including fields hidden by a filter.
Select a path to revisit it or **Revert** just that change. A single edit can use its inline preview
without a separate review step.

![A scrolled VM inspector with three pending edits. Review shows disk size, boot diagnostics and a tag as Bicep diffs, with individual Revert actions and one Apply all button.](./mockups/review-properties.svg)

**Apply together or not at all.** Moving focus, choosing a suggestion, and scrolling never write to
source. Validate the whole draft, including interactions between fields. Link errors to their fields
even in collapsed sections. Apply one version-checked workspace edit with minimal changes to the
declaring file. Merge edits under a missing parent into one insertion; never replace the entire
resource body. One undo restores the whole batch, including original expressions and formatting.

**Protect unfinished work.** Discard clears the draft. Before changing the selected declaration or
closing a dirty inspector, offer **Apply**, **Discard**, or **Keep editing**. If the document changed,
block Apply and keep the draft available for comparison with the current source. Never replay a
change against a different array item just because it now occupies the same index.

#### Later authoring stages

**Collections and conditions (stage 14).** Repeat a resource or module a number of times or for each item
of an array (`[for ... in ...: {...}]`), or deploy it only if a condition holds (`if (...)`), from the drop
form and the inspector. Collections already draw as stacked nodes; conditions need a subtle marker of
their own. Editing an existing loop must keep the parts the designer does not understand, such as a
filtered or nested loop, editable only in source.

**Property-level dependencies (stage 15).** Dragging from one node to another binds a property of the
target to a property of the source, such as a network interface's subnet ID to a subnet's `id`: the user
picks both properties, and the designer writes the reference expression. Edges then need to know their
source and target properties. That is the largest language-server change in this list: dependency
analysis today reports which declarations a declaration depends on, not through which properties. Edges
would carry those property paths, and the canvas could show them when an edge is selected.

## Undo and redo

- Creations (resources, `existing` references, module references, and new module files), Declare as
  existing resource, renames, applied property batches, node drags, folds, and Reset Layout share one
  chronological undo history.
  A source action applies a normal VS Code edit; undo/redo applies a _new_ minimal
  version- and content-checked edit to the bound Bicep document. This does not pop the native
  editor's original undo element. Direct source changes invalidate designer source replay;
  unaffected layout steps remain available. Reconciliation reads the document, never a
  synthetic webview graph edit. See [Undo and redo](./undo-redo.md).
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

## Validation and release gates

- **Viewer:** with editing off, the Add tool and every source edit are absent, and navigation,
  selection, graph interactions, export, and double-click-to-source still work. Stage 7's dashed
  resources and frames show with editing on or off.
- **Gestures:** one-pixel pointer moves accumulating past the threshold do not select; true
  clicks select; cancelled drags do not; Hand never moves nodes; V/H/A do not fire while typing.
  Double-click reveals source in Select with editing on or off; a second click on a selected node does
  not rename, and a second click that becomes a drag only moves it. Toolbar buttons, inline inputs, and
  drop forms do not initiate graph gestures.
- **Node actions:** one bar follows the hovered node or a single selection without changing layout or
  camera, remains usable under zoom and near viewport edges, and is absent from exports, Hand, active
  gestures, and a multiple selection the pointer is not on; a hovered node's bar settles before it
  shows, and outlasts the trip into it. Its fold button and the context menu share one action and its
  states, and containers keep only their status icons. Rename entry points share eligibility checks;
  Enter commits, Escape/click-away cancel without edits, and failures preserve an editable draft with
  an explicit error. Keyboard focus and text-entry undo remain local.
- **Creation/layout:** a drop form cancelled under pan/zoom creates no file edit, graph node, or
  layout request. Enter alone adds a dropped type with valid defaults. Exercise the
  [mockup flow](#mockups-adding-a-reference) by drag and keyboard: picking a parameter must not submit;
  confirmation must write exactly the declaration shown, once. Undo removes only that reference.
  Placing an independent resource doesn't move the camera; module children and edge changes follow
  the documented structural-layout policy.
- **Mutations:** rename, `existing` creation, Declare as existing resource, module references, and new
  module files handle stale documents and invalid input explicitly, preserve correct graph metadata,
  and undo/redo through VS Code. Check interleaving with visual drags and direct edits in the source
  editor.
- **Inspector:** exercise the [single edits](#mockups-editing-properties) and the
  [three-field batch](#mockups-applying-several-changes). Check that scroll, search, and Back preserve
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

## Decisions to confirm before implementation

1. The proposal extends the existing resource-editing opt-in to module rename and references. Is
   that boundary clear enough, and should creating a new file require a separate opt-in?
2. Should "Match VS Code theme" become the default or remain optional after contrast/export testing?
3. If a module drop introduces edges or child nodes, when is limited reflow acceptable versus an
   explicit Tidy Layout prompt?
4. Should Recent persist beyond the designer session, and if Favorites are added, are both
   user-wide or workspace-specific?
5. Resource containers follow the shipped parent and RG/MG scope rules. Should extension resources
   scoped to a resource (role assignments, locks, diagnostic settings) ever be contained?
6. Which resource types need more than the default fields to make a confirmed drop useful?
7. Should the Modules tab remember the last source per workspace?
8. Which [property editors](#mockups-navigating-a-large-schema) should ship first, and which
   should initially link to source?
9. Should referenced frames (stage 7) also group by resolved constant values (`var rg = 'shared-rg'` and
   the literal `'shared-rg'`), and should a referenced subscription ever get a frame of its own?
10. Should Existing also offer resources found in Azure, which needs sign-in?
11. Beyond a required `targetScope`, should a new module file offer starter content such as a `location` parameter?

## Shipped stages

These stages are complete. Their write-ups record the decisions behind the shipped contracts, which the
remaining stages must keep.

### Stage 0: viewer safety and undo foundation (complete)

1. Click-versus-drag detection uses **total pointer travel since pointer-down** and a four-pixel
   threshold. A `pointercancel` does not focus or select a node. Regression tests cover slow,
   multi-event drags and true clicks.
2. Preserve the flag-off experience: no resource creation UI; local drag, pan, zoom,
   double-click-to-source, status, and export stay usable.
3. Resource creation is not rendered when the setting is off. The extension
   rechecks the setting before applying a resource edit, preserves document-version validation,
   and logs failures without showing canvas notifications.
4. The resource-editing opt-in gates resource actions. It does not currently enable module edits.
   All new source-changing actions default to off.
5. Designer-created source edits and local graph movements share a session history with Undo/Redo
   buttons in the control bar and shortcuts while the designer has focus. Source replay applies
   a validated minimal `WorkspaceEdit`, not a focus-dependent VS Code Undo command. Editor and
   text-field histories remain separate. See [Undo and redo](#undo-and-redo).

### Stage 1: theme and palette (complete)

**Match VS Code theme.** The appearance-only `bicep.visualizer.matchColorTheme` setting (off by
default, independent of the editing setting) derives the designer's colors from the active color
theme, including changes between two themes of the same kind. The canvas is the editor background,
so the designer matches the editor beside it, and text and accents take the closest workbench
colors. Nodes and floating bars are a lighter shade of the editor background with the same hue and
most of its tint, in light and dark themes alike (lighter cream on Solarized Light, lighter navy on
Ayu Dark). Nodes take the theme's `editorWidget.border` as is, the outline VS Code draws around the Find
widget and hovers, or the curated border when a theme leaves it out or sets it too faint; edges and
the dot grid keep the curated separation.
Secondary text, such as resource types, is the theme's text color faded toward the node surface rather
than VS Code's default gray description color. Each text and accent
color is checked for contrast (WCAG AA, and higher in high-contrast themes) against what it is
painted on; a theme color that falls slightly short is strengthened along its hue, and the curated
palette for the theme kind supplies any color that is missing, unparseable, or far too faint. Node depth (shadows, border widths) stays curated. Unit tests check every
built-in VS Code theme, including both high-contrast modes. The export preview and "Current" export
use the matched colors; explicit Light/Dark/high-contrast exports stay curated. Whether matching
becomes the default remains open (see [decisions](#decisions-to-confirm-before-implementation)),
pending testing with popular custom themes.

**Palette organization.** Browsing has three views, chosen with tabs below the search box and kept
across palette reopen: **Featured** (the common providers, in the curated order), **Recent** (types
dropped onto the canvas this session, newest first, up to eight), and **All** (every provider,
Microsoft first, each alphabetically). Search covers the whole catalog and hides the tabs while a
query is entered. Provider browsing, scope filtering, lazy catalog loading, progressive rendering,
and API-version selection are unchanged. Recent is session-local; persisting it, and adding
Favorites, waits on the same user-wide versus workspace decision.

### Stage 2: module presentation and controls (complete)

**Collapsed appearance.** A collapsed module is laid out like a resource node: the colored
folder icon, the symbolic name, and a `MODULE` type label. The expanded container's header shows
the smaller folder icon, the name, and the same `MODULE` label inline, the pattern every container
header follows (see [stage 4](#stage-4-resource-containers-complete)). An expanded frame is a region rather
than an object, so it casts no shadow: only nodes and collapsed containers stand above the canvas.
A trailing toggle uses VS Code's `unfold` (expand) and `fold` (collapse) codicons, the same vocabulary as
editor folding. (Stage 6 replaced this toggle with the node toolbar's fold button; see
[stage 6a](#stage-6a-node-toolbar-complete).) The toggle appears while the module is hovered or selected, or when it has keyboard focus, so
graphs with many modules stay uncluttered. The same focus, error, collection, theme, and export
treatment applies in either state, and exports omit the toggle.

**Manual collapse/expand.** Collapse state is a session-local graph projection, independent of the
resource-editing setting. Descendants and internal edges are hidden; dependencies crossing the
boundary terminate at the collapsed module. The container shrinks to the collapsed module at its center while its descendants fade out; expanding grows the
frame back and fades the descendants in. Hidden descendants keep their positions and move with the module,
so they come back exactly where they were, and the camera and unrelated nodes do not move.
The language server lays out the rendered graph for Reset Layout and later graph updates, checking
only that the graph revision it came from is current. State survives refreshes, even while a module is missing or empty. Collapsing or expanding is an undo
step, so undo never changes nodes the user cannot see: undoing a drag inside a module that was collapsed
afterwards expands it first. Stage 3 supplies remote children through the same controls.

### Stage 3: remote-module expansion (complete)

A registry (`br:`) module published with its Bicep source expands like a local module once it is in
the local module cache: its resources and modules, including nested local and registry modules,
appear inside it with the same IDs, hierarchy, and stage 2 controls, and collapsed state survives
refreshes. Revealing a node inside it opens the published source in a read-only `bicep-extsrc:`
document, as Go to Definition does. Published source is not the user's to fix, so its nodes show no
errors.

A registry module that is not in the module cache yet shows the expand toggle. Expanding it restores
that one module, without editing or recompiling the Bicep file, and then opens it; the toggle shows a
progress ring until it has. Nothing in the
designer restores modules in the background. Children that arrive anyway, because the language server
restored a module the document references, leave the module collapsed, so nothing moves until the user
opens it. Children shown for the first time are laid out around the module before it opens, so it opens
as a local module does, leaving the camera and the other nodes in place.

A module has one toggle in every case. When the module's restore failed or its source archive
cannot be read, the toggle shows the error color and the message, and expanding tries again. When the
module has no Bicep source to show (it was published without it, or it is a template spec), the toggle
is disabled and its tooltip says the source is unavailable.

A remote module, from a registry or a template spec, has a cloud pressed into the front of its folder
icon, collapsed or expanded, so it can be told from a local module at a glance. The graph marks it
with `isRemote`. The cloud is drawn in a darker gold from the folder itself, like the folder's tab, so
it reads as one icon in every theme rather than as a badge added on top.

### Stage 4: resource containers (complete)

Draw a resource as a container around the declarations the source places inside it, such as a
resource group (RG) around its modules or a virtual network (VNet) around its subnets. Containment
comes from relationships that define the contained resource's identity or deployment scope, never
from type lists, dependency edges, or visual proximity, so every container is one ARM would also
recognize. The stage is viewer-only: it makes no source edits and does not depend on the editing
setting. Visual containment must not change deployment scope, module membership, or network
configuration.

**Containment rules.** Within one Bicep file, a node's container is, in order of precedence:

1. **Its parent resource:** the resource it is nested in or the one its `parent` property names
   (the compiler's resource ancestors). This covers VNet -> subnet, storage account -> blob
   service -> container, SQL server -> database, and every other child type without a type list.
2. **The resource its `scope` property names**, when that is a declared
   `Microsoft.Resources/resourceGroups` or `Microsoft.Management/managementGroups` resource
   (`scope: rg`). Modules and `existing` resources deployed into an RG or management group (MG)
   declared in the file appear inside it. The compiler already resolves these two types as scopes.

The first version deliberately excludes these; each keeps its dependency edge, if any:

- A scope that only computes a matching name, such as `resourceGroup(rg.name)`: the name can
  resolve to a resource group in another subscription, so it is a reference, not identity. Stage 7
  draws these as dashed referenced frames rather than containers.
- An extension resource scoped to another resource (a role assignment, lock, or diagnostic
  setting with `scope: storageAccount`). These attach to many resources and would turn most of
  them into containers.
- Network membership expressed through property references, such as a NIC's
  `subnet: { id: subnet.id }`. Such references have type-specific meaning, and a NIC can join
  several subnets, so they cannot define a single container.
- A container that is a collection (`parent: vnets[i]`, `scope: rgs[i]`): one node stands for
  many instances, and the index need not map children one-to-one. Nested declarations cannot
  occur under a looped parent (`BCP160`), so only `parent` and `scope` references are affected.
- The file's own target scope, which is not a declared resource; the scope indicator shows it.
  Subscriptions are therefore never containers.

Containment never crosses a file: a module's contents stay inside the module, and the module
itself can sit inside an RG declared in its parent file. Published registry-module source
(stage 3) follows the same rules. A reference that does not resolve, because of an error,
produces no containment.

**Graph contract.** A contained node's `parentId` is its container, but its ID does not change:
it stays the enclosing module path plus its symbolic name. Adding or removing `parent` then
reparents a node without losing its position, collapse state, or undo history, and module paths
stay parseable for registry restore. No code may derive containment from IDs; the devtools
fakes name a resource container explicitly, and only use a sample's ID as shorthand for its module. A resource is a container only while it has children in the
graph: `kind: "resource"` with `hasChildren: true`. A resource with nothing contained, such as a
VM that declares no `extensions` children, stays an ordinary resource node, as a module without
children is a leaf. Adding its first child or removing its last one changes whether it is drawn
around children, which already invalidates layout. The revision already hashes `parentId`, and
a node changing container already invalidates layout.

A dependency from a node on its own container or any other ancestor is implied by the
containment and is dropped, since it would join a node to the frame around it. Every other
dependency stays, which introduces the first edges that **cross container boundaries**, such as
a top-level NIC that depends on a subnet inside a VNet. They are the main implementation cost:

- **Layout.** The MSAGL engine lays out each container's children on their own and assumes that
  every edge joins siblings. A crossing edge instead takes part in layering at the scope that
  contains both ends, between the two ancestors that are siblings there (NIC -> VNet), as the
  collapse projection already lifts edges. It is still drawn to its real endpoints.
- **Paint order.** `lib/graph` paints an edge among the children of its endpoints' shared
  parent. A crossing edge is painted just above the frame of the deeper endpoint's container,
  so it stays visible inside that container and below the node it joins. Outside the container
  it may pass over siblings drawn below the container, another compromise of the single
  stacking context.
- **Collapse.** `projectGraph` already terminates crossing edges at the outermost collapsed
  ancestor at any depth, so no change is needed.

**Collapse.** A resource container collapses and expands with the module toggle, animation, and
undo step. `isCollapsible` becomes "has children" rather than "is a module with children", and
the collapsed set holds node IDs rather than module IDs. Collapsed, a resource container is
simply its resource node. Resource containers start expanded; only remote modules that gain
children are added to the collapsed set automatically.

**Appearance.** Resource and module containers are one family of frames and differ only in their
headers, so the distinction holds in every theme, in high contrast, and in grayscale exports:

- **Header:** every container header shows an icon, the symbolic name, and an inline type label,
  at the same height and padding and with the toggle in the same place. A resource container
  shows its resource type icon and type label (`vnet VIRTUAL NETWORKS`), matching the node it
  collapses to; a module shows the folder icon and `MODULE`.
- **Frame:** both use the module fill (`compoundBackground`), so frames sit a step below the nodes
  inside them, and the ordinary node border. In the curated palettes that border is opaque, so it
  looks the same on the canvas and inside a frame. Expanded frames cast no shadow; nodes and
  collapsed containers keep theirs, so nodes always read as the raised layer. Containers are
  not told apart by border style, tint, or accent: those fight the theme and vanish in high
  contrast.
- **Collapsed:** a collapsed resource container is its resource node. Like a collapsed module, it
  reveals the expand toggle on hover, selection, or keyboard focus rather than always. Stage 6
  moved this toggle into the node toolbar.
- **Shared treatment:** focus, error, collection, theme matching, and export behave as for
  modules, and exports omit the toggle.

**Rollout.** Resource containers ship as a generally available viewer feature, with no setting.
They reshape some existing graphs (a subscription-scope file with an RG and its modules becomes
one large frame), so each step below must be complete enough to release on its own: containers
are never shown without their own appearance or with crossing edges hidden or misplaced.

**Delivered together:** parent and RG/MG scope containment, crossing-edge layout and paint order,
the container appearance, and collapse of resource containers, so no step ships without the
others. The dev playground has resource container, resource group, and nested container samples.

**Tests.** Language-server builder tests cover each rule and exclusion, unchanged IDs when a node
is reparented, and dropped ancestor edges; layout engine tests cover crossing edges. Vitest
covers crossing-edge paint order, projection and collapse of resource containers, and layout
invalidation on reparenting. Playwright or manual checks cover nesting depth, both
high-contrast themes, theme matching, and exports.

### Stage 5: navigation and selection (complete)

- The dock offers Select (`V`) and Hand (`H`), whether or not resource editing is enabled; the
  setting only adds the Resources tool after them. In
  Select, a click selects one node, Shift/Ctrl/Cmd+click toggles a node in the selection, and a
  drag on the background draws a marquee selecting the nodes it touches (a container only when
  enclosed, and then together with everything inside it); a modified marquee adds to the
  selection. Dragging a node moves it, or every selected node when it belongs to a multiple
  selection, as one undo step; a node moves once even when its container is selected too. In
  Hand, a left drag pans even when it starts on a node, and never changes selection or moves
  nodes. A right drag pans in either tool. The designer draws its own cursors, styled like a node
  (a filled shape with a thin outline and a soft shadow) and colored like the dock's icons: the
  outline in the icon color and the fill in the dock's surface, in every theme including matched
  ones. They are the Codicon `cursor` arrow for Select
  and as the default everywhere in the designer, a pointing hand over buttons and other clickable
  controls, and an outlined open hand for Hand and the palette's drag handles that closes while
  panning or dragging. Text fields keep the text cursor. A pan shows the closed hand, and
  pressing or dragging a node with Select shows no indicator at all. The active tool is marked without an accent color. In
  either tool, a trackpad's two-finger swipe pans (Shift+wheel pans
  horizontally), and a pinch, a mouse wheel, or Ctrl/Cmd+wheel zooms. Browsers do not report the
  wheel's device, so a mouse wheel is recognized by its notch-sized steps, at any window zoom up to
  250%. Holding
  Space switches to Hand until it is released (the dock shows Hand meanwhile), so trackpads can
  also drag-pan without changing tools; Space keeps its usual meaning while a button or other control has
  focus, and in text fields.
- A module's frame is a drag handle, so a plain marquee cannot start on it. Alt/Option+drag, or
  Ctrl/Cmd+drag, starts a marquee anywhere, including on a node or inside a module's frame, so
  selecting some of a module's nodes is a modified drag inside it. Together: click a module to select
  it alone, modified-drag inside it to select some of its nodes, and drag a marquee around it to
  select it and everything inside. Shift/Ctrl/Cmd+click also adds individual children. Several Linux
  window managers (KDE, Xfce, and some GNOME setups) take Alt+drag to move windows, so it may never
  reach the designer there; Ctrl+drag is the alternative. A Ctrl/Cmd marquee adds to the selection,
  as other modified marquees do.
- Shortcuts are scoped to the designer webview. Text fields, composition, and modified shortcuts
  are not intercepted. A left drag on the background now draws a marquee rather than panning, for
  everyone: pan with Hand, hold Space, right-drag, or the wheel.
- Selection is separate from focus and paint order. Dragging an unselected node raises it without
  selecting it. Blank-canvas clicks and Escape clear selection. Refreshes preserve surviving
  selections; collapsing a container replaces its selected descendants with the container, and
  removed nodes are forgotten.
- A right click that leaves exactly one node selected opens that node's context menu with Go to
  Source; right-clicking an unselected node selects it first, and no menu opens while several
  nodes are selected. Shift+F10 or the Context Menu key opens the menu for a single selected node,
  Escape dismisses it without clearing selection, and keyboard focus returns to the canvas. There
  is no floating node toolbar until there are actions beyond Go to Source; stage 6 adds one.
- Double-click still reveals source in Select; Hand does not reveal source.
  The stage 6 proposal keeps this gesture in both viewing and editing mode, and introduces explicit
  rename actions instead of making a second click on a selected node start editing.

### Stage 6a: node toolbar (complete)

The node toolbar is viewer-only: it makes no source edits and does not depend on the editing
setting. [Stage 6b](#stage-6b-rename-symbolic-names) proposes adding rename to it. Keep selection,
navigation, source editing, and container presentation as separate intentions: a familiar gesture
must not change meaning when the editing setting changes.

| Intention            | Mouse entry point                                    | Keyboard or alternate entry point                 |
| -------------------- | ---------------------------------------------------- | ------------------------------------------------- |
| Select               | Click a node; clicking it again keeps it selected    | Existing selection and context-menu controls      |
| Go to Source         | Double-click a node, or use its toolbar              | Toolbar button or context menu                    |
| Collapse/expand      | The container's toolbar, shown on hover or selection | Toolbar button or context menu                    |

Double-click continues to reveal the declaration in Select with editing on or off. It does not
rename, expand a container, or reveal source in Hand. A second click on a selected node does not
open an input; a second click that becomes a drag continues to move the node using the stage 0
total-travel threshold. Rename is therefore intentional, not a side effect of selecting or moving.

**Node toolbar (6a, complete).** One compact floating bar of actions for a node, in Select. It shows for the
node the pointer rests on, and otherwise for the one selected node, so a node's actions are a hover
away without changing the selection. One bar shows at a time: hovering another node moves the bar
there, and it returns to the selected node afterwards. No bar is shown for an empty or multiple
selection unless the pointer rests on a node; batch actions remain a later concern.

- **Hover.** The bar follows the pointer only once it settles on a node (150 ms), so sweeping across
  a dense graph does not flash bars, and outlasts the pointer leaving the node (300 ms), so the
  pointer can cross the gap into it. The bar keeps its node while the pointer is over it. The bar is opaque and fades in
  quickly (120 ms, none under reduced motion); translucency would cost its icons contrast just as the
  pointer aims at them, read as disabled, and is not allowed in high-contrast themes. Hovering a container's header targets the container; hovering a node
  inside it targets that node. Touch has no hover: selecting a node shows its bar.
- The icon buttons are **Go to Source**, then **Collapse** or **Expand** for a node that has (or can
  restore) children, then, once 6b ships, **Rename** after a separator, so viewing and editing actions
  stay apart. Tooltips name the actions. Reuse the dock and control bars' floating surface, icon
  buttons, theme, and high-contrast treatment.
- The fold button has every state of a container's fold control: a pair of diagonal arrows drawn
  in the codicon style, pointing out to expand and in to collapse (the `fold` chevrons read as a
  close icon at toolbar size), a
  progress ring while a registry module is restored, the error color and message when its restore
  failed (expanding retries), and a disabled button whose tooltip says why when the module has no
  source to show. Folding is one undo step and is ignored while a source edit or Reset Layout is in
  flight. The context menu offers the same **Collapse** or **Expand** beside Go to Source.
- Right-align the bar just above the node, which for an expanded container is its header, with a
  twelve-pixel gap; over a container wider than the view, align it with the part in view. While it
  holds only a few buttons, this keeps it out of the way of the node's name. It is in screen space,
  so its buttons keep their size at any zoom, outside the measured graph and the export subtree. It
  follows the node through camera, drag, and layout changes without affecting any of them.
- Keep it inside the canvas: when there is no room above, place it below the node, or below an
  expanded container's header. Hide it when its node is out of view rather than pinning it to the
  viewport. Never move the camera to fit it.
- Hide it in Hand, during a node drag, marquee, or pan, while a context menu or export is open, and
  while renaming. It returns afterwards. Presses on it never select, drag, or double-click a node, or
  pan the canvas.
- It is a `toolbar` named for its node, with Left/Right/Home/End moving between its buttons. Showing
  it never takes focus. Escape from it returns focus to the canvas without clearing the selection.

**No fold control inside containers.** The toolbar replaces the toggle that stages 2 to 4 drew in
container headers. That toggle zoomed with the graph, so zoomed out it became too small to hit, and
beside the toolbar there would be two fold controls for one container. The toolbar's button keeps
its size at any zoom. What the user should see without pointing at a container stays in its header,
as a status icon rather than a control: a progress ring while a module is restored, and an error icon,
with the message as its tooltip, when its source could not be loaded. Exports omit both. A container
is recognizable as one without the toggle: an expanded one is a frame around its children, and a
collapsed one is a module folder or a resource with a type label.
