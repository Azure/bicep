# Visual designer: shipped stages

This is the record of stages 0 through 6a. See the [roadmap](./roadmap.md) for future stages.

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

## Stage 0: viewer safety and undo foundation (complete)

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
   text-field histories remain separate. See [Undo and redo](./undo-redo.md).

## Stage 1: theme and palette (complete)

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
becomes the default remains open (see [decisions](./roadmap.md#open-questions)),
pending testing with popular custom themes.

**Palette organization.** Browsing has three views, chosen with tabs below the search box and kept
across palette reopen: **Featured** (the common providers, in the curated order), **Recent** (types
dropped onto the canvas this session, newest first, up to eight), and **All** (every provider,
Microsoft first, each alphabetically). Search covers the whole catalog and hides the tabs while a
query is entered. Provider browsing, scope filtering, lazy catalog loading, progressive rendering,
and API-version selection are unchanged. Recent is session-local; persisting it, and adding
Favorites, waits on the same user-wide versus workspace decision.

## Stage 2: module presentation and controls (complete)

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

## Stage 3: remote-module expansion (complete)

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

## Stage 4: resource containers (complete)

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

## Stage 5: navigation and selection (complete)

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

## Stage 6a: node toolbar (complete)

The node toolbar is viewer-only: it makes no source edits and does not depend on the editing
setting. [Stage 6b](./designs/refactoring.md#f01-rename-a-resource-or-module) proposes adding rename to it. Keep selection,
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
