# Resource authoring

[Scenarios](../scenarios.md#resources) · [Roadmap](../roadmap.md) · [Shared interactions](./interactions.md)

## R01: Add a resource

Today a palette drop creates a resource directly. Stage 8 proposes confirming every drop, including
one made from the [placeholder row](./mockups/resources/add-panel.svg). For a deployable type, pick
**New**, check the symbolic name and resource name, then **Add resource**. Show any required values
still to fill in; use [the inspector](./property-inspector.md) or source to finish the declaration.

**The Add tool.** Select and Hand stay visible. Editing adds **Add** (`A`) after the divider.
Its panel opens with **Resources**. Keep whole-catalog search pinned at the top. Directly below it,
offer **Resource placeholder** for authors who want to place a resource before choosing its type.
Keep it above Featured, Recent, and All because it doesn't belong to a particular view. While a query
is active, hide the placeholder and the browse tabs so the first row is a match. Clearing the query
restores the previous view. Keep API version selection as today.

Show the Resources and Modules tabs only once Modules arrives in stage 9. The panel steps aside while
a drop is being confirmed and returns with the same query, version choices, scroll position, and focused row.

**Discoverability.** The [catalog](../../../../../Bicep.LangServer/Features/Custom/Visualization/ResourceTypeCatalog.cs)
currently filters by where a type can be deployed. Both the panel and the form must also include types
that can be read at a supported scope. For example, in a subscription-scoped file, show storage
accounts as **Existing only**, select Existing on drop, and explain why New is unavailable. Recheck the
chosen API version before inserting; never silently switch a draft between New and Existing.

**Keyboard placement.** With focus on a result's drag handle, Enter starts a draft at the center of
the visible canvas. This is the keyboard equivalent of dropping, not a shortcut to insert. The same
form opens, with no inferred scope from whatever happens to be under the center point.

![Keyboard placement in a resource-group template. A plus at the center and a New form identify the pending storage account before confirmation.](./mockups/resources/new.svg)

**The drop form.** Dropping a type and dropping the placeholder open the same form beside a placeholder
at the drop point, in screen space, following pan and zoom:

- The **type is the form's heading**: a select-only dropdown showing the type's icon and name, with the
  API version beside it. Its searchable list overlays the form, so the form keeps its size, and opens
  upward near the bottom of the window. A dropped type fills it in; for the placeholder, the list opens
  first. The default symbolic name comes from the type, which is why the type comes first.
- **Symbolic name** is the first field, pre-filled from the type and selected, and has focus, so typing
  replaces it and Enter accepts it.
- **New** or **Existing.** Both have a **Name**: for New it follows the symbolic name until edited; for
  Existing it is required and starts empty.
- **Resource group**, for Existing only, since Bicep lets `scope` name another resource group only for
  `existing` resources and modules. It suggests the resource groups the file declares (choosing one
  writes `scope: rg`, so the node lands in that container), and dropping onto a resource group container
  or a referenced frame (stage 7) in the destination file fills it in. Preserve the subscription as
  well as the group. Never substitute the current subscription for an expression the form can't
  represent; show the full scope or require an explicit choice. If the file doesn't declare the group,
  the resource joins the frame with the identical scope, or creates one. In a
  subscription-scoped file the field is required for resource-group-level types.
- **Value fields** take literal text, or `param:` and `var:` to reference the file's declarations: typing
  either suggests the matching declarations (those of a fitting type first; others are marked and
  refused), and choosing one shows it as a chip that keeps focus, so Enter still adds and Backspace
  removes it.
- **Confirm.** Show the destination file and label the action **Add resource** or **Add reference**.
  Enter in an open picker accepts only the highlighted choice; Escape closes that picker first.
  Otherwise Enter submits a valid form once. Cancel, Escape, or a click outside dismisses an unsubmitted
  draft without an edit, layout, or history step. A pan isn't a click. On rejection keep the draft,
  show the reason inline, and return focus to the field that needs attention.

**Language server.** Generate `resource <name> '<type>@<version>' existing = { name: ..., scope: ... }`
through the same version-checked creation, correlated placement, and undo as a new resource. Validate
before inserting: the type can be read at the scope, a referenced parameter or variable exists and is a
string, and the file's target scope allows the resource group (resource-group- or subscription-scoped
files only).

## R02: Reference an existing resource

Use [the same scope and border rules](./scopes-and-containment.md) as the viewer. The following
sequence shows the combined experience once the Add panel, outline, and inspector are available.

These are proposed states, not screenshots. In this example a subscription-scoped file already deploys
the `logs` module with `scope: resourceGroup(sharedGroup)`. The author wants to **read** a storage
account in that group, not deploy another one.

