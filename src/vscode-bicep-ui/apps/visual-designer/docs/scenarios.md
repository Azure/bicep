# Visual designer scenarios

Start here to pick a task. Follow **User goal** for the proposed behavior and acceptance checks.
The [roadmap](./roadmap.md) orders delivery. IDs stay stable when a task moves between stages.

- **Priority** is a proposal: P1 for the core viewing and editing flows, P2 for extensions,
  P3 for exploration. It is independent of delivery order.
- **Design** progresses from Identified (a gap) through Proposed, Mocked, Reviewed, and Ready
  (acceptance criteria and technical constraints agreed). A mockup is not approval.
- **Delivery** is separate: Shipped, Partial, Planned, Deferred, or Source only. Planned doesn't
  promise a release. Source only means the designer should reveal the code rather than rewrite it.
- **Mockup** is optional. A dash means the scenario is described in words. Add a visual reference
  when it clarifies a reusable interaction or a distinction that's hard to explain in text.

When adding a task, identify the file it reads or changes, link the design and record the smallest
observable success condition. Reuse a mockup only when it shows the relevant state. See the
[shared interaction and implementation notes](./designs/interactions.md).

## Template declarations

| ID | User goal | Priority | Design | Delivery | Mockup |
| --- | --- | --- | --- | --- | --- |
| T01 | [View required and optional parameters](./designs/declarations.md#t01-view-template-parameters) | P1 | Mocked | Planned | [Outline](./designs/mockups/declarations/inspect-parameter.svg) |
| T02 | [Inspect a type, default, and decorators](./designs/declarations.md#t02-inspect-a-parameter) | P1 | Mocked | Planned | [Constraints](./designs/mockups/declarations/constraints.svg) |
| T03 | [Add a template input](./designs/declarations.md#t03-add-a-parameter) | P1 | Mocked | Planned | [Add input](./designs/mockups/declarations/add-parameter.svg) |
| T04 | [Edit a default or constraint](./designs/declarations.md#t04-edit-a-parameter) | P1 | Mocked | Planned | [Default](./designs/mockups/declarations/edit-default.svg) |
| T05 | [Rename an input and update uses](./designs/declarations.md#t05-and-t06-rename-or-delete) | P2 | Mocked | Deferred | [Impact](./designs/mockups/declarations/input-impact.svg) |
| T06 | [Remove an input after checking callers](./designs/declarations.md#t05-and-t06-rename-or-delete) | P2 | Mocked | Deferred | [Impact](./designs/mockups/declarations/input-impact.svg) |
| T07 | [Find the consumers of a parameter](./designs/declarations.md#t07-find-uses) | P1 | Mocked | Planned | [Outline](./designs/mockups/declarations/inspect-parameter.svg) |
| T08 | [Inspect a variable and edit its expression](./designs/declarations.md#other-declarations) | P1 | Mocked | Planned | [Expressions](./designs/mockups/declarations/values.svg) |
| T09 | [Inspect an output and edit its value](./designs/declarations.md#other-declarations) | P1 | Mocked | Planned | [Expressions](./designs/mockups/declarations/values.svg) |
| T10 | [Inspect a user-defined type and find its uses](./designs/declarations.md#other-declarations) | P2 | Mocked | Planned | [Definitions](./designs/mockups/declarations/symbols.svg) |
| T11 | [Inspect functions and imports and open their definitions](./designs/declarations.md#other-declarations) | P2 | Mocked | Planned | [Definitions](./designs/mockups/declarations/symbols.svg) |
| T12 | [Read the current target scope](./designs/scopes-and-containment.md#s04-change-target-scope) | P1 | Reviewed | Shipped | [Scope](./designs/mockups/resources/scope.svg) |
| T13 | [Supply a deployment value in a `.bicepparam` file](./designs/declarations.md#t13-deployment-values) | P2 | Mocked | Source only | [Source](./designs/mockups/declarations/source.svg) |
| T14 | [Create a variable or output](./designs/declarations.md#other-declarations) | P2 | Mocked | Planned | [Insertion](./designs/mockups/declarations/add-values.svg) |
| T15 | [Rename or remove a variable or output with reference checks](./designs/declarations.md#other-declarations) | P2 | Proposed | Deferred | - |
| T16 | [Create, edit, rename, or delete types, functions, and imports](./designs/declarations.md#other-declarations) | P3 | Mocked | Source only | [Definitions](./designs/mockups/declarations/symbols.svg) |
| T17 | [Inspect metadata, assertions, and extension configuration](./designs/declarations.md#other-declarations) | P3 | Mocked | Deferred | [Source](./designs/mockups/declarations/source.svg) |

## Module calls and definitions

| ID | User goal | Priority | Design | Delivery | Mockup |
| --- | --- | --- | --- | --- | --- |
| M01 | [Browse available modules](./designs/module-authoring.md#m01-browse-modules) | P1 | Mocked | Planned | [Catalog](./designs/mockups/resources/add-panel.svg) |
| M02 | [Add a module from an existing workspace file](./designs/module-authoring.md#m02-reference-a-workspace-file) | P1 | Mocked | Planned | [Placement](./designs/mockups/modules/place.svg) |
| M03 | [Create a module file and declare it in the current template](./designs/module-authoring.md#m03-create-a-module-file) | P2 | Mocked | Planned | [Placement](./designs/mockups/modules/place.svg) |
| M04 | [Inspect parameter definitions and defaults](./designs/module-authoring.md#m04-inspect-the-definition) | P1 | Mocked | Planned | [Ownership](./designs/mockups/modules/call-and-definition.svg) |
| M05 | [View arguments supplied by this call](./designs/module-authoring.md#m05-inspect-the-call) | P1 | Mocked | Planned | [Ownership](./designs/mockups/modules/call-and-definition.svg) |
| M06 | [Supply a missing required argument](./designs/module-authoring.md#m06-supply-a-missing-argument) | P1 | Mocked | Planned | [Arguments](./designs/mockups/modules/edit-bindings.svg) |
| M07 | [Change or clear an override](./designs/module-authoring.md#m07-change-a-binding) | P1 | Mocked | Planned | [Use default](./designs/mockups/modules/clear.svg) |
| M08 | [Discover and consume an output](./designs/module-authoring.md#m08-consume-an-output) | P1 | Mocked | Planned | [Output](./designs/mockups/modules/output.svg) |
| M09 | [Edit an input in a local module definition](./designs/module-authoring.md#m09-edit-a-local-definition) | P2 | Mocked | Planned | [Callers](./designs/mockups/modules/shared-default.svg) |
| M10 | [Inspect published source or reference a registry version](./designs/module-authoring.md#m10-use-a-registry-module-or-template-spec) | P1 | Mocked | Partial | [Remote interface](./designs/mockups/modules/remote.svg) |
| M11 | [Switch versions and review interface changes](./designs/module-authoring.md#m11-change-versions) | P2 | Proposed | Deferred | - |
| M12 | [Extract selected declarations into a module](./designs/refactoring.md#m12-extract-a-module) | P2 | Proposed | Planned | - |
| M13 | [Remove a call without deleting the module file or breaking output consumers](./designs/module-authoring.md#m13-remove-a-call) | P2 | Proposed | Deferred | - |

## Resources

| ID | User goal | Priority | Design | Delivery | Mockup |
| --- | --- | --- | --- | --- | --- |
| R01 | [Create a new resource and confirm placement](./designs/resource-authoring.md#r01-add-a-resource) | P1 | Mocked | Partial | [Placement](./designs/mockups/resources/new.svg) |
| R02 | [Reference an existing resource](./designs/resource-authoring.md#r02-reference-an-existing-resource) | P1 | Mocked | Planned | [Confirmation](./designs/mockups/resources/confirm-reference.svg) |
| R03 | [Inspect configured properties](./designs/property-inspector.md#r03-inspect-a-resource) | P1 | Mocked | Planned | [Fields](./designs/mockups/inspector/edit-property.svg) |
| R04 | [Find and add an optional property](./designs/property-inspector.md#r04-find-an-optional-property) | P1 | Mocked | Planned | [Search](./designs/mockups/inspector/browse-properties.svg) |
| R05 | [Edit nested objects and array items](./designs/property-inspector.md#r05-edit-nested-values) | P1 | Mocked | Planned | [Disk](./designs/mockups/inspector/array.svg) |
| R06 | [Review and apply a batch](./designs/property-inspector.md#r06-review-changes-across-sections) | P1 | Mocked | Planned | [Batch](./designs/mockups/inspector/review-properties.svg) |
| R07 | [Remove an optional property](./designs/property-inspector.md#r07-remove-a-property) | P2 | Mocked | Planned | [Omission](./designs/mockups/inspector/remove.svg) |
| R08 | [Change an API version and review affected properties](./designs/resource-authoring.md#r08-and-r13-change-the-resource-contract) | P2 | Mocked | Deferred | [Contract](./designs/mockups/resources/changes.svg) |
| R09 | [Delete a resource after inspecting its dependents](./designs/resource-authoring.md#r09-delete-a-declaration) | P2 | Mocked | Deferred | [Consumers](./designs/mockups/resources/impact.svg) |
| R10 | [Duplicate a resource with a distinct name](./designs/resource-authoring.md#r10-and-r11-copy-or-add-a-child) | P3 | Mocked | Deferred | [Creation](./designs/mockups/resources/duplicate.svg) |
| R11 | [Create a child resource under an explicit parent](./designs/resource-authoring.md#r10-and-r11-copy-or-add-a-child) | P2 | Mocked | Deferred | [Creation](./designs/mockups/resources/duplicate.svg) |
| R12 | [Repeat a deployment or make it conditional](./designs/collections-and-conditions.md#r12-repeat-a-deployment-or-make-it-conditional) | P2 | Mocked | Planned | [Loop and condition](./designs/mockups/resources/repeat.svg) |
| R13 | [Convert a deployment to a reference](./designs/resource-authoring.md#r08-and-r13-change-the-resource-contract) | P3 | Mocked | Source only | [Contract](./designs/mockups/resources/changes.svg) |

## Canvas, scope, and cross-cutting tasks

| ID | User goal | Priority | Design | Delivery | Mockup |
| --- | --- | --- | --- | --- | --- |
| C01 | [Navigate, select, and rearrange nodes without editing source](./designs/canvas-and-navigation.md#c01-explore-the-graph) | P1 | Reviewed | Shipped | [Module](./designs/mockups/understand/navigate.svg) |
| C02 | [Expand containers and reveal source](./designs/canvas-and-navigation.md#c02-navigate-into-a-module) | P1 | Reviewed | Shipped | [Module](./designs/mockups/understand/navigate.svg) |
| C03 | [Export a graph without controls](./designs/canvas-and-navigation.md#c03-export-a-view) | P2 | Reviewed | Shipped | [Export](./designs/mockups/sharing/export.svg) |
| S01 | [Distinguish references from deployments](./designs/scopes-and-containment.md#s01-distinguish-references-from-deployments) | P1 | Mocked | Planned | [Frame](./designs/mockups/resources/inspect-reference.svg) |
| S02 | [Understand a referenced scope](./designs/scopes-and-containment.md#s02-identify-a-referenced-resource-group) | P1 | Mocked | Planned | [Frame](./designs/mockups/resources/inspect-reference.svg) |
| S03 | [Give a referenced group a symbol](./designs/scopes-and-containment.md#s03-declare-a-referenced-group) | P2 | Mocked | Planned | [Scope](./designs/mockups/resources/scope.svg) |
| S04 | [Change target scope](./designs/scopes-and-containment.md#s04-change-target-scope) | P2 | Mocked | Source only | [Scope](./designs/mockups/resources/scope.svg) |
| E01 | [Replace a literal with a reference](./designs/expression-editor.md#e01-replace-a-literal-with-a-reference) | P1 | Mocked | Planned | [Picker](./designs/mockups/expressions/bind-expression.svg) |
| E02 | [Inspect a computed value without flattening it](./designs/expression-editor.md#e02-inspect-a-computed-value) | P1 | Mocked | Planned | [Computed tags](./designs/mockups/inspector/remove.svg) |
| D01 | [Trace a dependency to its origin](./designs/dependencies.md#d01-trace-a-dependency) | P1 | Mocked | Partial | [Edge](./designs/mockups/bindings/inspect-edge.svg) |
| D02 | [Bind a field to another resource's property](./designs/property-bindings.md#d02-bind-a-field-to-a-resource-property) | P2 | Proposed | Planned | - |
| D03 | [Connect two resources on the canvas and review suggested property pairs](./designs/property-bindings.md#d03-connect-from-the-canvas) | P2 | Proposed | Planned | - |
| D04 | [Find compatible providers and resolve rejected bindings](./designs/property-bindings.md#d04-resolve-an-unavailable-binding) | P2 | Mocked | Planned | [Providers](./designs/mockups/bindings/unavailable.svg) |
| D05 | [Change or remove one binding on an edge](./designs/property-bindings.md#d05-change-or-remove-a-binding) | P2 | Mocked | Planned | [Contributors](./designs/mockups/bindings/contributors.svg) |
| F01 | [Rename a resource or module](./designs/refactoring.md#f01-rename-a-resource-or-module) | P1 | Mocked | Planned | [Rename](./designs/mockups/refactoring/rename.svg) |
| X01 | [Find and correct a field error, including hidden fields](./designs/interactions.md#drafts-and-validation) | P1 | Mocked | Planned | [Recovery](./designs/mockups/inspector/recovery.svg) |
| X02 | [Recover a draft after an external edit](./designs/interactions.md#drafts-and-validation) | P1 | Mocked | Planned | [Recovery](./designs/mockups/inspector/recovery.svg) |
| X03 | [Undo a source change interleaved with layout changes](./designs/interactions.md#undo-and-redo) | P1 | Reviewed | Shipped | [Undo](./designs/mockups/understand/history.svg) |
| X04 | [Complete creation and inspection using the keyboard](./designs/interactions.md#focus-and-accessibility) | P1 | Mocked | Planned | [Placement](./designs/mockups/resources/new.svg) |

## Understand and share

| ID | User goal | Priority | Design | Delivery | Mockup |
| --- | --- | --- | --- | --- | --- |
| H01 | [Decode a symbol or arrow and highlight matching elements](./designs/onboarding-and-discoverability.md#h01-read-the-legend) | P1 | Mocked | Planned | [Legend](./designs/mockups/understand/legend.svg) |
| H02 | [Discover a new feature and replay its tour](./designs/onboarding-and-discoverability.md#h02-try-a-feature) | P1 | Mocked | Planned | [Tour](./designs/mockups/understand/preview-tour.svg) |
| H03 | [Explore a sample without editing an empty file](./designs/onboarding-and-discoverability.md#h03-start-from-an-empty-file) | P2 | Mocked | Planned | [Empty state](./designs/mockups/understand/empty.svg) |
| H04 | [Find the available keyboard shortcuts](./designs/onboarding-and-discoverability.md#h04-learn-a-shortcut) | P2 | Mocked | Planned | [Shortcuts](./designs/mockups/understand/shortcuts.svg) |
| G01 | [Get a navigable summary of the graph](./designs/graph-exploration.md#g01-size-up-an-unfamiliar-deployment) | P2 | Mocked | Planned | [Overview and search](./designs/mockups/understand/overview.svg) |
| G02 | [Find a declaration inside a folded module](./designs/graph-exploration.md#g02-find-a-declaration) | P1 | Mocked | Planned | [Overview and search](./designs/mockups/understand/overview.svg) |
| G03 | [Isolate dependencies or consumers](./designs/graph-exploration.md#g03-focus-on-a-neighborhood) | P1 | Mocked | Planned | [Focus](./designs/mockups/understand/focus.svg) |
| G04 | [Return to a previous selection and viewport](./designs/graph-exploration.md#g04-return-to-where-i-was) | P2 | Mocked | Planned | [Navigation](./designs/mockups/understand/return.svg) |
| G05 | [Step through problems on the graph](./designs/graph-exploration.md#g05-step-through-problems) | P1 | Mocked | Planned | [Navigation](./designs/mockups/understand/return.svg) |
| G06 | [Read a large graph at different zoom levels](./designs/graph-exploration.md#g06-zoom-out-without-losing-context) | P2 | Proposed | Deferred | - |
| C04 | [Present the graph without editing controls](./designs/presentation-and-sharing.md#c04-present-a-diagram) | P3 | Proposed | Deferred | - |
| C05 | [Export a selection with a legend](./designs/presentation-and-sharing.md#c05-share-the-right-view) | P2 | Proposed | Deferred | - |
| C06 | [Save a view or add visual notes](./designs/presentation-and-sharing.md#c06-save-a-perspective) | P3 | Proposed | Deferred | - |

## Preview and review

These are designer proposals, not the delivery status of the snapshot CLI or Azure services.
Local comparisons show differences between inputs. Only Azure What-If results describe what
Azure predicts will happen to deployed resources.

| ID | User goal | Priority | Design | Delivery | Mockup |
| --- | --- | --- | --- | --- | --- |
| P01 | [Open a preview with explicit parameters and scope](./designs/deployment-preview.md#p01-open-a-preview) | P1 | Mocked | Planned | [Inputs](./designs/mockups/preview/choose-inputs.svg) |
| P02 | [Explore predicted instances and follow property references by deployment scope](./designs/deployment-preview.md#p02-explore-predicted-resources) | P1 | Mocked | Planned | [Prediction](./designs/mockups/preview/predicted-resources.svg) |
| P03 | [Inspect evaluated properties without changing source](./designs/deployment-preview.md#p03-inspect-an-evaluated-property) | P1 | Mocked | Planned | [Prediction](./designs/mockups/preview/predicted-resources.svg) |
| P04 | [Recognize unresolved, failed and stale results](./designs/deployment-preview.md#p04-understand-an-incomplete-result) | P1 | Mocked | Planned | [Failure](./designs/mockups/preview/incomplete.svg) |
| P05 | [Find out why a resource was excluded](./designs/deployment-preview.md#p05-explain-an-exclusion) | P2 | Mocked | Deferred | [Exclusion](./designs/mockups/preview/excluded.svg) |
| E03 | [Trace an evaluated value to the winning input](./designs/value-tracing.md#e03-follow-a-value) | P2 | Mocked | Planned | [Prediction](./designs/mockups/preview/predicted-resources.svg) |
| E04 | [Follow an expression across a module call](./designs/value-tracing.md#e04-cross-a-module-boundary) | P2 | Mocked | Planned | [Trace](./designs/mockups/expressions/trace.svg) |
| V01 | [Visualize a `*.snapshot.json` Git diff directly from Source Control](./designs/change-review.md#v01-choose-what-to-compare) | P1 | Mocked | Planned | [JSON diff](./designs/mockups/review/inputs.svg) |
| V02 | [Review changed resources and links in a snapshot Git diff on one graph](./designs/change-review.md#v02-review-a-snapshot-git-diff) | P1 | Mocked | Planned | [Unified](./designs/mockups/review/unified.svg) |
| V03 | [Inspect a property and switch to side-by-side review](./designs/change-review.md#v03-inspect-a-difference) | P1 | Mocked | Planned | [Side by side](./designs/mockups/review/compare.svg) |
| V04 | [Compare two environments using different parameter files](./designs/change-review.md#v04-compare-environments) | P2 | Proposed | Planned | - |
| V05 | [Inspect consumers before a source change](./designs/change-review.md#v05-review-source-impact) | P2 | Mocked | Planned | [Consumers](./designs/mockups/resources/impact.svg) |
| V06 | [Trace a removed resource to a changed input](./designs/change-review.md#v06-trace-a-removal-to-its-cause) | P2 | Mocked | Deferred | [Removal](./designs/mockups/review/removal.svg) |
| V07 | [Distinguish no predicted changes from incomplete results](./designs/change-review.md#v07-recognize-an-inconclusive-review) | P1 | Mocked | Planned | [Results](./designs/mockups/review/results.svg) |
| V08 | [Review Azure Deployment What-If changes by resource and property](./designs/change-review.md#v08-review-deployment-what-if) | P2 | Proposed | Planned | - |
| V09 | [Review Deployment Stacks What-If and distinguish detaching a resource from deleting it](./designs/change-review.md#v09-review-deployment-stacks-what-if) | P2 | Proposed | Planned | - |
| V10 | [Compare template structure or re-evaluate previews across source revisions](./designs/change-review.md#v10-compare-source-revisions) | P2 | Proposed | Planned | - |

## Deploy and monitor

Explore the handoff between the designer and Deploy pane. These scenarios don't require merging
the two views or replacing the existing deployment commands.

| ID | User goal | Priority | Design | Delivery | Mockup |
| --- | --- | --- | --- | --- | --- |
| L01 | [Return from visual review without losing the deployment target or overrides](./designs/deploy-and-monitor.md#l01-review-a-deployment-plan) | P3 | Proposed | Deferred | - |
| L02 | [Validate and deploy with the inputs I reviewed](./designs/deploy-and-monitor.md#l02-deploy-with-reviewed-inputs) | P3 | Proposed | Deferred | - |
| L03 | [Follow deployment operations and investigate a failed resource](./designs/deploy-and-monitor.md#l03-follow-a-deployment) | P3 | Proposed | Deferred | - |
