# Visual Designer Roadmap (Proposed)

The designer should help authors understand a Bicep deployment, trace where a value comes from,
and make a change without losing their place in the graph. It complements the source editor.
The stages below describe dependencies, not release commitments.

## Where to start

- **See the full designer:** follow the same template from [reading the graph](./designs/onboarding-and-discoverability.md#h01-read-the-legend)
  to [exploring a parameterized preview](./designs/deployment-preview.md#p02-explore-predicted-resources)
  and reviewing the [Git diff of its snapshot JSON](./designs/change-review.md#v01-choose-what-to-compare)
  [in one graph](./designs/change-review.md#v02-review-a-snapshot-git-diff)
  or [side by side](./designs/change-review.md#v03-inspect-a-difference).
- **Find a task:** the [scenario inventory](./scenarios.md) shows what is shipped, what has a design,
  and what still needs a decision. Selected scenarios include visual examples.
- **Walk through an example:** [inspect a template input](./designs/declarations.md#t01-view-template-parameters),
  [change what a module receives](./designs/module-authoring.md#m07-change-a-binding),
  [connect two resources](./designs/property-bindings.md#d03-connect-from-the-canvas), or
  [review three VM edits](./designs/property-inspector.md#r06-review-changes-across-sections).
- **Review the experience:** [shared interactions](./designs/interactions.md) covers navigation,
  drafts, accessibility, and validation across features.
- **Check current behavior:** see [shipped stages](./shipped-stages.md), the
  [architecture](./architecture.md), and [undo and redo](./undo-redo.md).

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

## Delivery plan

The first four tracks can progress independently. A fifth explores how the designer and Deploy
pane could work together. The numbered stages below describe authoring, not prerequisites for
improving the viewer.

| Track | Start with | Build toward |
| --- | --- | --- |
| Understand | [Legend and guided tours](./designs/onboarding-and-discoverability.md), [search and focus](./designs/graph-exploration.md) | [Value tracing](./designs/value-tracing.md), [presentation and sharing](./designs/presentation-and-sharing.md) |
| Author | [Reversible changes to one declaration](./designs/property-inspector.md#r06-review-changes-across-sections) | Cross-file refactoring and property bindings |
| Preview | [Read-only snapshot from a parameters file](./designs/deployment-preview.md) | Link predicted instances and exclusions to source |
| Review | [Visualize a snapshot JSON diff from Git](./designs/change-review.md#v01-choose-what-to-compare) | Compare templates and environments, inspect source impact and review [Deployment What-If](./designs/change-review.md#v08-review-deployment-what-if) and [Deployment Stacks What-If](./designs/change-review.md#v09-review-deployment-stacks-what-if) results |
| Deploy and monitor (exploratory) | [Open a Deploy pane result in the designer](./designs/deploy-and-monitor.md#l01-review-a-deployment-plan) | Reuse the reviewed inputs, follow deployment operations and investigate failures |

For [#17614](https://github.com/Azure/bicep/issues/17614), keep the template graph and evaluated
deployment topology distinct. Design the identity and source mapping between them early. Neither
one describes live Azure state. A reviewer with a `*.snapshot.json` Git diff already has both
predictions. Let them inspect the changes without finding the original parameters or rebuilding.

### Should the designer and Deploy pane share a workspace?

Explore [one workflow](./designs/deploy-and-monitor.md) before deciding whether to merge the UIs.
First share results, then try common navigation and deployment inputs. Test whether **Template**,
**Preview**, **Review** and **Deploy** work better together than two linked views. Keep offline
authoring, direct deployment without a graph and both VS Code entry points either way.

### Authoring stages

Stages 0 through 5 and the node toolbar (6a) have shipped. Today, only resource creation edits
source. The proposals below build on one Add panel, a declarations outline to the left of the
canvas, and a shared inspector to the right. Each link opens the relevant design.

| Stage | Depends on | User outcome |
| --- | --- | --- |
| 6b. [Rename](./designs/refactoring.md#f01-rename-a-resource-or-module) | 6a | Rename or undo without losing selection or layout. |
| 7. [Referenced scopes](./designs/scopes-and-containment.md) | 4 | Distinguish deployed and referenced resources with editing off. |
| 8. [Add resources](./designs/resource-authoring.md) | 7 | Place and confirm a new or existing resource without moving the camera. |
| 9. [Workspace modules](./designs/module-authoring.md#m01-browse-modules) | 2, 8 | Reference a file or create one and undo both changes together. |
| 10. [Registry modules](./designs/module-authoring.md#m10-use-a-registry-module-or-template-spec) | 3, 9 | Choose a version, recover from restore failures, and inspect published source when available. |
| 11. [Extract to module](./designs/refactoring.md#m12-extract-a-module) | 5, 9 | Preview and undo a cross-file refactoring as one action. |
| 12. [Declarations](./designs/declarations.md) | 6b | Inspect file-level declarations, navigate to uses, and rename eligible symbols. |
| 13. [Inspector](./designs/property-inspector.md) and [expressions](./designs/expression-editor.md) | 8, 12 | Review and apply one declaration's edits, including [module bindings](./designs/module-authoring.md#m05-inspect-the-call), without rewriting unrelated source. |
| 14. [Collections and conditions](./designs/collections-and-conditions.md) | 8, 13 | Edit simple loops and conditions without flattening complex ones. |
| 15. [Dependencies](./designs/dependencies.md) and [property bindings](./designs/property-bindings.md) | 13 | Trace an edge to its expressions or connect resources and review the proposed binding. |

Rename (6b) and referenced resources (7) can proceed independently. The outline (12) needs rename,
not the Add panel. Extraction (11) needs workspace modules but need not wait for registry browsing.
Viewing a module's inputs and outputs should work for calls already in source, independently of
how the call was created. Editing defaults and bindings builds on the stage 13 draft model.

## Open questions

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
8. Which [property editors](./designs/property-inspector.md#r05-edit-nested-values) should ship first, and which
   should initially link to source?
9. Should referenced frames (stage 7) also group by resolved constant values (`var rg = 'shared-rg'` and
   the literal `'shared-rg'`), and should a referenced subscription ever get a frame of its own?
10. Should Existing also offer resources found in Azure, which needs sign-in?
11. Beyond a required `targetScope`, should a new module file offer starter content such as a `location` parameter?
