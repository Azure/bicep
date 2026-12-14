# Change review

[Scenarios](../scenarios.md#preview-and-review) · [Roadmap](../roadmap.md) · [Deployment preview](./deployment-preview.md)

## V01: Choose what to compare

**Compare** starts with a question. Keep both inputs and the comparison kind visible throughout.

| Question | Compare | Example |
| --- | --- | --- |
| What changed in the source structure? | Template graphs at two revisions | Extracting a module changes ownership and edges. |
| What changed in the prediction? | Two snapshots with their input context | The same extraction can leave every predicted resource unchanged. |
| How do environments differ? | One revision with two parameter files and explicit contexts | Production has an additional site. |

Start with prediction comparisons for [#17614](https://github.com/Azure/bicep/issues/17614).
Support a saved snapshot as a read-only baseline. Label absent input metadata **Unknown**.
Comparing must never update that baseline or require a checkout.

## V02: Review a parameter change

From a changed `.bicepparam` file in Source Control, choose **Compare deployment previews**.
Resolve each side's template, parameters, configuration and local modules at that revision.
Identify unsaved buffers on the working side. Don't accidentally use today's modules for HEAD.
Keep deployment context equal by default and surface any differences before comparing.

In the [shop example](./deployment-preview.md#example-a-parameter-only-change), the template is
unchanged. The second site and workspace appear only on the right. The first site is unchanged.
Selecting the plan shows one changed property, `sku.name`, rather than two unrelated nodes.

![Full comparison showing aligned resource groups at HEAD and in the working tree, two additions and the selected plan's SKU changing from B1 to P1v3.](./mockups/review/compare.svg)

Pair resources by reliable identity, including the resolved scope and resource ID for ARM
resources. Compare properties after matching, not by row order. An unresolved, ambiguous or
unsupported identity is **Unmatched**, not a confident removal or addition. Don't use placeholder
IDs as proof. For partial evaluations, flag the affected side and withhold definitive totals.
**Removed from prediction** never means **will be deleted in Azure**.

## V03: Inspect a difference

Synchronize pan, zoom and selection by default. Give matched nodes stable positions and reserve
space for a one-sided node. **Changes only** hides unchanged pairs without moving the rest.
Show signs and text as well as color; don't repurpose dashed reference borders. Provide the same
changes as a list. On narrow screens switch between **Before** and **After** at the same selection.

For the plan, show `B1` and `P1v3` side by side. Link to the [winning assignment](./value-tracing.md)
only when provenance exists. Distinguish absent, null, unknown and protected fields. Never expose
a protected value to explain a change. Show output differences separately from resource counts.

## V04: Compare environments

Choose two parameter files for the same template and name the context for each. If scopes or
names differ, don't silently pair by friendly name, array index or screen position. With verified
source mapping, offer **Same declaration** as a separate comparison, explicitly not the same
Azure identity. Otherwise leave unmatched resources independently inspectable.

## V05: Review source impact

Before a rename or removal, list known consumers grouped by file and highlight them on the
template graph. Distinguish direct references from transitive uses and flag unavailable callers.
This is source analysis, not a deployment prediction. Link to the [refactoring preview](./refactoring.md)
for the actual edit. Never apply a change from comparison mode.
