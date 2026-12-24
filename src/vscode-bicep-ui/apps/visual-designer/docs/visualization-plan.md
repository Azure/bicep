# A composable visualization architecture for Bicep

**Proposal for review.** Evolve the visual designer into one VS Code application for
visualizing, authoring, comparing and deploying Bicep. **Bicep Workbench** is an
internal working name. Build a new deployment experience alongside the canvas, using
the standalone Deploy pane as a reference for what users can do today.

## What users see during the transition

| Steps | VS Code experience                                                                                                        |
| ----- | ------------------------------------------------------------------------------------------------------------------------- |
| 1-3   | Keep the existing Bicep Visualizer and Deploy pane. The new application shell is an internal change.                      |
| 4-5   | Add Snapshot and comparison to the Bicep Visualizer.                                                                      |
| 6-8   | Let users opt into the new deployment experience in the Visualizer. Keep the standalone Deploy pane as the default.       |
| 9     | Once the replacement is ready, introduce the public name and switch the existing entry points to the unified application. |

Internal package and folder names can change earlier. Keep the Workbench name out of
commands, webview titles, icons and settings until step 9. We can choose between
Workbench and Studio then without blocking implementation.

## The experience to aim for

An author selects a storage account collection in a Bicep file. They choose a parameters
file and a target scope, switch to **Snapshot**, and see the collection expand into three
accounts. **What-If** highlights a change to one account. The author inspects the property
diff and starts a deployment. The same dependency graph now animates in real time,
showing which resources Azure is provisioning in parallel. If the account update
fails, the author can select its node, open the operation and jump back to the declaration.

The same resource cards and dependency edges should work when the author opens two
saved snapshots from Git without a Bicep file, or asks Copilot to walk through the
dependencies of a resource. Neither experience needs a deployment form, an editing
session, or Azure credentials.

## One application, multiple entry points

Users should be able to find a task without knowing the name of the application.
These are proposed Command Palette titles for the step 9 launch, not separate webviews:

| Command                             | Where it starts                                                                |
| ----------------------------------- | ------------------------------------------------------------------------------ |
| `Bicep: Open Workbench`             | Resume the file's session, or start in Source for a new template.              |
| `Bicep: Open Workbench to the Side` | Open the same experience beside the editor.                                    |
| `Bicep: Visualize Template`         | Focus the source graph without requiring parameters or sign-in.                |
| `Bicep: Visualize Snapshot...`      | Choose inputs and show predicted instances without deploying.                  |
| `Bicep: Run What-If...`             | Review the target and inputs, then ask Azure to predict changes.               |
| `Bicep: Deploy Template...`         | Open deployment configuration. Only explicit confirmation starts a deployment. |

Switching tasks in the same session should reveal the relevant controls, not recreate
the canvas. For example, opening **Deploy Template** from Snapshot should retain the
selected account, parameters and target scope. Opening a different parameters file
for the same template must not silently replace the inputs of a running deployment.

### How the shell could feel

These are design explorations, not three new tabs to ship at once. The same
storage account collection appears in each view. The canvas stays central:
the top answers *what am I looking at?*, the bottom dock is for interacting
with the graph, and the panel follows the selection.

**Source only (steps 2-3).** With just one task there's no switcher. The shell
alone adds no visible controls. Once inspection is available, open the panel
from a node's toolbar. Selecting another node updates the open panel; closing
it keeps the selection. The scope at top left describes the file, not a chosen
deployment target.

![Source with a selected collection and its configured Bicep expressions in a read-only inspector](./designs/mockups/shell/source.png)

**Beside the editor.** If a side panel would leave too little room for the
graph, try a bottom sheet instead. Keep the selected node visible. Neither
opening nor closing the panel should trigger a new layout or reset zoom.

<img src="./designs/mockups/shell/narrow.png" width="440" alt="Narrow Visualizer with the inspector below the graph">

