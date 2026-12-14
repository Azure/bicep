# Property bindings

[Scenarios](../scenarios.md#canvas-scope-and-cross-cutting-tasks) · [Dependencies](./dependencies.md) · [Expression editor](./expression-editor.md)

**Connect resources by editing a Bicep expression.** The consumer reads a value from the
provider. The resulting arrow points from the consumer to its dependency. Connecting resources
doesn't add an explicit `dependsOn`, reparent a node or move it.

## D02: Bind a field to a resource property

In this independent example, `main.bicep` has a web app, a plan and an existing parameter
`planId`. The web app currently uses the parameter. Replace it with a reference to the plan.

```bicep
param planId string

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: 'shop-plan'
  location: 'eastus'
  sku: { name: 'B1' }
}

resource webApp 'Microsoft.Web/sites@2023-12-01' = {
  name: 'shop-web'
  location: 'eastus'
  properties: {
    serverFarmId: planId
    httpsOnly: true
  }
}
```

When the field is known, use its [expression picker](./expression-editor.md#e01-replace-a-literal-with-a-reference)
to choose `plan.id` for **Server farm ID**. Preview the replacement in `webApp`'s
[existing draft](./interactions.md#drafts-and-validation), alongside any other pending changes.
Show the Bicep expression, not a quoted string or a resolved Azure ID.

**Acceptance:** only the expression `planId` in `serverFarmId: planId` becomes `plan.id`.
Don't remove the now unused parameter or modify the plan. Keep the unused-parameter warning
visible when that lint rule is enabled. After Apply, [inspect the compiled dependency](./dependencies.md#d01-trace-a-dependency).
Undo restores the parameter reference and removes the edge if nothing else contributes to it.

## D03: Connect from the canvas

When the two resources are known, connect them first and choose properties second. Try dragging
**Connect** from the node toolbar onto the other node. Anchor the line to the node boundary
from the start, not the toolbar or the Properties panel. The whole node is a drop target;
no permanent ports are needed. Dragging the node body still moves it.

After the drop, suggest **Set on webApp:** `properties.serverFarmId` and **Use from plan:** `id`.
Let the author choose another compatible pair and review the exact edit before adding it to the
draft. A string type alone doesn't make `plan.name` a valid plan ID. Prototype how to present
multiple plausible pairs without making authors browse two full property trees.

**Acceptance:** the same pair produces the D02 draft regardless of drag direction. Always show
which declaration would change. A drop never writes source. Cancel restores the selection and
draft without adding a layout history entry.

## D04: Resolve an unavailable binding

Activate **Connect** with a click or Enter, then choose the other resource without dragging.
Allow searching by symbol and call path for offscreen providers. Choosing a property never
applies the edit. Escape backs out one level. Cancelling the gesture, losing
pointer capture or dropping on empty space leaves the original draft and focus intact.
In this separate example, `webApp.tags.networkId` needs a string. The `network` call
exposes an ID and an array of address prefixes. `networkLabel` already depends on the app.

![Keyboard picker with a type mismatch, a cycle and a module boundary. A module output is available instead of its private resource.](./mockups/bindings/unavailable.svg)

- Only set writable fields. Values can come from readable properties of `existing`
  resources. Check scope, type, deploy-time restrictions and cycles against the entire draft.
  Explain rejected candidates. Do not surface protected values in a preview.
- For a nested module, offer accessible [outputs](./module-authoring.md#m08-consume-an-output),
  not private symbols. Don't create an output or cross a file boundary on the user's behalf.
- A collection needs an unambiguous element expression in the consumer's loop context. Never
  infer an index from screen position. If the edit needs a guard, transform or index the
  picker can't preserve, show **Edit in source**.
- Hide **Connect** in Hand, read-only views, exports and when editing is off. A stale
  response must not reopen a picker or retarget a draft after the provider changes.

## D05: Change or remove a binding

Select an edge or choose the same relationship in the keyboard list. Group all contributing
expressions under one pair of endpoints. **Change** starts D02 with the current choice.
**Remove** previews removing an optional field, not deleting the resources. Require a
replacement for a required field. For a complex expression, navigate to its exact range.

![Two fields contribute to one edge. Removing the optional tag leaves the server farm reference and the edge intact.](./mockups/bindings/contributors.svg)

**Acceptance:** in this variant `webApp` also has `tags: { hosting: plan.name }`. Removing
`tags.hosting` leaves `properties.serverFarmId` untouched. A separate explicit `dependsOn` is
never removed as a side effect. When only an explicit dependency remains, explain that there
is no property binding to edit.

## Implementation order

1. **Read first.** Start with [graph construction](../../../../../Bicep.LangServer/Features/Custom/Visualization/VisualGraphBuilder.cs)
   and the [edge model](../../../../../Bicep.LangServer/Features/Custom/Visualization/Models/VisualGraphModels.cs).
   The graph describes declaration dependencies, not editable ranges. Resolve contributors for
   the selected pair and graph revision on demand. Distinguish explicit dependencies, direct
   expressions and indirect uses through variables. Keep the call path and original endpoints
   when the canvas projects an edge onto a folded module.
2. **One expression operation.** Implement the field picker and draft replacement before dragging.
   Revalidate the original expression, document version and provider at Apply. Reuse the property
   editor's preview and undo. Test the example above, two contributors, a changed provider and
   two calls to the same module. Do not add property paths to layout identity.
3. **Add gestures.** Keep the [node toolbar](../../src/features/canvas/components/NodeToolbar.tsx)
   and [node movement](../../src/core/hooks/use-node-drag.ts) separate. Exercise mouse and keyboard routes
   at different zoom levels, cancellation, wrong targets, folded modules and an existing draft.
