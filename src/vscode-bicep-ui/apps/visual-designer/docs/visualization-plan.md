# Bicep visualization roadmap

## Vision

**Next: [explore declarations in the current file](#3-file-declaration-explorer).**
An author should be able to find a declaration, see its dependencies and
inspect a module call without losing sight of its resources. Start in the
existing Bicep Visualizer. None of this requires a parameters file, Azure
sign-in or the experimental editing setting.

Longer term, the same canvas should help authors answer three different questions:

| Experience | Question                                     | Source of truth                                      |
| ---------- | -------------------------------------------- | ---------------------------------------------------- |
| Source     | What did I declare?                          | The current Bicep compilation                        |
| Snapshot   | What instances do these inputs predict?      | Local evaluation of a template, parameters and scope |
| Deployment | What will change, and what is happening now? | Azure What-If results and reported operations        |

For example, select a storage account loop in Source. Supply parameters to
see three accounts in Snapshot. Inspect a What-If change to one account,
then follow its deployment operation back to the declaration if it fails.
Each transition should preserve what the author was looking at when the
mapping is known, without treating a prediction as observed Azure state.

## Design principles

- **Keep the canvas mounted.** The graph, explorer and inspector share
  selection within a task. Switching tasks preserves each task's camera,
  positions and selection. Separate graphs are independent unless the host
  explicitly links them.
- **Consumers render; Graph measures.** The application supplies card content,
  spacing and supported actions. Graph owns bounds, edges, gestures and motion.
  The layout provider arranges the measured graph. It shouldn't need to know
  what a diagnostic strip or an inspector looks like.
- **Resizing is not rearranging.** A label or diagnostic change can resize a
  card around its center and update enclosing frames and edges. Preserve
  neighbors, selection, history and the camera. Use Reset Layout to resolve
  overlaps. Temporary inspection space must not overwrite a user's moves.
- **Visual continuity is not source identity.** A likely rename can carry
  visual state across compilations. Never use a guessed match to authorize
  an edit, replay source history or identify a deployed resource.
- **Supply actions, not host checks.** Omit Go to Source when no source is
  available. Disable Expand while a restore is running. The host owns
  navigation, document sync, restore, authentication and source edits.
- **Share only what another consumer needs.** Keep Bicep-specific components
  in the designer until a second application needs them. Introduce shared
  task routing when a second view needs it, not before building the explorer.

**Review test:** Can a story or component test render the UI with sample data,
callbacks, a theme and, if needed, a graph provider? Test the VS Code wiring
separately. A read-only consumer shouldn't have to mock an editor or Azure.

## Progress

| Step                         | Status                                                                                                           | Outcome                                                                                                                                                          |
| ---------------------------- | ---------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1. Graph engine              | Merged: [#20747](https://github.com/Azure/bicep/pull/20747), [#20760](https://github.com/Azure/bicep/pull/20760) | A shared React component manages graph layout and interaction.                                                                                                   |
| 2. Canvas controls           | Merged: [#20769](https://github.com/Azure/bicep/pull/20769)                                                      | [Node actions, centering and canvas history](./designs/source-experience.md#canvas-controls) in the existing Visualizer.                                         |
| 2.5. Context strip           | In review: [#20778](https://github.com/Azure/bicep/pull/20778)                                                   | [Declaration diagnostics and child counts](./designs/context-strip.md#source), persistent placement, visual rename matching and intrinsic container measurement. |
| 3. File declaration explorer | **Next**                                                                                                         | Navigate between the file's declarations and the graph.                                                                                                          |
| 4. Resource inspection       | Planned                                                                                                          | Explore configured values in place.                                                                                                                              |
| 5. Container inspection      | Planned                                                                                                          | Inspect a call or resource independently of expanding its children.                                                                                              |
| 6. References and scopes     | Planned                                                                                                          | Distinguish what the template deploys from what it references.                                                                                                   |

This branch holds design notes, not the implementation base. See
[architecture](./architecture.md) for the merged behavior and
[the proposed changes in #20778](https://github.com/Azure/bicep/pull/20778/files)
for the work under review. The remaining steps are proposals, not release commitments.

## Source roadmap

### 3. File declaration explorer

Open a [floating declaration list](./designs/source-experience.md#file-explorer)
from a compact button beside the passive scope indicator. The editor tab
already names the file. Show the filename only inside the open panel.

- Group parameters, variables, resources, module calls and outputs. Omit
  empty groups. Don't flatten a called module's declarations into its caller.
- Selecting a card highlights the corresponding row. Activating a graph-backed
  row locates its node; other rows offer source navigation. Don't invent graph
  nodes for parameters or require an inspector to ship the explorer.
- Keep the list independent of navigation policy. It reports the activated
  declaration; the application decides how to reveal it.

**Done when:** Navigate a long list by keyboard in a narrow split editor.
Activate a parameter and a resource, close and reopen the panel, and verify
selection and scroll position. Opening the panel must not rebuild, fit or
rearrange the graph.

### 4. Resource inspection

Make [the resource card itself the inspector](./designs/inspection.md#resources).
Offer Inspect on the node toolbar and menu. Ordinary selection doesn't open
details. Once open, the inspector follows single selection.

- Fetch configured expressions on demand, not predicted values. Search
  nested objects and arrays by name or path. Back restores the previous
  search, scroll position and focus.
- Keep inspection read-only even when creation is enabled. Supply values
  directly to the property viewer; it shouldn't fetch them or mount an editor.
- Refresh on property-only edits even when the topology revision stays the
  same. Discard late results after a compilation or selection change.

**Done when:** Inspect a disk in an array, edit it in source and see the
updated value. Close the inspector without adding an undo step, losing the
selection or reversing a deliberate move.

### 5. Module and resource container inspection

[Expand and Inspect answer different questions](./designs/inspection.md#modules).
Expand reveals children. Inspect shows the call's arguments and outputs, or
the enclosing resource's properties. Put details above the child graph.

- Distinguish supplied arguments, inherited defaults and missing required
  inputs. Show output names and types, not invented runtime values.
- Inspecting a call must not force expansion or restoration. Show what is
  known and explain unavailable information. Return to the same invocation
  when two calls reference the same file.
- Keep child positions and fold states. If a parent hides the inspected
  child, close the details and select the parent.

**Done when:** Exercise all four combinations of expansion and inspection
in both orders, including a call with an omitted argument and a virtual
network containing subnets. Undoing a collapse must not reopen inspection.

### 6. Referenced resources and scopes

Implement the viewing part of [references and scopes](./designs/scopes-and-containment.md).
Use the same card for deployed and `existing` resources. Mark references and
externally supplied scopes with dashed outlines. Keep same-name groups in
different subscriptions distinct. A displayed scope isn't proof of existence.

**Done when:** With editing off, distinguish a deployed resource, an existing
reference and a referenced group. Moving a card must not change its scope.
Turning an expression into a declaration belongs to authoring, not this step.

### Source checkpoint

Try real templates before committing to Snapshot navigation. Open the Visualizer
beside the editor, inspect a child, edit a property and return to the module.
Check keyboard navigation, high contrast, reduced motion, export and undo with
editing both off and on. Reopening the Visualizer should retain the session.
Show Deployment Pane must still open the standalone application.

## Future directions

These steps describe dependencies, not a single queue. Snapshot enables
comparison and deployment. Authoring and chat don't need to wait for launch.
Reuse [one context strip](./designs/context-strip.md#other-experiences)
per task rather than stacking multiple status rows.

### 7. Live Snapshot

**First experiment:** Trace one loop in a nested module through
[snapshot expansion](../../../../Bicep.Core/Utils/Snapshots/SnapshotHelper.cs).
Retain the invocation, declaration and iteration alongside the live prediction.
Use a fully scoped ARM ID for instance matching, not as a source location.
Keep unmatched instances visible; never match by name or array position.

- From `.bicep`, choose, change or clear compatible parameters. From a
  linked `.bicepparam`, follow `using` and keep that entry file fixed.
  Keep controls compact and scope visible. The template fixes the scope kind;
  optional scope values aid local evaluation, not Azure target verification.
- Evaluate in memory from unsaved buffers, including transitive modules,
  auxiliary files and configuration. Invalidate immediately, start with a
  300 ms debounce, coalesce hidden updates and reject stale results even if
  cancellation fails. A topology revision alone cannot identify the inputs.
- Publish graph, counts, details and diagnostics together. On failure, label
  the last successful result **Out of date** with its original inputs, or
  show the error alone. Distinguish false conditions from incomplete expansion.
  Retain matching selections; clear details for vanished instances.

[Live preview mockup](./designs/mockups/shell/live-snapshot.png): change a count
from two to three without saving. Also try an invalid edit, switching files
mid-refresh and a closed parameters file. Measure edit-to-paint latency for
large loops. Refresh must never write a snapshot, run What-If or deploy.

### 8. Git comparisons

Read both saved `*.snapshot.json` revisions without rebuilding either. Reuse
[CLI comparison rules](../../../../Bicep.Cli/Helpers/Snapshots/SnapshotDiffer.cs)
where possible. Keep unchanged instances in place and open removed resources
in the old JSON. Draw only relationships supported by the saved data.

Compare Bicep source separately, resolving modules against each revision's
files. A symbol rename is not evidence of Azure resource replacement. Saved
graphs need layout and inspection without a live compilation or Azure session.

### 9–11. Opt-in deployment, What-If and progress

**9. Deployment.** Use the [standalone pane](../../deploy-pane/src/components/App.tsx)
as a parity reference, not an embedded component. In **Deploy main.bicep**,
put the form below the graph. Minimize, maximize and restore it without losing
inputs, scroll position, selection or camera. The form owns input changes;
canvas labels are read-only. Keep the form usable without a graph.

Share Snapshot inputs but explicitly verify the destination. Support validation,
local deployment eligibility, outputs, errors and portal links. Keep execution
and polling independent of React. Explore host-owned authentication and
reconnection without exposing tokens. Only explicit confirmation submits a run.

**10. What-If.** Match Azure changes by scoped ARM ID. Link the list, graph
and property diff in both directions. Keep unmatched deletions inspectable.
Treat stack What-If separately: detaching a resource is not deleting it.

**11. Progress.** Pin each run to its submitted inputs. Animate only operations
Azure reports active, not states inferred from dependencies. Show persistent
results, stale updates and unmatched operations. Test parallel branches, one
failure, reduced motion and reconnection without duplicate polling or submission.
See the [early deployment sketch](./designs/mockups/shell/deployment.png).

### 12. Launch and migration

Keep the standalone pane as default until parity is verified for both entry
file types. **Bicep Workbench** is a working name, not a public command yet.
Offer task entry points for Source, Snapshot, What-If and deployment in one
application. Restore context, never an execution request. Distinct targets,
input sets and revision pairs must be able to coexist.

Before retiring the old app, verify existing command IDs, side-by-side views,
settings, shortcuts, menus and restored panels. Keep the prompt-based Deploy
Bicep File workflow separate. If parity falls short, keep the experiment opt-in.

### 13. Visual authoring

Start with [symbol rename](./designs/rename.md), then
[resource drafts](./designs/resource-authoring.md), [property editing](./designs/property-inspector.md)
and [module placement](./designs/module-authoring.md). Trace shared expressions
before editing them. Preview multi-file changes before extracting a module.
Cancel without changing source or history; confirm as one undoable edit.
Reject stale drafts rather than overwriting external edits. Comparisons stay read-only.

### 14. Chat and walkthroughs

Prototype a read-only dependency walkthrough in Copilot Canvas, then an
[MCP App](https://modelcontextprotocol.io/extensions/apps/overview). Each host
supplies its graph, layout, actions and playback path. Share focus, expansion,
highlighting and reduced-motion behavior. Let users interrupt and inspect
manually. Explain missing targets rather than jumping to another node.
Neither host needs deployment credentials or editing actions.
