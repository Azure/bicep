# Change review

[Scenarios](../scenarios.md#preview-and-review) · [Roadmap](../roadmap.md) · [Deployment preview](./deployment-preview.md)

## V01: Choose what to compare

**Compare** opens a read-only review workspace. Choose what to compare before choosing a layout.
Keep both inputs and the comparison kind visible throughout. Back returns to the originating
designer view, including its selection and camera. Review never writes to either side.

| Question | Compare | Example |
| --- | --- | --- |
| What changed in the source structure? | Template graphs at two revisions | Extracting a module changes ownership and edges. |
| What changed in the prediction? | Two snapshots with their input context | The same extraction can leave every predicted resource unchanged. |
| How do environments differ? | One revision with two parameter files and explicit contexts | Production has an additional site. |

Start with prediction comparisons for [#17614](https://github.com/Azure/bicep/issues/17614).
Support a saved snapshot as a read-only baseline. Label absent input metadata **Unknown**.
Comparing must never update that baseline or require a checkout.

![Choose structural or prediction review. For an environment comparison the second step surfaces different resource groups before matching.](./mockups/review/inputs.svg)

## V02: Review a parameter change

From a changed `.bicepparam` file in Source Control, choose **Compare deployment previews**.
Resolve each side's template, parameters, configuration and local modules at that revision.
Identify unsaved buffers on the working side. Don't accidentally use today's modules for HEAD.
Keep deployment context equal by default and surface any differences before comparing.

In the [shop example](./deployment-preview.md#example-a-parameter-only-change), the template is
unchanged. The second site and workspace appear only in the working tree. The first site is
unchanged. Start in **Unified**: the **Changes** list, graph and inspector share one selection.

![Unified review of prod.bicepparam. The Changes list selects shop-plan, the graph locates it among two additions and a retained site, and the inspector explains its new SKU.](./mockups/review/unified.svg)

1. **Find the change.** Filter by name or path, or select an Added, Modified or Removed count.
   The list groups by status by default. **Previous** and **Next** follow the filtered list of
   changed resources, not every property or unchanged neighbor. Announce the position and count.
2. **Find it on the graph.** Selecting a result reveals its containing scope. **Changes only**
   hides unchanged neighbors but preserves context frames and node positions. Toggle it off to
   see what surrounds the change. Selecting a node reveals the matching list row.
3. **Inspect the effect.** Select `shop-plan` to see one changed property, `sku.name`, and its
   [winning assignment](./value-tracing.md). Collapse either panel for more diagram space.

The mockup assumes both evaluations can trace the SKU to its source. With snapshots alone,
show the value difference without **Why did this change?**, **Trace value** or a source link.

Use green **+ Added**, red **- Removed** and amber **~ Modified** labels. Keep unchanged nodes
neutral. Blue outlines mean selection, not modification. Keep dashed borders for references.
In a template comparison, distinguish added and removed edges with the same signs and explain
their endpoints in the list. Don't infer those edges from normalized snapshots.

Pair resources by reliable identity, including the resolved scope and resource ID for ARM
resources. Compare properties after matching, not by row order. An unresolved, ambiguous or
unsupported identity is **Unmatched**, not a confident removal or addition. Don't use placeholder
IDs as proof. For partial evaluations, flag the affected side and withhold definitive totals.
**Removed from prediction** never means **will be deleted in Azure**.

## V03: Inspect a difference

Use **Changes** to see affected property paths, expanding just the branches containing a change.
**All properties** restores context without losing the selected field. Follow the
[property diff conventions](./interactions.md#property-diffs). Compare evaluated values here,
not proposed Bicep edits. **View source diff** opens the contributing edit when it is known.
There is no Revert or Apply in a prediction comparison.

Switch to **Side by side** to compare topology. Keep the same selection, filters and review
position. Collapse the list and move the selected property's details below the canvases instead
of adding a third column. Expand the bottom panel to inspect more changes or collapse it entirely.

![Side-by-side review of the same third change. The diagrams align matched resources above a single property row comparing B1 and P1v3.](./mockups/review/compare.svg)

Synchronize pan and zoom by default with one set of controls. Keep selection paired even when
views are unlinked. Reserve the corresponding slot for a one-sided resource. **Swap** reverses
before and after, including signs, counts and explanations. The overflow menu contains sync,
expand changed containers, collapse unchanged containers and export. On narrow screens use
Unified with one panel at a time. Offer Before and After for the selected item.

**Acceptance:** the example has three changed resources, not four. Both layouts show two
additions and one modified plan. Navigating to `shop-web-2` shows only its after state, never
an empty resource or a fabricated before value. Show output differences outside resource counts.

## V04: Compare environments

Choose two parameter files for the same template and name the context for each. If scopes or
names differ, don't silently pair by friendly name, array index or screen position. With verified
source mapping, offer **Same declaration** as a separate comparison, explicitly not the same
Azure identity. For example, moving a resource to another resource group changes its ID.
Show a removal and an addition in the identity comparison, even if the declaration is unchanged.
Leave uncertain matches independently inspectable.

In the [environment picker](./mockups/review/inputs.svg), `rg-dev` and `rg-shop` belong to
different contexts. Switching back to a revision comparison must restore its own inputs.

## V05: Review source impact

Before a rename or removal, list known consumers grouped by file and highlight them on the
template graph. Distinguish direct references from transitive uses and flag unavailable callers.
This is source analysis, not a deployment prediction. Link to the [refactoring preview](./refactoring.md)
for the actual edit. Never apply a change from comparison mode.

![Review source impact for plan. The link leads to the web app's serverFarmId expression, not a predicted deployment.](./mockups/resources/impact.svg)

## V06: Trace a removal to its cause

Swap the shop comparison. The workspace and second site now appear only in the working tree
baseline. Keep them at their former positions and inspect their **Before** properties. For
`shop-logs`, the template still declares `logs`; it is the condition that changed outcome.

![A narrow review after swapping inputs. Changes grouped by parameter lead to the removed workspace's condition and previous properties.](./mockups/review/removal.svg)

**Group by cause** is available only with evaluation evidence. A single loop bound can explain
many additions or removals; summarize them under one input and expand on demand. For multiple
causes, list the contributing inputs without counting a resource twice. Keep an **Unknown cause**
group for unexplained changes. Don't use a nearby source edit as evidence.

## V07: Recognize an inconclusive review

- **No predicted changes** requires two complete, comparable results. A pure module extraction
  can produce this result even when the template graph changed. Offer **Compare templates**.
- **No matching changes** offers **Clear filters**. Keep the unfiltered totals visible.
- **Incomplete** names the affected input. Show diagnostics, Retry and any trustworthy matches.
  Never count a missing result as a removal. A failed comparison is not an empty diff.
- **Unmatched** entries stay visible outside the change totals, including with Changes only on.
  Keep missing, null, unknown and protected values distinct. Never reveal a protected value or
  infer equality from identical redaction labels.

![A complete comparison with no predicted changes can still have a template diff. Incomplete evaluation withholds totals and offers diagnostics.](./mockups/review/results.svg)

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