**1. Find a type.** Two views of the same Add panel, once workspace modules are available. The grip
starts placement; choosing a version or a source doesn't insert anything. Storage accounts are still
discoverable even though this file can't deploy one directly. The existing `logs` call sets its scope
in source; stage 9 can't supply that scope for a new call.

![Resources shows storageAccounts marked Existing only. Modules lists workspace paths and explains why a file at another scope is disabled.](./mockups/resources/add-panel.svg)

**2. Confirm the reference.** Dropping into the frame suggests its scope. The author can check the
resource group and the destination file before committing. The plus sign distinguishes the draft
from a reference even without color.

![A storage draft beside the logs module. The form shows Existing, the storageName parameter, the sharedGroup parameter, and Add reference.](./mockups/resources/confirm-reference.svg)

**3. Inspect the result.** With the later authoring panels open, the outline shows where the two
values come from. The inspector shows only what can be set on this reference, not a form for
reconfiguring the remote account. The solid module and dashed account share a dashed frame.

![The new sharedStorage reference selected between the declarations outline and its inspector. The logs module is still solid.](./mockups/resources/inspect-reference.svg)

The only source change in this example is:

```bicep
resource sharedStorage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storageName
  scope: resourceGroup(sharedGroup)
}
```

Do not convert a deployed resource to `existing` in the form. That would stop deploying the resource
and could require deleting configuration. Leave that change to the source editor.

## R08 and R13: Change the resource contract

**R08.** Start with a deployed `archive`. Compare its configured paths against the requested
version, including nested and computed values. Review any missing, read-only or newly required
fields before switching. Don't remove a value or guess that a computed expression is portable.
If validation fails, keep the old version and offer the exact source location.

**R13.** Converting that deployment to an `existing` declaration is a different operation.
Explain which settings no longer apply and open the declaration in source. Never switch it
as a side effect of selecting an API version or moving it between frames.

![Check archive's properties against another API version, or inspect why conversion to an existing resource needs a source edit.](./mockups/resources/changes.svg)

![Alternative API checks: review a version-only change after validation, or retry an unavailable schema without replacing the current version.](./mockups/resources/version-check.svg)

## R09: Delete a declaration

Before deleting `plan`, [check source impact](./change-review.md#v05-review-source-impact).
Reveal `webApp.properties.serverFarmId` and block removal while a known reference remains.
Repeat the check after any change. If the check is incomplete, explain the gap and use source.
Confirm the symbol and file before removing only the declaration. This isn't a cloud operation.

![A delete request reveals the app that still reads plan.id, with a link to the contributing expression.](./mockups/resources/impact.svg)

## R10 and R11: Copy or add a child

**R10.** Duplicate a single deployed account into the same scope. Require a distinct symbol
and resource name before previewing the copy. Preserve the original references and don't
claim a locally unique name is available in Azure. Cancel creates nothing.

**R11.** Choose a compatible parent, child type and child name. The preview must explicitly
show `parent: vnet` and the child segment `apps`, not a second copy of the parent name.
Verify the type, API version and scope again before writing. Complete required properties
in the inspector. The new child belongs to the parent because of source, not its drop point.

![Separate creation forms for a copy of archive and a subnet with an explicit virtual network parent.](./mockups/resources/duplicate.svg)

## Placement and layout

**Placement and layout.** The placeholder is a temporary overlay outside the authoritative graph:
dragging, choosing, Escape, and cancellation neither modify Bicep nor request graph layout. A committed
form becomes a pending declaration at the drop point, then a position. Dropping inside a container is
visual placement only; it must not set a parent, scope, or network relationship, except through the
Resource group field the user confirms.

| Event                                                       | Intended outcome                                                                                                |
| ----------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| Drag, fill in, or cancel a drop form                        | No graph layout, code edit, or camera movement                                                                  |
| Commit an independent explicitly placed resource            | Place it where dropped; do not reflow or auto-fit                                                               |
| Undo an independent explicitly placed resource              | Remove that node; do not reflow surviving nodes or move the camera                                              |
| Commit edges, a module subtree, or other structural changes | Lay out affected nodes if possible; preserve the drop point and camera, with explicit Tidy Layout as a fallback |
| Reset/Tidy Layout requested by the user                     | Recompute layout as requested, with the existing viewport-preservation contract                                 |

Layout already stays put for an independent resource placed by a drop and removed by undo.
Structural changes, such as a resource joining a frame, can still trigger reflow under a fixed
camera. Review those cases before shipping.
