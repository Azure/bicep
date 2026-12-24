# Edit resource properties

This later authoring proposal builds on [read-only inspection](./inspection.md#resources).
Choose **Inspect** on a resource to see its configured properties and any missing required fields.
The inspector can also show optional properties from the resource type, without adding
them to the file just because someone opened a section.

## Find the right disk

On `webVm`, searching for `storageAccountType` finds the OS disk and two data disks.
Each result includes its parent path so the author can pick `dataDisk02` even if the
field isn't set yet.

![The inspector distinguishes storage type matches by disk name and logical unit number.](./mockups/inspector/browse-properties.svg)

Choose a storage type for `dataDisk02`. Only that disk's draft changes. If a field
uses a shared parameter, show the expression and link to its declaration rather than
silently replacing it with a literal.

![The second data disk gets a managed disk type while the first keeps StandardSSD_LRS.](./mockups/inspector/array.svg)

## Review one resource at a time

Edits to different sections of the same VM stay together. In this example the author
changes a disk size, boot diagnostics and a tag. The Bicep diff lets them revert just
the tag before applying the other two edits.

![Three pending VM edits with a Bicep diff and a separate Revert action for each change.](./mockups/inspector/review-properties.svg)

Cancel discards the draft. **Apply all** writes the remaining changes as one
[undo step](../undo-redo.md). If the source changed in the meantime, show the conflict
before applying anything.
