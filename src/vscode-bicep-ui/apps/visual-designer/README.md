# Bicep Visual Designer

The visual designer is a React webview for inspecting and editing a Bicep deployment graph. It
supports pan and zoom, source navigation, graph export, and experimental resource creation.

Production runs inside the `vscode-bicep` extension. Development mode runs in a browser against the
fake host in `src/devtools`.

## Development

Use Node.js 22 or later. Install workspace dependencies from `src/vscode-bicep-ui`:

```bash
npm ci
npm run build
```

Run app commands from `apps/visual-designer`:

```bash
npm run dev
npm run build
npm run lint
npm run test
npm run e2e:install
npm run e2e
```

`npm run dev` loads a fake extension host. E2E tests use query parameters such as `catalogDelay` to
make loading and concurrency states deterministic.

**Undo** and **Redo** appear in the canvas context menu, even on an empty graph. While the designer has focus, Ctrl/Cmd+Z undoes,
Ctrl/Cmd+Shift+Z redoes, and Ctrl+Y also redoes on Windows/Linux. These shortcuts do not intercept
text fields or the source editor. VS Code's default Cut/Copy/Paste menu does nothing on the graph,
so the designer suppresses it outside text fields, and offers a node-specific menu instead.
Creation, node moves, and Reset Layout share one session-local history. Each drag and reset is
one step; pan, zoom, and focus are not. Layout undo/redo animates node positions (or snaps under
reduced motion) without editing Bicep or moving the camera.
Undoing an independent resource creation also preserves surviving node positions and the camera.
A resource creation can be undone only while its declaration is exactly as the designer inserted it
and nothing references it, and redone only while its name is free. The language server checks this
with every graph update, so Undo and Redo are enabled only when they will work; edits elsewhere in
the file do not affect them. Failed actions are logged, not shown as canvas notifications. The
editor's native history remains separate. See
[Undo and redo](./docs/undo-redo.md) for the interaction and conflict policy.

The bottom-center dock holds the Select and Hand tools and, when the experimental resource-editing
setting is on, the **+** button (Add Resources), which opens a compact popover. The setting controls only
the Resources tool; everything else, including selection, works with it off. Unimplemented tools are
not shown. The extension also rejects creation and source replay while the setting is off, including
requests started before it was turned off. Module
editing does not implicitly use this resource-only setting; it requires its own opt-in decision before
implementation.

**Select (V)** and **Hand (H)** start the dock. With
Select, a click selects one node, Shift/Ctrl/Cmd+click adds or removes a node, and dragging on the
background draws a marquee that selects the nodes it touches (a container only when enclosed, and
then with everything inside it); Shift+marquee adds to the selection. Alt/Option+drag, or
Ctrl/Cmd+drag, draws a marquee even from a node, such as inside a module's frame, to select some of
the module's nodes. Dragging a node moves it, or the whole selection when it is one of several
selected nodes, as one undo step. With Hand, a left drag pans from anywhere and never selects or
moves nodes; holding Space switches to Hand until it is released, so trackpads can pan without
changing tools. A right drag pans in either tool. The designer draws its own cursors, colored like
the dock's icons (the icon color outlining the dock's surface color): the Codicon `cursor` arrow as
the default and for Select, a pointing hand over buttons and other clickable controls, and an
outlined open hand for Hand and palette drag handles that closes while panning or dragging. Text
fields keep the text cursor. Select shows no grab indicator when a node is pressed, and the active
tool is shown without an accent color. Shortcuts ignore text fields,
composition, and modifier keys, and Space keeps its normal behavior on buttons and other controls.
Selection is independent of focus and paint order. Clicking blank canvas or pressing Escape clears it.
A toolbar floats above the node the pointer rests on, or otherwise above the one selected node, at
screen size whatever the zoom. **Center on Node** pans without zooming or changing selection.
If the pan moves a hovered node and its toolbar away from the pointer, the selected node's
toolbar returns. Expanding or collapsing a selected node keeps keyboard focus on the toggle.
The toolbar also offers **Go to Source** and, for a container, **Collapse** or **Expand**.
Expanding a registry module can first restore its source. The toolbar shows after the pointer settles
on a node, outlasts the trip into it, and hides in Hand, during drags, pans, and marquees, and while a
menu or export is open. Declaration errors use a highlighted border and an accessible description,
separately from module restore status and the document error count.
Right-clicking a node in Select offers only its toolbar actions when it leaves exactly one node selected.
Right-clicking the background, a multiple selection or in Hand offers history only. Shift+F10 or
the Context Menu key opens the menu for the selection or canvas; Escape dismisses it, or leaves the
toolbar, and returns focus to the canvas without clearing selection. Double-click opens source in
Select; Hand does not reveal source.

