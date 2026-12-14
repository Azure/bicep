# Property bindings

[Scenarios](../scenarios.md#canvas-scope-and-cross-cutting-tasks) · [Dependencies](./dependencies.md) · [Expression editor](./expression-editor.md)

**Set a field by pointing to the resource that supplies its value.** The gesture starts at
the consumer. The arrow points to the dependency, just like a committed Bicep reference.
This is an expression edit, not a command to add `dependsOn`, reparent a node or move it.
Start with a field when you know what you need; start on the canvas when you know the two resources.

## D02: Drag from a field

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

**1. Start on the right.** Select `webApp` in Template. On hover or focus, the link handle
next to **Server farm ID** offers **Connect property**. Drag it onto `plan`. Keep the inspector
on `webApp` and show the field at the start of the tether. Highlight eligible providers without
selecting them. Do not put a permanent port next to every property on the graph.

![Full designer during a drag from Server farm ID on the right onto plan on the canvas. The app remains selected.](./mockups/bindings/field-drag.svg)

**2. Choose a value.** Release over the node, not a small port. Anchor the picker to the node,
flipping or scrolling it before covering the field or controls. Keep the previous value visible.
Rank `id` first when the destination expects a plan ID. Label other string expressions honestly:
type compatibility alone doesn't make `plan.name` a valid plan ID. Don't invent resource-specific
recommendations when metadata is missing. Never commit even a single match on drop.

![The picker next to plan recommends id and distinguishes other strings. The original expression remains visible.](./mockups/bindings/choose-value.svg)

**3. Review the draft.** Choosing `id` returns focus to the field. Show `plan.id`, not a
resolved Azure ID or a quoted string. Count a replacement once, even if the user changes it
twice. Other unsaved fields remain in the [same draft](./interactions.md#drafts-and-validation).

![The binding draft replaces planId with plan.id. After Apply, selecting the edge reveals the expression and its owner.](./mockups/bindings/inspect-edge.svg)

**Acceptance:** only the expression `planId` in `serverFarmId: planId` becomes `plan.id`.
Don't remove the now unused parameter or modify the plan. Keep the unused-parameter warning
visible when that lint rule is enabled. After Apply the graph reflects the
compiled dependency. Undo restores the parameter reference and removes this edge if nothing
else contributes to it. Neither gesture moves either node or creates a layout history entry.

## D03: Connect from the canvas

In Select, drag **Connect properties** from the hovered or selected node's toolbar to the
provider. Dragging the node body still moves it. The same example starts on `webApp` and
ends on `plan`. Show the consumer file and two separately labeled choices, with a suggested
pair if known. Changing the destination field invalidates any incompatible value selection.
**Add to draft** returns to the inspector; **Cancel** restores the prior selection and draft.

![Dragging from the app toolbar to the plan opens a pair picker. The preview shows exactly which expression would be replaced.](./mockups/bindings/node-pair.svg)

**Acceptance:** either route produces the same draft. Starting from the opposite node must
not reverse the edit silently. Offer **Swap** before choosing fields only when the other
declaration is also writable. Recompute both choices after swapping. Resolve any dirty
declaration before changing owners.

## D04: Resolve an unavailable binding

Activate the handle with a click or Enter to search by symbol and call path without dragging.
This also works for offscreen providers. Enter on a result opens its properties; Enter on a
property chooses it, never Apply. Escape backs out one level. Cancelling the gesture, losing
pointer capture or dropping on empty space leaves the original draft and focus intact.
In this separate example, `webApp.tags.networkId` needs a string. The `network` call
exposes an ID and an array of address prefixes. `networkLabel` already depends on the app.

![Keyboard picker with a type mismatch, a cycle and a module boundary. A module output is available instead of its private resource.](./mockups/bindings/unavailable.svg)

- Filter **Set** to writable fields. **Get** can include readable properties of `existing`
  resources. Check scope, type, deploy-time restrictions and cycles against the entire draft.
  Explain rejected candidates. Do not surface protected values in a preview.
- For a nested module, offer accessible [outputs](./module-authoring.md#m08-consume-an-output),
  not private symbols. Don't create an output or cross a file boundary on the user's behalf.
- A collection needs an unambiguous element expression in the consumer's loop context. Never
  infer an index from screen position. If the edit needs a guard, transform or index the
  picker can't preserve, show **Edit in source**.
- Hide binding handles in Hand, read-only views, exports and when editing is off. A stale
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
   and [node movement](../../src/core/hooks/use-node-drag.ts) separate. Hit-test providers with the
   current camera transform; draw the tether in screen space. Exercise mouse and keyboard routes
   at different zoom levels, cancellation, wrong targets, folded modules and an existing draft.
