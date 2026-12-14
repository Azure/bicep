# Property inspector

[Scenarios](../scenarios.md#resources) · [Roadmap](../roadmap.md) · [Shared interactions](./interactions.md)

## R03: Inspect a resource

Selecting a resource shows a form generated from its type: required
properties first, enums as choices, nested objects and arrays as sections, and descriptions from the type
schema. Each field holds a [literal or expression](./expression-editor.md). Keep a draft for **one declaration**, not one field
or a selection of resources. List unsupported properties without rewriting them. For `existing`,
offer only properties allowed on the reference, not the deployment form. Keep published source read-only.

Compare [the reference inspector](./mockups/resources/inspect-reference.svg) with the
[deployed account](#r05-edit-nested-values). Only the deployed account offers an access tier.
In [deployment preview](./deployment-preview.md#p03-inspect-an-evaluated-property) the same
inspector shows predicted properties without editing controls.

## R04: Find an optional property

Use [one scrolling body](./interactions.md#panels-and-navigation). For `webVm`, search for
`storageAccountType`, open the unset match on `dataDisk02`, and choose a value. Only that
disk's draft should change; the OS disk and the first data disk must keep their original types.

**Find a field without scrolling through the whole schema.** Start with configured properties and
missing required fields. **All** also shows optional fields. Search both labels and Bicep paths across
the schema, including collapsed and unset fields. Show each result's parent path, not just its name.
Opening a result reveals the field; Back restores the query, focus, and scroll position. Browsing an
unset object creates nothing in source.

![A VM inspector scrolled to storage settings and data disks. Searching storageAccountType distinguishes the OS disk from two data disks by name and LUN.](./mockups/inspector/browse-properties.svg)

Keep short groups inline. Open a large object or array item at full panel width with a breadcrumb
and Back, rather than indenting fields at every level. Load children on demand. Preserve drafts and
expanded sections when moving between levels.

## R05: Edit nested values

Here `archive` is a **deployed** storage account in a resource-group-scoped file.

**Change a nested value.** Expand **Properties** and choose **Cool** for **Access tier**. Show the
Bicep path and a preview next to the field, not in a second dialog. The inspector can't edit the
individual tags returned by `union(...)`, so it shows the expression and links directly to it in source.

![Required storage account fields and a nested access tier edit. Only properties.accessTier changes from Hot to Cool; the tags expression stays intact.](./mockups/inspector/edit-property.svg)

**Edit an array item.** Continue the VM search from R04. The selected item has no `managedDisk`
object in this example. Review the insertion on LUN 1 only. Going Back or changing the search
must not append another disk, change array order or apply the draft.

![Choose dataDisk02 and add its managed disk type. The other disk stays StandardSSD_LRS.](./mockups/inspector/array.svg)

To use a value from another resource, [drag the field's link handle](./property-bindings.md#d02-drag-from-a-field)
or choose the equivalent keyboard action. The result joins the same batch as a literal edit.

| Property shape | Example | Editor |
| --- | --- | --- |
| Boolean | Boot diagnostics `enabled` | True or False; distinguish an omitted optional value from `false` |
| Integer | OS disk `diskSizeGB` | Number field with units and inline validation; write a number, not a string |
| Enum | `accessTier` | Choice list, with an expression alternative |
| String array | VNet `addressSpace.addressPrefixes` | One editable CIDR per row, e.g. `10.0.0.0/16`; preserve order |
| Object array | VM `storageProfile.dataDisks` | Summarize by name and LUN; open one disk to edit it |
| Dictionary | `tags` | Key/value rows for a literal object; flag duplicate keys |
| Discriminated object | A typed object with a `kind` discriminator | Show fields for the active variant; use source if switching would discard values |
| Computed collection | `dataDisks: [for disk in disks: ...]` | Show the expression and **Edit in source**, not editable rows for inferred instances |

![Append a second address prefix without reordering the first. In a separate typed input, a destructive variant switch goes to source.](./mockups/inspector/shapes.svg)

## R06: Review changes across sections

Start with the full editor. The outline and selection identify the owner of the draft. The
inspector scrolls independently while the dependency path and pending actions stay visible.

![Full authoring view: webVm is selected in the outline and linked to its network interface and subnet. The scrolled inspector retains three edits.](./mockups/inspector/editor.svg)

**Edit across sections.** In `webVm`, increase the OS disk size, enable boot diagnostics, and update
an environment tag. Scrolling past the disk must not lose its edit. **Review** shows all three
changes. Revert the tag, then Apply and Undo to verify both remaining values move together.

Each [property diff](./interactions.md#property-diffs) keeps its location and Revert action above
the two lines. Back returns to the same field and scroll position. Reverting the last change
returns to a clean inspector; there is nothing to apply. See [drafts and validation](./interactions.md#drafts-and-validation).

![A scrolled VM inspector with three pending edits. Review shows disk size, boot diagnostics and a tag as Bicep diffs, with individual Revert actions and one Apply all button.](./mockups/inspector/review-properties.svg)

## R07: Remove a property

**Remove** previews the deletion of an optional property, not an assignment of `null`, `false`,
or an empty string. Required properties cannot be removed. Don't delete a parent object, a sibling,
or an attached comment by accident. If a minimal edit can't preserve them, offer **Edit in source**.

![Remove the configured access tier. The single minus row omits that property and leaves computed tags intact.](./mockups/inspector/remove.svg)