Each resource shows its API version as a pill: quiet text at rest, with pill chrome revealed on row
hover or focus, and kept when the selection differs from the host default. Clicking it (or pressing
Arrow keys, Enter, or Space
while it is focused) opens a version list; versions load on first focus or open. Resources are added
only by dragging the icon/type area onto the canvas, which inserts the selected version where it is
dropped; clicking or pressing keys on a resource does not insert. A press becomes a drag only after
the pointer moves 4px, so clicks never flash a drag preview, and Escape during a drag cancels only the drag.
The preview follows pointer movement without rerendering the resource node on every move. Choices
survive browsing, searching, and closing the palette until the provider catalog changes. Escape or
toggling Resources closes the popover and restores focus to the dock. The passive top-left target
scope remains visible independently of creation enablement. The palette offers only resource types
that can be deployed at the opened file's `targetScope`, since resources are inserted there as
top-level declarations; changing the scope refreshes the catalog and resets version choices.

The version list opens immediately and shows progress, or an error with retry, until versions
arrive. It renders in the top layer so the palette's scroll area never clips it; Escape closes only
the list, and scrolling or resizing dismisses it.

Browsing the palette has **Featured**, **Recent**, and **All** views, chosen with tabs below the
search box (arrow keys move between them). Featured lists the common providers, Recent the types
dropped onto the canvas this session, and All every provider alphabetically. The chosen view
survives closing the palette. Search always covers the whole catalog and hides the tabs.