**Snapshot (step 4).** Keep Source usable without a parameters file or a
permanent mode switcher. Try opening a live prediction from a `.bicepparam`
file or from **Parameters** in the declarations outline. The selector in
this early sketch is one alternative, not a requirement. Once in Snapshot,
identify the active file and scope and make it easy to return to Source.
Pick the second account to see its evaluated values and jump back to the
collection that produced it.

![Three predicted storage accounts with the second linked to its loop iteration](./designs/mockups/shell/snapshot.png)

**Deployment (later, opt-in).** Keep the same layout for matching inputs.
The panel now shows operations for a run the user already started. A failed
account and a vault still provisioning can be inspected independently.
What-If and Deploy are actions within Deployment, not additional modes.

![Dark theme showing a failed account, an active vault and a linked operation list](./designs/mockups/shell/deployment.png)

The mockups use Azure architecture icons. The controls use [VS Code Codicons](https://github.com/microsoft/vscode-codicons)
by Microsoft and contributors, scaled and recolored under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

## What to share

**Graph engine.** Draw and measure nodes, edges and containers. Handle geometry,
viewport gestures, hit testing and motion. The engine can animate a container opening
around its children without knowing whether it represents a module or a resource.

**Bicep visualization components.** Give the graph its Bicep meaning: resource cards,
module and scope frames, dependency edges, change indicators and property inspectors.
These are building blocks for both editing and read-only experiences, not another app.
Keep them in Workbench until a second application needs them.

**Applications and hosts.** Choose the data, compose the controls and handle actions.
For example, double-clicking a resource can reveal a declaration in the editor, open
the matching JSON in a Git revision, or do nothing if the host has no source to show.
The resource card should not import a VS Code messaging API to make that decision.

### How the pieces fit together

The arrows show which components each experience uses. Only the VS Code application
needs the authoring and deployment controls.

```mermaid
flowchart TD
    subgraph VSCode["VS Code: one Workbench session"]
        Commands["Visualizer and deployment commands"] --> Shell["Workbench shell"]
        Shell --> Design["Source and authoring"]
        Shell --> Review["Snapshot and comparison"]
        Shell --> Deploy["Deployment panel"]
    end

    Design --> Visuals
    Review --> Visuals
    Deploy --> Visuals
    Copilot["Copilot Canvas"] --> Visuals
    MCP["MCP App"] --> Visuals

    subgraph Shared["Shared UI"]
        Visuals["Bicep visualization components"] --> Graph["Graph engine"]
        Graph --> Viewport["Pan and zoom"]
    end
```

| Experience          | What appears alongside the graph                  | What the application supplies                         |
| ------------------- | ------------------------------------------------- | ----------------------------------------------------- |
| Visual design       | Palette, editable inspector, undo                 | Live declarations, source navigation and edits        |
| Snapshot            | Scope and parameter selectors, instance inspector | Snapshot expansion and links back to declarations     |
| Snapshot comparison | Change list, before/after inspector               | Two saved snapshots and navigation into each revision |
| Deployment          | What-If changes, operation list, error details    | Live operation updates for the dependency graph       |
| Copilot or MCP App  | Explanation and playback controls                 | Graph data and a sequence of steps                    |

Within one experience, the graph, list and inspector share selection. Selecting a row
highlights the matching node; selecting the node opens the same details. Keep camera,
positions and selection local to that experience. A second graph on the page should
not follow the first unless the application explicitly links them.

The [canvas](../src/features/canvas/components/Canvas.tsx) already supplies
Bicep-specific rendering to a generic graph. Apply that same separation to interactions
as Snapshot needs them. A read-only graph should be usable without mounting document
sync, a palette or source undo. Avoid adding a mode flag for every host to one canvas.

## Implementation sequence

Step 1 is complete on `main`. Steps 2-4 give us working Source and Snapshot modes before we
build the new deployment workflow. Git comparison and deployment integration can then proceed
in parallel. Authoring and chat need not wait for the standalone pane to retire.

1. Extract the graph engine into the shared components project (done).
2. Build a Source-only shell behind the existing Visualizer commands.
3. Add read-only inspection and referenced scopes, then prove the graph works without editing.
4. Build reusable deployment configuration controls and switch between Source and Snapshot.
5. Compare saved snapshots and Bicep source revisions from Git.
6. Build a new opt-in deployment workflow alongside the canvas.
7. Visualize What-If and deployment stack What-If results.
8. Animate real-time deployment progress on the dependency graph and trace failures back to source.
9. Launch the unified application and retire the standalone Deploy pane after feature parity.
10. Complete the visual authoring workflows.
11. Reuse the visualization components in GitHub Copilot and MCP Apps.

The arrows show when work can start. The deployment path determines when we can
retire the standalone pane; authoring and chat do not block that launch.

```mermaid
flowchart TD
    Graph["1. Extract graph engine"] --> Shell["2. Internal shell"]
    Shell --> Visuals["3. Reusable visualization"]
    Visuals --> Snapshot["4. Configuration and Snapshot"]
    Visuals --> Chat["11. Copilot and MCP Apps"]
    Snapshot --> Compare["5. Git comparisons"]
    Snapshot --> Deploy["6. Opt-in deployment"]
    Snapshot --> Author["10. Visual authoring"]
    Deploy --> Changes["7. What-If views"]
    Deploy --> Progress["8. Live dependency graph"]
    Changes --> Parity{"Feature parity verified?"}
    Progress --> Parity
    Parity -->|Yes| Launch["9. Public launch and pane retirement"]
    Parity -->|No| Experiment["Keep the existing pane as default"]
```

### 1. Extract the graph engine (complete)

[PR #20747](https://github.com/Azure/bicep/pull/20747) put layout and interaction
behind a managed React component. [PR #20760](https://github.com/Azure/bicep/pull/20760)
moved the engine into shared UI components. Keep Bicep semantics and the decision
to accept a layout in the application. Don't extract another library for the shell.

### 2. Build the internal Workbench shell

- Evolve the [visual designer](../) in place. Give [App](../src/app/App.tsx)
  a canvas area, space for task controls and an optional panel. Keep the graph
  mounted when the panel changes. Start with Source only: no empty panel, mode
  picker, public rename or changes to the standalone Deploy pane.
- Separate webview readiness and session restoration from
  [live document updates](../src/core/hooks/use-document-sync.ts). Subscribe to
  settings and task changes before announcing readiness. A document refresh
  must not overwrite the active task in persisted state.
- Extend the [visualizer view manager](../../../../vscode-bicep/src/features/visualization/visualizer-view-manager.ts)
  to accept the requested task and document context. Handle both opening a panel and
  sending a new task to an already open panel. Route the existing Visualizer commands
  through this path without changing their IDs or titles.
- Reuse the current per-template session for Source. Restore older saved panels
  as Source. Restore the document and active task, never an instruction to execute
  an action. Extend session identity when inputs (step 4) and revision pairs
  (step 5) exist, not before. Different contexts must be able to coexist.

**Check:** Open the Visualizer beside the editor, select and zoom to a resource, then
invoke the same command again. The panel should retain its camera and selection.
Opening another template should not disturb it. **Show Deployment Pane** should still
open the standalone app.

### 3. Separate visualization from editing

Use the first real panel to work out what the shell needs. Split this into
three independently reviewable changes:

1. **Read-only [property inspector](./designs/property-inspector.md).** Show
   configured values, nested objects and arrays for one selected resource.
   Keep expressions as Bicep in Source. Request details on demand, not in
   every graph refresh. Discard stale responses after a selection or document
   change. Leave optional schema fields, drafts and Apply for step 10.
2. **[Referenced resources and scopes](./designs/scopes-and-containment.md).**
   Distinguish `existing` declarations and referenced scopes from deployed
   resources, even with editing disabled. A scope expression isn't proof that
   a group exists in Azure or a target the user chose.
3. **A graph without an editor.** Move document synchronization and editing
   out of the setup required by every graph. Let each task supply graph data,
   a way to request layout and the actions it supports. Keep the palette, drafts
   and source undo in Source. Separate measured layout from the live compilation
   check in the [layout handler](../../../../Bicep.LangServer/Features/Custom/Visualization/VisualGraphLayoutHandler.cs).
   Reuse the layout engine for supplied graphs. Keep revision checks for live
   documents and reject late layout results for replaced graphs.

**Check:** Render a saved snapshot with no open Bicep document or Azure session.
Inspect a resource, resize the view and request layout. No source edits or module
restores should be available. Recheck live editing and undo in Source.

### 4. Build deployment configuration for Snapshot

Build new scope and parameter controls shared by Snapshot and Deployment. Keep
input selection independent of Azure operations so Snapshot can use a `.bicepparam`
file and supplied scope metadata without requiring sign-in. Store the effective inputs
in the session, not in the form, so switching tasks preserves them. Show the effective
target before a What-If or deployment request.

Keep two views of the same deployment inputs. They answer different questions:

- **Source** shows declarations keyed by module and symbol path. It works without
  parameters. An `existing` resource is a reference, not something to deploy.
- **Snapshot** shows instances predicted locally for the chosen inputs. Use the fully scoped ARM
  resource ID to match instances when available. Keep resources without a usable ID
  visible, but don't guess a match from a display name or array position.

#### Live updates by default

Read-only describes what the canvas can edit, not when the prediction was made.
Keep editing in the text editor. For example, changing `siteCount` from 2 to 3
in an unsaved parameters file should add a third predicted site. Changing the
SKU should update the inspector without moving the sites.

![Mockup: changing siteCount to 3 adds shop-web-3 while shop-web-2 stays selected](./designs/mockups/shell/live-snapshot.png)

- Evaluate in memory in the language server, using the selected parameters file
  as the compilation entry point. Read the active workspace's buffers for that
  file, its `using` target and transitive modules, even when the parameters file
  itself isn't open. Reuse [snapshot expansion](../../../../Bicep.Core/Utils/Snapshots/SnapshotHelper.cs);
  don't invoke the command that writes a `.snapshot.json` file.
- Invalidate the displayed prediction immediately when a relevant input changes.
  Include referenced auxiliary files, configuration and scope metadata. Start
  with a 300 ms pause after the last edit before evaluating. Cancel superseded
  work and accept only the latest request for the active inputs, even if
  cancellation arrives too late. Coalesce changes while the view is hidden.
- Keep the last successful graph and inspector together while updating. On a
  compile error, mark them **Out of date**, retain their original input label,
  and show the diagnostic. With no previous result, show the error instead of
  an empty graph. Recover automatically on the next valid edit. Don't present
  a stale source link or an old prediction as a result for a different file.
- Publish the new graph, counts, diagnostics and inspector together. Preserve
  zoom, positions and selection for matching instances. If a selected instance
  disappears, clear its details rather than silently selecting a sibling.
  Keep Source's camera and selection independent.

Only live previews follow edits. Saved snapshots and Git revisions stay fixed.
A running deployment follows operation updates for its submitted inputs, never
later changes in the editor. Refreshing a prediction must not run What-If or deploy.

**Check:** Edit an unsaved nested module with the parameters file closed, then
edit the parameters file itself. Introduce and fix a syntax error. Switch files
while a refresh is in flight and finish the older request last. Verify that no
save, manual refresh or canvas reset is required. Measure edit-to-paint latency
separately from evaluation time, including for large loops.

#### Mapping predicted instances to source

**Start this experiment alongside the shell.** Trace one loop inside a nested module through snapshot
expansion. Determine whether we can retain the module invocation, declaration and loop
iteration for each predicted instance. An ARM ID tells us which resource a deployment
operation targets, but not which line of Bicep produced it. Prefer keeping this mapping
alongside the live snapshot over changing the saved snapshot format.

For example, a single declaration produces three storage accounts. Only the second
account changes. The expansion mapping links it back to source; its scoped ARM ID
links it to both the predicted change and the observed failure.

```mermaid
flowchart LR
    subgraph Source
        Loop["storageAccounts (loop)"]
    end
    subgraph Snapshot
        A["store0"]
        B["store1"]
        C["store2"]
    end
    Loop -->|Iteration 0| A
    Loop -->|Iteration 1| B
    Loop -->|Iteration 2| C
    B -->|ARM ID| Change["What-If: modify SKU"]
    B -->|ARM ID| Failure["Deployment: update failed"]
```

Keep the snapshot tied to the source, parameters and scope that produced it. The
[layout revision](./architecture.md#layout-contract) tracks topology only: changing a
storage account's name expression can change its ARM ID without changing the declaration
graph. If the inputs change while expansion is running, discard the stale result.

Distinguish a condition known to be false from a nested deployment that short-circuited.
If expansion stops, mark the affected part of the snapshot incomplete. Don't present
missing predictions as excluded resources or confirmed removals.

**Check:** Select the collection, switch to Snapshot, verify three instances, then navigate
from an instance back to its declaration. Repeat with a false condition and an unresolved
module input. Where the mapping is unavailable, show what we know without offering a
misleading source link.

### 5. Compare revisions from Git

Read both revisions of `*.snapshot.json` directly. Show added, removed and modified
resources, inspect a property change, and open the corresponding JSON on the correct
side. Keep unchanged resources in place. Only draw relationships supported by the
saved data; a snapshot need not preserve the source graph.

Investigate sharing the CLI's
[snapshot comparison](../../../../Bicep.Cli/Helpers/Snapshots/SnapshotDiffer.cs)
instead of implementing a second set of matching rules in the webview.

Then add a separate Git comparison for Bicep **source**. Resolve each revision's
modules against that revision, not the working tree. Share the inspector and change
indicators, but compare declarations and dependencies rather than predicted ARM IDs.

**Check:** Open two saved snapshots without rebuilding either revision. Select a removed
resource and open its old JSON. Then compare a source-only symbol rename: it should be
visible in the source comparison without implying an Azure resource replacement.

### 6. Build a new opt-in deployment workflow

- Treat the [existing Deploy pane](../../deploy-pane/src/components/App.tsx) as a
  functional reference, not a component to embed. Build the new panel around the
  configuration from step 4. Keep it usable even when the graph is unavailable.
- Separate execution and polling from React state. Investigate moving authentication
  and [Azure operations](../../deploy-pane/src/components/hooks/useAzure.ts) into the
  extension host so the webview receives progress and results rather than access
  tokens. Define how the panel reconnects to an active run before choosing where
  that run lives.
- Support validation, What-If, deployment, outputs, error details and portal links.
  Preserve local deployment and its eligibility checks.
- Gate the new panel and the visualizations in steps 7-8 behind an experimental
  opt-in. Keep the existing deployment commands on their original paths.

**Check:** With the experiment off, verify that the original workflows are unchanged.
With it on, compare the new panel with the standalone pane for both `.bicep` and
`.bicepparam` entry points. Exercise validation errors, cancellation before submission
and local deployment. Opening or restoring a panel must never submit a deployment.

### 7. Visualize What-If and deployment stack What-If

Start with one real What-If result. Match changes to predicted instances by scoped
resource ID. Reuse the comparison inspector for property changes. Keep changes with
no predicted counterpart visible, especially deletions. Label what is being compared:
a saved prediction is not the current state in Azure.

Add deployment stack What-If as a separate result source. Preserve stack-specific
actions such as detaching a resource rather than displaying them as deletions.

**Check:** Select a modification in the list and inspect it on the graph, then select
a node and find its row. Verify that a deletion with no current declaration remains
inspectable and a detach is distinguishable from a delete.

### 8. Animate real-time deployment progress on the dependency graph

Make the dependency graph the main way to follow a deployment. Keep the operation
list alongside it for details. On confirmation, pin the graph to the submitted
template, parameters and scope. Reuse the Snapshot layout when the inputs match.
Show dependencies from the template and map them to instances where known. The
edges explain dependencies; Azure operations tell us what is actually running.

For example, Azure has finished creating a virtual network and is provisioning two
network interfaces in parallel. Both interface nodes animate. As soon as Azure reports
the first VM is provisioning, its node can animate independently of the other branch.

```mermaid
flowchart BT
    VM1["VM 1: no update yet"] -->|depends on| NIC1["Interface 1: provisioning"]
    VM2["VM 2: no update yet"] -->|depends on| NIC2["Interface 2: provisioning"]
    NIC1 -->|depends on| VNet["Virtual network: succeeded"]
    NIC2 -->|depends on| VNet
```

- Match incoming operations to instances by scoped ARM ID. Animate a progress ring
  on each active node. When its state changes, transition to a persistent status
  icon and label. Don't move nodes, reset the camera or replay unchanged animations
  on each poll. With reduced motion, update the icons and labels without animation.
- Leave unreported resources neutral. Don't infer that a resource is running, blocked
  or skipped from the state of its dependencies. If updates stop, show when the last
  update arrived and flag stale status rather than continuing to animate as if live.
- Let authors select a node to see all its operations, or select an operation to
  highlight its node. Keep unmatched operations in the list. From a failed node,
  show the error and link to the declaration when known.

**Check:** Replay two parallel branches where one fails and the other continues.
Verify that only active nodes animate, the failure remains inspectable and reduced
motion conveys the same states. Pause updates and reconnect. Editing the template
must not redirect progress to a new snapshot, and switching tasks must not start a
second deployment or polling loop.

### 9. Launch the unified application and retire the standalone Deploy pane

First verify feature parity with the standalone pane. In one panel, switch from Source
to Snapshot, then run What-If and deploy in Deployment. If the replacement is not ready,
keep it opt-in and defer the public rename.

Choose the public name, remove the experimental opt-in and publish the
[task-oriented commands](#one-application-multiple-entry-points). Update webview
titles, icons and setting descriptions together. Preserve existing settings and
their values.

Route the existing visualizer and deployment pane command IDs, including the side-by-side
variants, to Workbench. Update menus, keybindings, focus contexts and panel restoration.
Preserve the existing prompt-based **Deploy Bicep File...** workflow during migration;
decide separately whether to label it **Quick Deploy...**. Do not silently change an
existing keybinding from a prompt flow to a different deployment action.

**Check before removal:** Restore panels saved by the previous extension version and
run the old commands against the same files. Verify that **Deploy Template...** opens
configuration without submitting a deployment. Only then remove the second app, its
separate view manager and obsolete build and packaging steps.

### 10. Complete visual authoring

Once Source and Snapshot have distinct actions, implement the [authoring ideas](./ideas.md)
in small changes:

1. [Rename a symbol](./designs/rename.md) while preserving selection, positions and undo.
2. [Place a resource or reference](./designs/resource-authoring.md) as a draft. Only
   confirmation changes the file.
3. Extend the inspector to [edit properties](./designs/property-inspector.md), review
   the Bicep diff and apply one undoable change. Trace values through module inputs
   and outputs before offering to edit a shared expression.
4. [Place a module](./designs/module-authoring.md) by reusing a file, then support
   creating a file and its first call together.
5. Extract selected resources into a module after reviewing the required inputs,
   outputs and edits to both files.

**Check:** Cancel a draft without changing source or history. Undo an applied edit
without losing unrelated changes. If a file changed since the draft was created, report the
conflict rather than overwriting it. Keep editing unavailable in comparison views.

### 11. Reuse the components in chat

1. Prototype a read-only walkthrough in GitHub Copilot Canvas. Supply a graph and
   layout without requiring the Workbench document session. Extract only the Bicep
   visualization components this second application actually uses.
2. Add playback steps such as focus, expand and highlight. Let the host describe the
   path; keep timing, interruption and reduced motion in the components.
3. Render the same walkthrough in an [MCP App](https://modelcontextprotocol.io/extensions/apps/overview).
   Bind the UI to structured tool results through the MCP host rather than VS Code
   messages. Keep deployment credentials and source-editing actions out of both hosts.

**Check:** Follow the same dependency path in both hosts, interrupt playback and
inspect a node manually. A missing target should produce an explanation, not a jump
to an unrelated resource.
