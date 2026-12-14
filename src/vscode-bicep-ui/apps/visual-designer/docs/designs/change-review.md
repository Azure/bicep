# Change review

[Scenarios](../scenarios.md#preview-and-review) · [Roadmap](../roadmap.md) · [Deployment preview](./deployment-preview.md)

## V01: Choose what to compare

Start where the reviewer already is: the Git diff of a tracked `*.snapshot.json` file.
Offer **Visualize Snapshot Diff** on the change in VS Code Source Control and in its diff
editor. Open [Unified](#v02-review-a-snapshot-git-diff) directly. There's no need to choose
two parameter files, load a template, run Bicep or sign in to Azure.

![The VS Code Git diff of prod.snapshot.json shows the plan SKU changing on line 10. Hovering over the Visualizer icon shows Visualize Snapshot Diff.](./mockups/review/inputs.svg)

Reuse the [Visualizer toolbar icon](../../../../../vscode-bicep/package.json) in
[`editor/title`](https://code.visualstudio.com/api/references/contribution-points#contributes.menus)
for snapshot text diffs. Use the matching [TabInputTextDiff](https://code.visualstudio.com/api/references/vscode-api#TabInputTextDiff)
tab's `original` and `modified` URIs, not the focused side's file path. If the pair can't be
identified, keep the text diff open and explain why visual review isn't available.

Read the two complete documents behind the diff, not just the changed lines. Preserve their
paths, revision labels and direction. **Staged Changes** compares HEAD with the index;
**Changes** compares the index with the working tree. If a file has both, opening the staged
diff must not include unstaged edits. For a commit comparison use the selected pair.
Never check out a revision or overwrite a baseline. If either side changes, mark the review
stale rather than silently mixing versions.

**Compare** in the designer can also open saved snapshots, [compare source revisions](#v10-compare-source-revisions)
or [compare environments](#v04-compare-environments). Keep the comparison kind and both sides
visible. Back returns to the original diff or designer view with its selection intact.

## V02: Review a snapshot Git diff

In the [shop example](./deployment-preview.md#example-a-parameter-only-change), the author
changed `prod.bicepparam` and regenerated `prod.snapshot.json`. Nothing is staged, so the
index matches HEAD. The reviewer has only the two JSON documents. The second site and workspace
appear only in the working tree. The first site is unchanged.

Use the [snapshot format](../../../../../Bicep.Core/Utils/Snapshots/Snapshot.cs): match
`predictedResources`, surface each side's `diagnostics` and compare `outputs` separately.
In **Unified**, the **Changes** list, graph and inspector share one selection.

![Unified review of prod.snapshot.json. Both apps point to the selected plan. A plus marks the new reference from shop-web-2. The inspector shows the SKU change and links to the JSON diff.](./mockups/review/unified.svg)

1. **Find the change.** Filter by name or path, or select an Added, Modified or Removed count.
   The list groups by status by default. **Previous** and **Next** follow the filtered list of
   changed resources, not every property or unchanged neighbor. Announce the position and count.
2. **Find it on the graph.** Selecting a result reveals its containing scope. **Changes only**
   hides unchanged neighbors but preserves context frames and node positions. Toggle it off to
   see what surrounds the change. Selecting a node reveals the matching list row.
3. **Inspect the effect.** Select `shop-plan` to see `sku.name` change from `B1` to `P1v3`.
   **View JSON diff** returns to that property in the same Git comparison. Locate it separately
   on each side because array positions can change. Collapse either panel for more diagram space.

The snapshots show **what** changed, not which parameter, condition or module caused it.
Don't offer **Trace value** or link to a guessed Bicep file. Label missing context **Unknown**.

Use green **+ Added**, red **- Removed** and amber **~ Modified** labels. Keep unchanged nodes
neutral. Blue outlines mean selection, not modification. Keep dashed borders for references.
In a template comparison, show changes to compiler-reported dependencies. For snapshots,
resolve [property references](./deployment-preview.md#property-references-in-snapshots) independently
on each side. Select an arrow to see the contributing JSON paths. Compare the endpoints, not
their screen positions. If several fields link the same pair, removing just one changes the
property list but leaves the link.

`shop-web-1` references `shop-plan` on both sides. Mark the new link from `shop-web-2` with
a green **+**. Swapping sides marks it with a red **-**. Neither counts as another changed
resource. If either side lacks enough evidence, don't report a definite link change.

Match ARM resources by full resource ID, including scope. Reordering `predictedResources`,
JSON keys or whitespace alone isn't a resource change. Preserve order inside array-valued properties.

Without an explicit scope, the CLI can record the plan ID as a `resourceId(...)` expression.
For the same snapshot file across Git revisions, an identical expression unique on both sides
can align the rows for property review. Label the scope **Unknown**. This matches snapshot entries,
not Azure identities. Never evaluate the expression or substitute the signed-in subscription.
Leave ambiguous or unsupported identities **Unmatched** rather than claiming additions or removals.
For partial evaluations, flag the affected side and withhold definitive totals.
**Removed from prediction** never means **will be deleted in Azure**.

## V03: Inspect a difference

Use **Changes** to see affected property paths, expanding just the branches containing a change.
**All properties** restores context without losing the selected field. Follow the
[property diff conventions](./interactions.md#property-diffs). Compare evaluated values here,
not proposed Bicep edits. For a snapshot diff, keep **View JSON diff** available in both layouts.
There is no Revert or Apply in a prediction comparison.

Switch to **Side by side** to compare topology. Keep the same selection, filters and review
position. Collapse the list and move the selected property's details below the canvases instead
of adding a third column. Expand the bottom panel to inspect more changes or collapse it entirely.

![Side by side, one app references the plan at HEAD and two do in the working tree. The selected plan's SKU changes from B1 to P1v3.](./mockups/review/compare.svg)

Synchronize pan and zoom by default with one set of controls. Keep selection paired even when
views are unlinked. Reserve the corresponding slot for a one-sided resource. **Swap** reverses
before and after, including signs, counts and explanations. The overflow menu contains sync,
expand changed containers, collapse unchanged containers and export. On narrow screens use
Unified with one panel at a time. Offer Before and After for the selected item.

**Acceptance:** the example has three changed resources, not four. Both layouts show two
additions and one modified plan. Navigating to `shop-web-2` shows only its after state, never
an empty resource or a fabricated before value. Show output differences outside resource counts.

## V04: Compare environments

Only ask for two parameter files when the author explicitly chooses **Compare environments**.
Use the same template revision and name the context for each. If scopes or
names differ, don't silently pair by friendly name, array index or screen position. With verified
source mapping, offer **Same declaration** as a separate comparison, explicitly not the same
Azure identity. For example, moving a resource to another resource group changes its ID.
Show a removal and an addition in the identity comparison, even if the declaration is unchanged.
Leave uncertain matches independently inspectable.

For example, `rg-dev` and `rg-shop` belong to different contexts. Switching back to a Git
comparison must restore its original revisions.

## V05: Review source impact

Before a rename or removal, list known consumers grouped by file and highlight them on the
template graph. Distinguish direct references from transitive uses and flag unavailable callers.
This is source analysis, not a deployment prediction. Link to the [refactoring preview](./refactoring.md)
for the actual edit. Never apply a change from comparison mode.

![Review source impact for plan. The link leads to the web app's serverFarmId expression, not a predicted deployment.](./mockups/resources/impact.svg)

## V06: Trace a removal to its cause

Swap the shop comparison. The workspace and second site now appear only in the working tree
baseline. Keep them at their former positions and inspect their **Before** properties.
That's as far as a saved snapshot alone can take us.

In a separate [source revision comparison](#v10-compare-source-revisions) with evaluation
evidence, show that the template still declares `logs` but its condition changed outcome.

![A narrow review after swapping inputs. Changes grouped by parameter lead to the removed workspace's condition and previous properties.](./mockups/review/removal.svg)

**Group by cause** is available only with evaluation evidence. A single loop bound can explain
many additions or removals; summarize them under one input and expand on demand. For multiple
causes, list the contributing inputs without counting a resource twice. Keep an **Unknown cause**
group for unexplained changes. Don't use a nearby source edit as evidence.

## V07: Recognize an inconclusive review

- **Missing file** is not an empty prediction. For an added or deleted snapshot offer to
  inspect the available side, not a graph claiming every resource was added or removed.
- **Invalid snapshot** identifies the side that couldn't be parsed or has an unsupported
  structure. Keep the JSON diff available. Don't fall back to evaluating the current template.
- **No predicted changes** requires two complete, comparable results. A pure module extraction
  can produce this result even when the template graph changed. Offer **Compare templates**
  only when the sources are available.
- **No matching changes** offers **Clear filters**. Keep the unfiltered totals visible.
- **Incomplete** names the affected input. Show diagnostics, Retry and any trustworthy matches.
  Never count a missing result as a removal. A failed comparison is not an empty diff.
- **Unmatched** entries stay visible outside the change totals, including with Changes only on.
  Keep missing, null, unknown and protected values distinct. Never reveal a protected value or
  infer equality from identical redaction labels.

![With source revisions available, a complete comparison with no predicted changes can still have a template diff. Incomplete evaluation withholds totals and offers diagnostics.](./mockups/review/results.svg)

## V08: Review Deployment What-If

Open an [Azure Deployment What-If](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-what-if)
result from the [Deploy pane](../../../deploy-pane/src/components/App.tsx) in the same read-only
review workspace. Show the scope, Azure's reported action and any available property changes.
Opening the result must not run What-If again.

For example, removing `shop-logs` from a local prediction doesn't mean Azure will delete it.
If an incremental deployment reports **Ignore**, show that action, not **Delete** or **No change**.

## V09: Review Deployment Stacks What-If

For [Deployment Stacks What-If](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if),
show the stack, scope and action on unmanage alongside the result. **Detach** means the stack
would stop managing `shop-logs` but the workspace would remain in Azure. **Delete** means Azure
predicts deletion. Use the reported action, not a guess based on a missing resource.

Let authors open an existing result. Creating a new one requires an explicit action because
Azure stores it as a named resource. Never run it automatically when the template changes.

## V10: Compare source revisions

If no snapshots are checked in, offer **Compare deployment previews** for a changed
`.bicepparam` file, as in [#17614](https://github.com/Azure/bicep/issues/17614). Resolve each
side's template, parameters, configuration and local modules at that revision. Identify unsaved
buffers and use the same deployment context unless the author explicitly changes it. Only show
the [winning assignment](./value-tracing.md) when evaluation provides the mapping.

Choose **Compare templates** instead to review declarations and dependencies. Extracting a
module can change the template graph without changing any predicted resources. Neither comparison
should replace a Git diff of saved snapshots with newly evaluated values.
