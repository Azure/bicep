# Deployment preview

[Scenarios](../scenarios.md#preview-and-review) · [Roadmap](../roadmap.md) · [Compare previews](./change-review.md)

**Question:** What resources does this template predict **with these inputs**? Today the graph
describes declarations. [#17614](https://github.com/Azure/bicep/issues/17614) asks to see the
result of evaluating them, including resource names, scopes, properties and parameter-only changes.
Keep **Template** and **Deployment preview** as two views of the same work, not two editors.

| View | Unit on the canvas | What selecting it tells me |
| --- | --- | --- |
| Template | Declaration in a particular module call | Symbol, expression, dependencies and owning file |
| Deployment preview (proposed, read-only) | Predicted resource in a deployment scope | Evaluated properties, remaining unknowns and, when available, source |

Neither view queries Azure for deployed state. A snapshot is not an
[Azure What-If result](./change-review.md#v08-review-deployment-what-if). It cannot tell
you that a resource already exists, that Azure will delete it, or that deployment will succeed.

## P01: Open a preview

From **Template**, choose **Deployment preview**, then a compatible `.bicepparam` file. Show its
workspace-relative path and `using` target. Alternatively, open the designer directly from a
parameters file. Start with local Bicep targets. For unsupported targets or mismatched files,
explain why and offer another file or **Open source**. Don't pick the first file by name.

Show the deployment context separately from template parameters. Allow a subscription, resource
group, management group, tenant, location and deployment name as applicable. Clearly mark omitted
context that the evaluator replaces with placeholders. Don't infer a target from the signed-in
account. Changing a context field never changes a template default or a `.bicepparam` assignment.

![The preview picker identifies shop.bicep, the selected production parameters and the resource group. A placeholder subscription is labeled before evaluation.](./mockups/preview/choose-inputs.svg)

Here the subscription is still a placeholder. For the example below, replace it with the same
explicit subscription ID on both sides. **Cancel** returns to the original graph. **Preview**
evaluates in memory; it doesn't run a deployment.

### Example: a parameter-only change

Use `shop.bicep` for the [tour](./onboarding-and-discoverability.md#h02-try-a-feature),
[graph exploration](./graph-exploration.md#g02-find-a-declaration) and [review](./change-review.md#v02-review-a-snapshot-git-diff).
The target is a resource group. Supply `rg-shop` and the same subscription on both sides.

```bicep
param skuName string = 'B1'
param siteCount int
param includeLogs bool

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: 'shop-plan'
  location: 'eastus'
  sku: { name: skuName }
}

resource sites 'Microsoft.Web/sites@2023-12-01' = [for i in range(1, siteCount): {
  name: 'shop-web-${i}'
  location: 'eastus'
  properties: {
    serverFarmId: plan.id
  }
}]

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = if (includeLogs) {
  name: 'shop-logs'
  location: 'eastus'
  properties: {
    sku: { name: 'PerGB2018' }
  }
}
```

At HEAD, `prod.bicepparam` uses the SKU default:

```bicep
using './shop.bicep'

param siteCount = 1
param includeLogs = false
```

In the working tree, change only the inputs in `prod.bicepparam`:

```bicep
using './shop.bicep'

param siteCount = 2
param includeLogs = true
param skuName = 'P1v3'
```

For the [Git review example](./change-review.md#v01-choose-what-to-compare), assume the author
also regenerated the tracked `prod.snapshot.json` with the [snapshot command](../../../../../../docs/experimental/snapshot-command.md).
The reviewer opens that file's diff. Neither opening a preview nor reviewing a diff writes the file.

## P02: Explore predicted resources

With the working tree inputs, see **four** resources, not three declarations. The two sites are
separate instances. The conditional workspace is present. The plan still has one identity.
Organize resources by resolved scope, including management groups, subscriptions and resource
groups where known. A group header is navigation context, not an extra predicted resource.
Keep unknown scopes separate rather than merging on a placeholder. Collapse large groups and
page through large collections without discarding instance identities.

![Both web apps reference shop-plan through properties.serverFarmId. The workspace is unrelated. The read-only inspector traces P1v3 to the working tree parameter assignment.](./mockups/preview/predicted-resources.svg)

Group by deployment scope, not source folder or module. Don't count `existing` references as
predicted deployments.

### Property references in snapshots

In `rg-shop`, each site's `properties.serverFarmId` matches the `id` of `shop-plan`. Draw one
arrow from each site to the plan and none to `shop-logs`. Hover or focus an arrow to see the
property path. Selecting it reveals the matching field and target ID. Offer the same navigation
from the property inspector without having to hit the line.

- Start with known resource ID fields. Require a unique target of the expected type in the same
  snapshot. Never connect resources by display name, partial ID or an arbitrary string in a tag.
- With placeholder scope, an identical `resourceId(...)` expression on the field and a single
  target can show a reference **within this prediction**. It doesn't establish an Azure identity.
  For missing, ambiguous or protected values, omit the arrow rather than guessing.
- Label these links **Property reference**, not [Dependency](./dependencies.md). Replacing
  `plan.id` with a parameter containing the same ID can produce identical snapshots while
  removing the deployment dependency. Only the template graph can explain that distinction.

## P03: Inspect an evaluated property

Select `shop-plan`, then `sku.name`. Show **P1v3**. Where the evaluator can link the instance and
field to source, offer **Trace value** and **View in template**. The [trace](./value-tracing.md#e03-follow-a-value)
shows why the declared default `B1` did not win. Without a verified link, show the evaluated
property alone. Don't match a symbol by display name. No Apply, Add or Rename in this view.

## P04: Understand an incomplete result

- While loading, name the inputs being evaluated. On input or source changes, mark results stale.
  Refresh with the current compilation; ignore late responses for previous inputs. Don't display
  the previous graph under a new environment label.
- Surface diagnostics and label partial results **Incomplete**. Distinguish a known empty result
  from a failed evaluation. On failure offer **Open source**, **Retry** and **Back to template**.
- Show an unresolved expression as **Unknown**, not `false`, zero or a concrete placeholder ID.
  Suppress secure values and sensitive derivatives before they reach the webview, including in
  diagnostics, traces, exports and diffs. If safe display can't be established, withhold the value.

![A stale production preview keeps its input label and unknown condition. A failed development preview offers Retry, not the previous graph.](./mockups/preview/incomplete.svg)

These are failure variants, not results of the successful example above. Switch files while
the first refresh is in flight. A late response must not replace the second file's diagnostic.

## P05: Explain an exclusion

At HEAD there are only two predicted resources. With condition evidence, **Show excluded** lists
`logs` separately and explains `includeLogs = false`. It never adds a third predicted resource.
Without that evidence, an absent result is not proof of a false condition. An unknown condition
belongs with incomplete results, not exclusions.

![Two consecutive narrow-panel states: a list of two predicted resources, then an explanation for the omitted workspace with a link to the false parameter assignment.](./mockups/preview/excluded.svg)

## What the evaluator needs to provide

1. **First slice:** reuse [snapshot evaluation](../../../../../Bicep.Core/Utils/Snapshots/SnapshotHelper.cs)
   in memory. The existing [command](../../../../../Bicep.LangServer/Features/Custom/Parameters/BicepSnapshotCommandHandler.cs)
   writes a file; viewing must not create or overwrite a baseline. The [snapshot format](../../../../../Bicep.Core/Utils/Snapshots/Snapshot.cs)
   provides predicted resources, diagnostics and outputs. Start with safe resource fields and
   resolved scope paths. Keep unresolved identities explicit.
2. **With source mapping:** preserve the call path, declaration, loop instance and expression ranges
   alongside evaluation, without making [normalized snapshots](../../../../../../docs/experimental/snapshot-command.md)
   depend on module structure. This unlocks the trace, navigation and exclusion explanations shown
   above. Condition outcomes must be captured before omitted resources disappear.

**Acceptance:** switching inputs updates counts, scope and inspector together. Switching back restores
the template viewport, folds and selection. No workspace edit, undo entry or snapshot file is created.
