# Drag and drop a resource

Today a drop inserts a declaration immediately. In this design, the drop places a temporary
marker on the canvas. Only confirming the form next to it changes the Bicep file.

## Choose a starting point

Search **Add > Resources** for a type, choose an API version and drag the result to the
canvas. To sketch the layout first, drag **Resource placeholder** instead and choose the
type at the drop point. Pressing Enter on a drag handle opens the same draft at the center
of the visible canvas.

![The Add panel shows resource types and API versions on the left and workspace modules on the right.](./mockups/resources/add-panel.svg)

## Create a resource

In a resource-group template, drop a storage account and choose **New**. The form suggests
a symbolic name and selects it for editing. The Azure resource name follows the symbol
until edited separately. Enter confirms valid defaults, so the quick path is drag, then Enter.

![A storage account draft with a plus marker and a New form at the center of the canvas.](./mockups/resources/new.svg)

**Add resource** replaces the marker with the new node at the same position. The camera
stays put. Any remaining required properties can be filled in using the
[property inspector](./property-inspector.md) or the source editor.

## Reference a resource instead

In a subscription-scoped template, the `logs` module deploys into `resourceGroup(sharedGroup)`.
It needs access to a storage account already in that group. The catalog shows storage accounts
as **Existing only** because this template can't deploy one directly at subscription scope.

Drop the type into the group's frame to prefill the scope. Choose `storageName` for the
account name and check the destination file and group before selecting **Add reference**.
If the scope includes a subscription, keep it rather than defaulting to the current one.

![The Existing form uses the storageName and sharedGroup parameters beside the logs module.](./mockups/resources/confirm-reference.svg)

The result is an `existing` declaration, not a second deployment. The
[dashed border](./scopes-and-containment.md) distinguishes the reference from `logs`.

In either flow, Escape cancels the draft without changing source, layout or undo history.
If validation fails, the draft stays open at the drop point with the error next to the field.