The designer uses curated light, dark, and high-contrast palettes for the VS Code theme kind. The
`bicep.visualizer.matchColorTheme` setting (off by default) colors it from the active color theme
instead, keeping curated colors wherever a theme color is missing or lacks contrast. Export's
"Current" theme captures what is shown. See [Theme](./docs/architecture.md#theme).

A floating **dev panel** at the top left stands in for the extension host. Its **Host** section sets
the document target scope, toggles **Resource editing** and **Match color theme**, picks the motion
policy, and replaces the resource catalog; **Graphs** loads the sample graphs, marking the current one;
and **Mutations** changes the current graph (nodes, modules, and edges). The panel collapses to a small
**DEV** tab, and remembers that. The playground's own theme picker switches between VS Code's
built-in color themes. Query parameters set the initial state, and simulate host behavior the panel
does not cover:

| Parameter                                | Purpose                                                                               |
| ---------------------------------------- | ------------------------------------------------------------------------------------- |
| `resourceEditing=false`                  | Start with resource editing off, which hides the Resources tool                       |
| `targetScope=tenant`                     | Initial document scope (`resourceGroup`, `subscription`, `managementGroup`, `tenant`) |
| `catalogDelay=5000`                      | Delay the resource type catalog response in milliseconds                              |
| `versionsDelay=1000`                     | Delay per-type API-version responses in milliseconds                                  |
| `versionFailures=1`                      | Fail the first N version requests to exercise retry                                   |
| `layoutDelay=1500`                       | Delay layout responses in milliseconds, holding layouts and Reset Layout open         |
| `motionPolicy=reduce`                    | Use reduced motion for graph layout and designer undo/redo in the fake host           |
| `withholdGraphUpdatesAfterCreation=true` | Return empty graph updates while a designer-created resource is in source             |
| `skipGraphUpdateAfterUndo=true`          | Withhold an undone creation's removal until the graph changes again                   |
| `replayDelay=2000`                       | Delay the host's undo or redo acknowledgement to exercise gestures during replay      |
| `sourceReplay=unavailable`               | Report every resource creation as no longer replayable, as if edited in the file      |
| `catalogSize=2300`                       | Add N synthetic types shaped like the real Azure catalog, for profiling at scale      |
| `matchColorTheme=true`                   | Start with `bicep.visualizer.matchColorTheme` on                                      |

The fake catalog includes stable, preview, and preview-only fixtures with per-type deployment scopes,
filtered by the selected document target scope like the language server.

## Architecture

| Area           | Responsibility                                                             |
| -------------- | -------------------------------------------------------------------------- |
| `src/app`      | App-wide store, host environment, synchronization, theme, and composition  |
| `src/core`     | The graph of the Bicep file: host protocol, sync, layout, and undo history |
| `src/features` | Product capabilities and their UI                                          |
| `src/ui`       | Workflow-neutral components, motion tokens, and theme                      |
| `src/devtools` | Development-only fake host and controls                                    |
| `src/utils`    | Small shared helpers that do not belong to a library                       |

Dependency direction is enforced by ESLint:

```text
app       -> features, core, ui, utils, devtools
devtools  -> features, core, ui, utils
features  -> core, ui, utils, other feature barrels
core      -> utils
ui        -> utils
utils     -> utils
```

Feature-to-feature imports go through the target feature's `index.ts` and must remain acyclic.

### Source layout

```text
src/
  app/
    App.tsx
    AppEnvironment.tsx
    GlobalStyle.ts
  core/
    atoms/            document, graph, history, pending-changes, settings
    components/
    context/
    hooks/
    __tests__/
    api.ts
    graph-model.ts
    source-graph-coordinator.ts
    types.ts
    undo-history.ts
  features/
    canvas/
      components/
      hooks/
      atoms.ts
    controls/
    export/
    palette/
    dock/
    status/
  ui/
  utils/
```

`core` and feature folders contain only the surfaces they need:

| Surface       | Contents                                               |
| ------------- | ------------------------------------------------------ |
| `components/` | React components                                       |
| `context/`    | Feature-scoped React contexts and consumer hooks       |
| `hooks/`      | Reusable hooks and orchestration                       |
| `api.ts`      | Host message descriptors, payloads, and bound API hook |
| `atoms.ts`    | Feature-owned Jotai state and actions                  |
| `types.ts`    | Shared feature vocabulary                              |
| `__tests__/`  | Unit tests for root-level feature modules              |

Components use PascalCase filenames. Hooks, non-component files, and folders use kebab-case.

### Public boundaries

Each feature and `src/core` exposes one barrel:

- Import other modules through `@/core`, `@/features/*`, `@/ui`, or `@/utils`.
- Import the shared graph from `@vscode-bicep-ui/components` and geometry types from `@vscode-bicep-ui/math`.
- Use relative imports within the same module.
- Export only symbols intended for other modules.

### App environment and state

`AppEnvironment` owns the Jotai store, real or fake message channel, theme, and the app-wide host
synchronization from `@/core`: the document, the resource-editing setting, and motion policy.
`App` mounts `GraphProvider` so `GraphActionsProvider`, `Canvas`, `ControlBar`, and `Dock` share
one `Graph` and camera. A standalone `Graph` creates its own provider.

Use Jotai for shared observable state and local React state for component-local interaction. Prefer
derived and action atoms over exposing writable atoms across feature boundaries.

`GraphActionsProvider` keeps the graph in step with the Bicep file and publishes the actions that
change it through `useGraphActions`:

```ts
interface GraphActions {
  resetGraphLayout(): Promise<void>;
  createResourceAt(resourceType, graphPoint): Promise<void>;
  toggleModuleCollapsed(moduleId): void;
  handleDraggingChange(dragging): void;
  handlePositionsChange(change): void;
  undo(): Promise<void>;
  redo(): Promise<void>;
}
```

`ControlBar` uses them for Reset Layout, `CanvasContextMenu` for Undo and Redo, and `Canvas` for node drags
and module collapse. The canvas feature adds only what depends on
its own element and camera: `useCanvasDropTarget` converts a palette drop's client point to a graph
point. It reads the canvas element from core's `canvasElementAtom`, so the palette can use it without
`Canvas` being an ancestor; export reads the same atom to capture the canvas.

`Graph` treats node IDs as opaque and knows nothing about Bicep, focus, or modules. Containment
comes from each node's `parentId`. `Graph` stacks nodes and edges as nested elements would be: a
parent, then the edges between its children, then each child, so edges are below the nodes they join
and above their parent's frame. The graph brings clicked, dragged or expanded nodes to the front, so
dragging raises a node without focusing it. A node that sits on a sibling container (their target boxes overlap) has its edges
drawn just above that container and below the nodes they join; only that node and the siblings it shares an edge
with are lifted above the container. It reports
gestures for the app to act on: `onDraggingChange`, `onNodeDoubleClick` and
`onNodeClick` on `Graph`. Node content marks its own controls
with `graphInteractiveProps`, so pressing one neither drags or focuses the node nor pans the canvas.

### Using the managed graph

The [graph](../../packages/components/src/graph/components/Graph.tsx) takes the full model, a node renderer and
a layout function. Mount it in a positioned parent with a size. For example:

```tsx
import { Graph } from "@vscode-bicep-ui/components";

<Graph
  nodes={[
    { id: "app", data: "Application" },
    { id: "db", data: "Database" },
  ]}
  edges={[{ id: "uses", sourceId: "app", targetId: "db" }]}
  renderNode={({ data }) => <div>{data}</div>}
  layout={({ nodes }) => new Map(nodes.map(({ id }, i) => [id, { x: i * 240, y: 0 }]))}
/>;
```

The library measures the rendered nodes, calls the layout function with the measured graph
and an `AbortSignal`, and frames and animates the result. Layout may return a map of leaf
centers or `{ positions, bounds }`, synchronously or asynchronously. Returning `null`
withdraws a request. A reset resolves with `applied`, `cancelled` or `failed`. Changing only
node data without changing dimensions or topology reuses an in-flight layout. The designer
supplies a [Bicep layout adapter](./src/core/hooks/use-bicep-layout.ts).

Use `parentId` for containment and `collapsed` to fold a container without removing its
children. A node's optional `position` places it once, not on every render. Enable `draggable`
for moves and `mode="select"` for click and marquee selection. Selection can be controlled with
`selectedNodeIds` and `onSelectionChange`. `onPositionsChange` reports a completed drag or reset,
not individual animation frames. For drags, `nodeId` identifies the grabbed node and
`draggedNodeCount` counts the original targets, not their descendants. `centerNode` preserves scale, whereas `focusNode`
fits the node's bounds. `restorePositions` replays a history patch without recording
another change. Use a ref or `useGraph()` under the provider for these commands, never graph atoms.

Children of `Graph` move and scale with the nodes. They can render even when the graph
is empty or waiting for layout. Put screen-space controls beside `Graph` under a shared
`GraphProvider`, with one graph per provider. `GraphNodeOverlay` is a screen-sized
sibling that follows a node. For pointer events, `clientToGraph` takes browser client
coordinates, not canvas-relative offsets. See the [public contracts](../../packages/components/src/graph/types.ts).

## Graph synchronization

`src/core` keeps a client replica of the server graph. `Graph` owns measurement,
placement, camera framing and animation.

| Module                        | Responsibility                                                        |
| ----------------------------- | --------------------------------------------------------------------- |
| `graph-model.ts`              | Indexed client graph and render comparison                            |
| `use-bicep-layout.ts`         | Adapts measured nodes, revisions, host positions and bounds           |
| `atoms/graph.ts`              | Source graph and graph data for rendering                             |
| `source-graph-coordinator.ts` | Document update coalescing and source mutation serialization          |
| `undo-history.ts`             | Pure undo/redo stacks of layout and source steps                      |
| `GraphActionsProvider.tsx`    | Owns the coordinator, composes the hooks, and provides `GraphActions` |
| `use-graph-sync.ts`           | Reconciles source declarations and document metadata                  |
| `use-module-collapse.ts`      | Collapse and expand                                                   |
| `use-resource-creation.ts`    | Placeholder, extension insertion, and creation history step           |
| `use-undo-redo.ts`            | Undo/redo of layout and resource-creation steps                       |

The source coordinator and graph enforce these rules:

- Reconcile before layout.
- A reset layout takes precedence over automatic layout.
- A `graphChanged` response triggers reconciliation. If only hidden nodes changed, the adapter
  retries the pending request with the new revision instead of losing the reset or reveal.
- Source mutations run serially.
- An update response that overlaps a mutation is discarded and fetched again.
- A response superseded by a document notification is discarded, including its target-scope metadata.
- A reset waits for pending document work and settles on completion, cancellation or failure.

See [Architecture](./docs/architecture.md) for graph synchronization, layout, and resource creation.

## Testing

- Vitest covers atoms, graph model/layout behavior, export state, coordinator ordering, and color-theme derivation.
- Playwright covers canvas interaction, resource creation, catalog loading, palette views, search, theme matching, and export.
- E2E assertions should poll animated state rather than sample positions immediately.

Lint runs with zero warnings and rejects unused disable directives.

## Current limitations

- Webview and extension protocol declarations are not generated from a shared schema.
- Long resource lists are not virtualized.

Known issues are listed under [Errors and limitations](./docs/architecture.md#known-issues).

## Further reading

- [Architecture](./docs/architecture.md)
- [Visual designer ideas](./docs/ideas.md)
- [Project instructions](./.github/instructions/)
