# A composable visualization architecture for Bicep

**Proposal for review.** Evolve the visual designer into one VS Code application for
visualizing, authoring, comparing and deploying Bicep. **Bicep Workbench** is an
internal working name. **Build Source first.** An author should be able to open a
template, find a declaration and inspect a module call without losing sight of
its resources. No parameters file, Azure sign-in or editing opt-in is needed.

Start with the [Source experience](./designs/source-experience.md) and
[inspection](./designs/inspection.md). These are the design decisions for the
next implementation phase, not a description of shipped behavior. The
[implementation sequence](#implementation-sequence) separates this work from
the longer-term vision below.

![Inspecting the observability call while its two child resources remain visible](./designs/mockups/source/module-inspection.png)

## What users see during the transition

| Steps | VS Code experience                                                                                                   |
| ----- | -------------------------------------------------------------------------------------------------------------------- |
| 1-6   | Improve Source in the existing Bicep Visualizer. Keep its commands and the standalone Deploy pane unchanged.         |
| 7-8   | Later, add live Snapshot and revision comparison.                                                                    |
| 9-11  | Offer the new deployment experience as an opt-in. Keep the standalone pane as the default.                           |
| 12    | Once the replacement is ready, introduce the public name and route the existing commands to the unified application. |

Internal package and folder names can change earlier. Keep the Workbench name out of
commands, webview titles, icons and settings until step 12. We can choose between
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
These are proposed Command Palette titles for the step 12 launch, not separate webviews:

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

This is the longer-term architecture, not a prerequisite for Source. Start in
the existing designer. Introduce shared task routing only when a second view
needs it, and extract Bicep-specific UI only for a second application.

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
highlights the matching node. In Source, selection alone does not open the inspector.
An open inspector follows single selection. Keep camera,
positions and selection local to that experience. A second graph on the page should
not follow the first unless the application explicitly links them.

### Build composable components from step 2

**Applications depend on the visualization, not the other way around.** A
walkthrough might explain a proposed architecture before a Bicep file exists.
It should be able to show the graph, center a node and inspect supplied values
without pretending to have an open document.

The [canvas](../src/features/canvas/components/Canvas.tsx) already supplies
Bicep-specific rendering to a generic graph. Keep the same separation as
we change individual components:

- **Data:** The application maps declarations, predicted instances or tool
  results to the data a component displays. A card needs a label and type,
  not a compiler model or a source location. The host supplies layout.
- **Actions:** Supply supported actions rather than checking the host or mode.
  Omit Go to Source when there is no source. Keep an action visible but
  disabled when it is temporarily unavailable, such as Expand during restore.
- **State:** Keep pan, zoom and gestures in the graph. Scope focus, selection
  and expansion to one visualization. A host can coordinate two graphs, but
  mounting a second graph must not make it share the first one's state.
- **Services:** Keep document sync, source undo, module restore and host
  messaging in the application. For example, a Source wrapper can read the
  restoring module IDs and pass a busy state to the container header. The
  header should not subscribe to the Source session.
- **Presentation:** Use theme values supplied by the host. A card should not
  need a VS Code webview to resolve its colors or show keyboard focus.

**Review check:** Can the changed UI render in a component test or Storybook
story with sample data, callbacks, a theme and, where needed, a graph provider?
If it needs a mock document session, VS Code messaging, Azure or an MCP
connection, move that dependency into the application. In step 2, try the
same toolbar and menu with only Center on Node. Test the Source wiring
separately.

Apply this boundary as components change, without a prerequisite reorganization
or new package. Snapshot (step 7) tests reuse with a different data model.
Saved comparisons (step 8) test it without a live document. When a second
application needs the UI, extract what it actually uses, whether that's a
composed graph or individual cards and inspectors. Don't require every host
to assemble a graph from scratch or to mount the entire Workbench.

## Implementation sequence

Step 1 is complete on `main`. Steps 2-6 are the next reviewable changes.
Stop there and try Source on real templates before settling the navigation or
configuration UI for Snapshot. The later steps describe possible follow-on work,
not a requirement to build a generic application shell now.

```mermaid
flowchart TD
    Graph["1. Graph engine (done)"] --> Canvas
    subgraph Source["Next: Source"]
        Canvas["2. Canvas controls"] --> Strip["2.5. Source context strip"]
        Strip --> Explorer["3. File explorer"]
        Explorer --> Resource["4. Resource inspection"]
        Resource --> Containers["5. Module and container inspection"]
        Containers --> Scopes["6. References and scopes"]
    end
    Scopes --> Snapshot["7. Live Snapshot"]
    Snapshot --> Compare["8. Git comparisons"]
    Snapshot --> Deploy["9. Opt-in deployment"]
    Snapshot --> Author["13. Visual authoring"]
    Snapshot --> Chat["14. Copilot and MCP Apps"]
    Deploy --> Changes["10. What-If views"]
    Deploy --> Progress["11. Live dependency graph"]
    Changes --> Parity{"Feature parity verified?"}
    Progress --> Parity
    Parity -->|Yes| Launch["12. Public launch and pane retirement"]
    Parity -->|No| Experiment["Keep the existing pane as default"]
```

### 1. Extract the graph engine (complete)

[PR #20747](https://github.com/Azure/bicep/pull/20747) put layout and interaction
behind a managed React component. [PR #20760](https://github.com/Azure/bicep/pull/20760)
moved the engine into shared UI components. Keep Bicep semantics and the decision
to accept a layout in the application. Don't extract another library for the shell.

### 2. Polish the Source canvas

The [canvas controls branch](https://github.com/Azure/bicep/tree/shenglol/source-canvas-controls)
is based on `main`. This planning branch predates the graph extraction. Use it
for design and mockups, not as the implementation base.
Read the [first change](./designs/source-experience.md#first-change-step-2)
before using the [canvas mockup](./designs/mockups/source/canvas.png). The image
shows the destination across several steps, not the scope of one PR.

Keep the existing Visualizer session, commands and editing opt-in. No new
application, task router, graph extraction or language server protocol is
needed to start. Leave the standalone Deploy pane alone.

**Composition check:** Supply Center on Node without Go to Source. Both the
toolbar and node menu should offer Center and invoke it for their own target,
without a VS Code connection. Keep the creation dock separate from graph controls.

### 2.5. Add the Source context strip

Keep the card body intact. Use [one optional strip](./designs/context-strip.md)
below it for a collapsed resource's child count and the declaration's own
errors and warnings. Start with the child count and stable geometry, then
carry diagnostic counts from the compiler to the card. Don't add condition
markers, corner badges or a node variant selector.

**Composition check:** Render the same card with no strip, a count alone,
diagnostics alone and both together. Clear diagnostics without moving the
card body, its neighbors or the camera. Later steps supply [different strip
content](./designs/context-strip.md#other-experiences) for Snapshot, comparison,
What-If and Deployment. Don't build those integrations in this step.

### 3. Add the file declaration explorer

Open the [declarations panel](./designs/source-experience.md#file-explorer)
from a compact button at the top left. The editor tab already names the file.
Keep the panel scoped to the file. Navigate between an entry and its graph node
without rebuilding the graph. Test a short editor and a long list.

**Composition check:** Give the list a parameter and a resource. It should
report which declaration was activated without reading the document or deciding
whether to reveal source or navigate the graph.

### 4. Inspect a resource in place

Start with a [read-only resource card](./designs/inspection.md#resources).
Fetch configured properties on demand. Verify that a property-only edit refreshes
the card, and that closing inspection restores positions without adding an undo step.

**Composition check:** Render the same card header with and without a property
viewer. Supply the viewer with nested values and arrays directly; it should
support search and Back without fetching properties or mounting an editor.

### 5. Inspect modules and resource containers

Make [expansion and inspection independent](./designs/inspection.md#modules).
Verify all four combinations, including a call with an omitted argument and
visible children. Apply the same rule to resource containers.

**Composition check:** Reuse the container frame with module call details or
resource properties above the child graph. Opening and closing either detail
body must preserve the children's positions and fold states.

### 6. Distinguish referenced resources and scopes

Implement the viewing part of [referenced resources and scopes](./designs/scopes-and-containment.md).
Distinguish `existing` declarations and referenced scopes from deployed resources,
even with editing disabled. Do not introduce source transformations in this step.

**Composition check:** Render a deployed resource and a reference in the same
scope frame using the same card. Supply the distinction as data, independent
of whether the host offers editing actions.

**Source checkpoint:** Open a template beside the editor, inspect a child,
change a property in source and return to the module. Check keyboard navigation,
reduced motion, export and undo with editing both off and on. Reopening the
Visualizer should retain the session. Show Deployment Pane still opens the
standalone app.

## Later phases

### 7. Revisit live Snapshot

Keep the canvas primary. Group declarations, parameters and scope in compact
floating controls at the top left, not a full-width mode bar. The
[earlier instance sketch](./designs/mockups/shell/snapshot.png) illustrates
the graph, not the controls.

- **Open `main.bicep`:** Start with declarations and a passive target scope.
  Choosing a compatible parameters file previews the resulting instances.
  Let the author change or clear that choice.
- **Open `dev.bicepparam` linked to `main.bicep`:** Start with the local
  prediction. Show the entry file as a label, not a picker. Follow its `using`
  declaration. The author can still configure scope and explore the template.
  The file remains editable in the text editor.

Keep scope visible when parameters are supplied. The template fixes the
scope **kind**; the author can supply optional values for local evaluation
without signing in. For example, a resource group template can use a
subscription ID, group name and group location. Show the group name in place
of the generic label when known. Offer only applicable inputs for subscription,
management group and tenant templates. Distinguish placeholders from supplied
values. Never infer a deployment destination from a filename or treat manually
entered preview values as a verified Azure target.

At this point, separate webview readiness and session restoration from
[live document updates](../src/core/hooks/use-document-sync.ts). Extend the
[view manager](../../../../vscode-bicep/src/features/visualization/visualizer-view-manager.ts)
to route a requested task to a new or existing session. Restore older panels as
Source. Persist context, not instructions to execute an action. Distinct inputs,
targets and comparison pairs must be able to coexist.

Let each task supply graph data, layout and supported actions. Reuse the Source
cards and property viewer with predicted values instead of Bicep expressions.
Verify that inspection works without the palette or source undo, and that
omitting a source link removes Go to Source without affecting Center on Node.
Separate measured layout from
the live compilation check in the [layout handler](../../../../Bicep.LangServer/Features/Custom/Visualization/VisualGraphLayoutHandler.cs).
Keep revision checks for live documents and reject late results for replaced
graphs. Verify a saved graph can be inspected and laid out without a document,
Azure session, source edits or module restores.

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

**First Snapshot experiment.** Trace one loop inside a nested module through snapshot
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

### 8. Compare revisions from Git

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

### 9. Build a new opt-in deployment workflow

Open a deployment task with a tab title such as **Deploy main.bicep**, not
**Visualize main.bicep**. Show the graph above a resizable bottom panel.
The panel owns parameter and destination selection. Keep the same indicators
in the same canvas positions, but render them as read-only labels without
chevrons. Changes in the form update the labels and preview together. When
opened from a linked `.bicepparam` file, the file is fixed in the form too.

Allow minimizing, maximizing and restoring the panel, but don't give it a
close button. Minimizing gives the graph more room; it does not switch tasks
or make the canvas inputs editable. Maximizing lets the author work entirely
in the form. Restore the graph camera, selection, form values and scroll
position when returning to the split. Refine the scope picker separately
when implementing it, including how to find and verify an Azure destination.

- Treat the [existing Deploy pane](../../deploy-pane/src/components/App.tsx) as a
  functional reference, not a component to embed. Build the new panel around the
  configuration from step 7. Keep it usable even when the graph is unavailable.
- Separate execution and polling from React state. Investigate moving authentication
  and [Azure operations](../../deploy-pane/src/components/hooks/useAzure.ts) into the
  extension host so the webview receives progress and results rather than access
  tokens. Define how the panel reconnects to an active run before choosing where
  that run lives.
- Support validation, What-If, deployment, outputs, error details and portal links.
  Preserve local deployment and its eligibility checks.
- Gate the new panel and the visualizations in steps 10-11 behind an experimental
  opt-in. Keep the existing deployment commands on their original paths.

**Check:** With the experiment off, verify that the original workflows are unchanged.
With it on, compare the new panel with the standalone pane for both `.bicep` and
`.bicepparam` entry points. Exercise validation errors, cancellation before submission
and local deployment. Opening or restoring a panel must never submit a deployment.

### 10. Visualize What-If and deployment stack What-If

Start with one real What-If result. Match changes to predicted instances by scoped
resource ID. Reuse the comparison inspector for property changes. Keep changes with
no predicted counterpart visible, especially deletions. Label what is being compared:
a saved prediction is not the current state in Azure.

Add deployment stack What-If as a separate result source. Preserve stack-specific
actions such as detaching a resource rather than displaying them as deletions.

**Check:** Select a modification in the list and inspect it on the graph, then select
a node and find its row. Verify that a deletion with no current declaration remains
inspectable and a detach is distinguishable from a delete.

### 11. Animate real-time deployment progress on the dependency graph

Use the [context strip](./designs/context-strip.md#other-experiences) for
reported operation states. The [early deployment sketch](./designs/mockups/shell/deployment.png)
is not a final panel layout.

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

### 12. Launch the unified application and retire the standalone Deploy pane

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

### 13. Complete visual authoring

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

### 14. Reuse the components in chat

Treat Copilot Canvas and MCP Apps as separate entry points, not modes of the
VS Code application. Each host owns its lifecycle, input and messaging. Use
the walkthrough to decide whether they can also share playback controls.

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
