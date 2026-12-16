# Referenced resources and scopes

In the [storage account example](./resource-authoring.md), the template deploys `logs`
into a resource group it doesn't declare. It also reads `sharedStorage` from that group.
The graph can show these distinctions even with editing turned off.

![The sharedStorage reference and its group have dashed borders. The logs module inside the group stays solid.](./mockups/resources/inspect-reference.svg)

- **Solid node:** the template deploys `logs`.
- **Dashed node:** `sharedStorage` is declared with `existing`.
- **Dashed frame:** the scope comes from `resourceGroup(sharedGroup)`, not a resource
  group declaration in the file. The frame doesn't verify that the group exists in Azure.

The group label includes the subscription so that identically named groups in different
subscriptions stay distinct. Moving a node changes its position, not its scope. Only a
source edit changes group membership.

## Give the group a symbolic name

The author could turn the frame into an explicit `existing` resource group declaration.
The preview shows the new declaration and both `scope` edits together. This is only
possible if both declarations can use the new symbol without changing their targets.

![The source preview introduces a resource group symbol and replaces two matching scope expressions.](./mockups/resources/scope.svg)

The group stays dashed because the template still only references it. One undo restores
both expressions and removes the new declaration.
