# Visual designer scenarios

Start here to find a task or a gap. The [roadmap](./roadmap.md) orders delivery; the designs
describe the experience. The IDs below stay stable when a task moves between stages.

- **Priority** is a proposal: P1 for the core viewing and editing flows, P2 for extensions,
  P3 for exploration. It is independent of delivery order.
- **Design** progresses from Identified (a gap) through Proposed, Mocked, Reviewed, and Ready
  (acceptance criteria and technical constraints agreed). A mockup is not approval.
- **Delivery** is separate: Shipped, Partial, Planned, Deferred, or Source only. Planned doesn't
  promise a release. Source only means the designer should reveal the code rather than rewrite it.

When adding a task, identify the file it reads or changes, link the design when one exists, and
record the smallest observable success condition. Design upcoming flows in detail; don't require
a separate drawing for every row. Shared rules live in [interactions](./designs/interactions.md).

## Template declarations

| ID | User goal | Priority | Design | Delivery |
| --- | --- | --- | --- | --- |
| T01 | [View required and optional parameters](./designs/declarations.md#t01-view-template-parameters) | P1 | Mocked | Planned |
| T02 | [Inspect a type, default, and decorators](./designs/declarations.md#t02-inspect-a-parameter) | P1 | Mocked | Planned |
| T03 | [Add a template input](./designs/declarations.md#t03-add-a-parameter) | P1 | Proposed | Planned |
| T04 | [Edit a default or constraint](./designs/declarations.md#t04-edit-a-parameter) | P1 | Mocked | Planned |
| T05 | [Rename an input and update uses](./designs/declarations.md#t05-and-t06-rename-or-delete) | P2 | Proposed | Deferred |
| T06 | [Remove an input after checking callers](./designs/declarations.md#t05-and-t06-rename-or-delete) | P2 | Proposed | Deferred |
| T07 | [Find the consumers of a parameter](./designs/declarations.md#t07-find-uses) | P1 | Mocked | Planned |
| T08 | [Inspect a variable and edit its expression](./designs/declarations.md#other-declarations) | P1 | Proposed | Planned |
| T09 | [Inspect an output and edit its value](./designs/declarations.md#other-declarations) | P1 | Proposed | Planned |
| T10 | [Inspect a user-defined type and find its uses](./designs/declarations.md#other-declarations) | P2 | Proposed | Planned |
| T11 | [Inspect functions and imports and open their definitions](./designs/declarations.md#other-declarations) | P2 | Proposed | Planned |
| T12 | [Read the current target scope](./designs/scopes-and-containment.md#s04-change-target-scope) | P1 | Reviewed | Shipped |
| T13 | [Supply a deployment value in a `.bicepparam` file](./designs/declarations.md#t13-deployment-values) | P2 | Proposed | Source only |
| T14 | [Create a variable or output](./designs/declarations.md#other-declarations) | P2 | Proposed | Planned |
| T15 | Rename or remove a variable or output with reference checks | P2 | Identified | Deferred |
| T16 | [Create, edit, rename, or delete types, functions, and imports](./designs/declarations.md#other-declarations) | P3 | Proposed | Source only |
| T17 | Inspect metadata, assertions, and extension configuration | P3 | Identified | Deferred |

## Module calls and definitions

| ID | User goal | Priority | Design | Delivery |
| --- | --- | --- | --- | --- |
| M01 | [Browse available modules](./designs/module-authoring.md#m01-browse-modules) | P1 | Mocked | Planned |
| M02 | [Call a workspace module](./designs/module-authoring.md#m02-reference-a-workspace-file) | P1 | Proposed | Planned |
| M03 | [Create a new file and call it](./designs/module-authoring.md#m03-create-a-module-file) | P2 | Proposed | Planned |
| M04 | [Inspect parameter definitions and defaults](./designs/module-authoring.md#m04-inspect-the-definition) | P1 | Mocked | Planned |
| M05 | [View arguments supplied by this call](./designs/module-authoring.md#m05-inspect-the-call) | P1 | Mocked | Planned |
| M06 | [Supply a missing required argument](./designs/module-authoring.md#m06-supply-a-missing-argument) | P1 | Mocked | Planned |
| M07 | [Change or clear an override](./designs/module-authoring.md#m07-change-a-binding) | P1 | Mocked | Planned |
| M08 | [Discover and consume an output](./designs/module-authoring.md#m08-consume-an-output) | P1 | Proposed | Planned |
| M09 | [Edit an input in a local module definition](./designs/module-authoring.md#m09-edit-a-local-definition) | P2 | Proposed | Planned |
| M10 | [Inspect published source or reference a registry version](./designs/module-authoring.md#m10-use-a-registry-module-or-template-spec) | P1 | Proposed | Partial |
| M11 | [Switch versions and review interface changes](./designs/module-authoring.md#m11-change-versions) | P2 | Proposed | Deferred |
| M12 | [Extract selected declarations into a module](./designs/refactoring.md#m12-extract-a-module) | P2 | Proposed | Planned |
| M13 | Remove a call without deleting the module file or breaking output consumers | P2 | Identified | Deferred |

## Resources

| ID | User goal | Priority | Design | Delivery |
| --- | --- | --- | --- | --- |
| R01 | [Create a new resource and confirm placement](./designs/resource-authoring.md#r01-add-a-resource) | P1 | Proposed | Partial |
| R02 | [Reference an existing resource](./designs/resource-authoring.md#r02-reference-an-existing-resource) | P1 | Mocked | Planned |
| R03 | [Inspect configured properties](./designs/property-inspector.md#r03-inspect-a-resource) | P1 | Mocked | Planned |
| R04 | [Find and add an optional property](./designs/property-inspector.md#r04-find-an-optional-property) | P1 | Mocked | Planned |
| R05 | [Edit nested objects and array items](./designs/property-inspector.md#r05-edit-nested-values) | P1 | Mocked | Planned |
| R06 | [Review and apply a batch](./designs/property-inspector.md#r06-review-changes-across-sections) | P1 | Mocked | Planned |
| R07 | [Remove an optional property](./designs/property-inspector.md#r07-remove-a-property) | P2 | Proposed | Planned |
| R08 | Change an existing declaration's API version and review affected properties | P2 | Identified | Deferred |
| R09 | Delete a resource after inspecting its dependents | P2 | Identified | Deferred |
| R10 | Duplicate a resource with a distinct name | P3 | Identified | Deferred |
| R11 | Create a child resource under an explicit parent | P2 | Identified | Deferred |
| R12 | [Repeat a deployment or make it conditional](./designs/collections-and-conditions.md#r12-repeat-a-deployment-or-make-it-conditional) | P2 | Proposed | Planned |
| R13 | [Convert a deployment to a reference](./designs/resource-authoring.md#r02-reference-an-existing-resource) | P3 | Proposed | Source only |

## Canvas, scope, and cross-cutting tasks

| ID | User goal | Priority | Design | Delivery |
| --- | --- | --- | --- | --- |
| C01 | [Navigate, select, and rearrange nodes without editing source](./designs/canvas-and-navigation.md#c01-explore-the-graph) | P1 | Reviewed | Shipped |
| C02 | [Expand containers and reveal source](./designs/canvas-and-navigation.md#c02-navigate-into-a-module) | P1 | Reviewed | Shipped |
| C03 | [Export a graph without controls](./designs/canvas-and-navigation.md#c03-export-a-view) | P2 | Reviewed | Shipped |
| S01 | [Distinguish references from deployments](./designs/scopes-and-containment.md#s01-distinguish-references-from-deployments) | P1 | Mocked | Planned |
| S02 | [Understand a referenced scope](./designs/scopes-and-containment.md#s02-identify-a-referenced-resource-group) | P1 | Mocked | Planned |
| S03 | [Give a referenced group a symbol](./designs/scopes-and-containment.md#s03-declare-a-referenced-group) | P2 | Proposed | Planned |
| S04 | [Change target scope](./designs/scopes-and-containment.md#s04-change-target-scope) | P2 | Proposed | Source only |
| E01 | [Replace a literal with a reference](./designs/expression-editor.md#e01-replace-a-literal-with-a-reference) | P1 | Mocked | Planned |
| E02 | [Inspect a computed value without flattening it](./designs/expression-editor.md#e02-inspect-a-computed-value) | P1 | Proposed | Planned |
| D01 | [Trace a dependency to its origin](./designs/dependencies.md#d01-trace-a-dependency) | P1 | Proposed | Partial |
| D02 | [Connect properties on two nodes](./designs/dependencies.md#d02-connect-two-properties) | P2 | Proposed | Planned |
| F01 | [Rename a resource or module](./designs/refactoring.md#f01-rename-a-resource-or-module) | P1 | Proposed | Planned |
| X01 | [Find and correct a field error, including hidden fields](./designs/interactions.md#drafts-and-validation) | P1 | Proposed | Planned |
| X02 | [Recover a draft after an external edit](./designs/interactions.md#drafts-and-validation) | P1 | Proposed | Planned |
| X03 | [Undo a source change interleaved with layout changes](./designs/interactions.md#undo-and-redo) | P1 | Reviewed | Shipped |
| X04 | [Complete creation and inspection using the keyboard](./designs/interactions.md#focus-and-accessibility) | P1 | Proposed | Planned |

## Understand and share

| ID | User goal | Priority | Design | Delivery |
| --- | --- | --- | --- | --- |
| H01 | [Decode a symbol or arrow and highlight matching elements](./designs/onboarding-and-discoverability.md#h01-read-the-legend) | P1 | Mocked | Planned |
| H02 | [Discover a new feature and replay its tour](./designs/onboarding-and-discoverability.md#h02-try-a-feature) | P1 | Mocked | Planned |
| H03 | [Explore a sample without editing an empty file](./designs/onboarding-and-discoverability.md#h03-start-from-an-empty-file) | P2 | Proposed | Planned |
| H04 | [Find the available keyboard shortcuts](./designs/onboarding-and-discoverability.md#h04-learn-a-shortcut) | P2 | Proposed | Planned |
| G01 | [Get a navigable summary of the graph](./designs/graph-exploration.md#g01-size-up-an-unfamiliar-deployment) | P2 | Proposed | Planned |
| G02 | [Find a declaration inside a folded module](./designs/graph-exploration.md#g02-find-a-declaration) | P1 | Proposed | Planned |
| G03 | [Isolate dependencies or consumers](./designs/graph-exploration.md#g03-focus-on-a-neighborhood) | P1 | Mocked | Planned |
| G04 | [Return to a previous selection and viewport](./designs/graph-exploration.md#g04-return-to-where-i-was) | P2 | Proposed | Planned |
| G05 | [Step through problems on the graph](./designs/graph-exploration.md#g05-step-through-problems) | P1 | Proposed | Planned |
| G06 | [Read a large graph at different zoom levels](./designs/graph-exploration.md#g06-zoom-out-without-losing-context) | P2 | Proposed | Deferred |
| C04 | [Present the graph without editing controls](./designs/presentation-and-sharing.md#c04-present-a-diagram) | P3 | Proposed | Deferred |
| C05 | [Export a selection with a legend](./designs/presentation-and-sharing.md#c05-share-the-right-view) | P2 | Proposed | Deferred |
| C06 | [Save a view or add visual notes](./designs/presentation-and-sharing.md#c06-save-a-perspective) | P3 | Proposed | Deferred |

## Preview and review

These are designer proposals, not the delivery status of the snapshot CLI.

| ID | User goal | Priority | Design | Delivery |
| --- | --- | --- | --- | --- |
| P01 | [Open a preview with explicit parameters and scope](./designs/deployment-preview.md#p01-open-a-preview) | P1 | Mocked | Planned |
| P02 | [Explore predicted instances by deployment scope](./designs/deployment-preview.md#p02-explore-predicted-resources) | P1 | Mocked | Planned |
| P03 | [Inspect evaluated properties without changing source](./designs/deployment-preview.md#p03-inspect-an-evaluated-property) | P1 | Mocked | Planned |
| P04 | [Recognize unresolved, failed and stale results](./designs/deployment-preview.md#p04-understand-an-incomplete-result) | P1 | Proposed | Planned |
| P05 | [Find out why a resource was excluded](./designs/deployment-preview.md#p05-explain-an-exclusion) | P2 | Mocked | Deferred |
| E03 | [Trace an evaluated value to the winning input](./designs/value-tracing.md#e03-follow-a-value) | P2 | Mocked | Planned |
| E04 | [Follow an expression across a module call](./designs/value-tracing.md#e04-cross-a-module-boundary) | P2 | Proposed | Planned |
| V01 | [Distinguish a template diff from a prediction diff](./designs/change-review.md#v01-choose-what-to-compare) | P1 | Proposed | Planned |
| V02 | [Navigate a unified review of a changed parameters file against HEAD](./designs/change-review.md#v02-review-a-parameter-change) | P1 | Mocked | Planned |
| V03 | [Inspect a property and switch to side-by-side review](./designs/change-review.md#v03-inspect-a-difference) | P1 | Mocked | Planned |
| V04 | [Compare two environments](./designs/change-review.md#v04-compare-environments) | P2 | Proposed | Planned |
| V05 | [Inspect consumers before a source change](./designs/change-review.md#v05-review-source-impact) | P2 | Proposed | Planned |
| V06 | [Trace a removed resource to a changed input](./designs/change-review.md#v06-trace-a-removal-to-its-cause) | P2 | Mocked | Deferred |
| V07 | [Distinguish no predicted changes from incomplete results](./designs/change-review.md#v07-recognize-an-inconclusive-review) | P1 | Proposed | Planned |
