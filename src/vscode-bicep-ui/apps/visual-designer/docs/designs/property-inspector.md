# Inspecting a resource property

An author wants to change the storage type of `dataDisk02` on `webVm`. Searching the file
for `storageAccountType` also finds the OS disk and the first data disk. How could the
designer help the author change the right one?

## Find the value

Selecting `webVm` could show its configured properties. A search for `storageAccountType`
could group matches by disk name and logical unit number, with a link to each assignment
in Bicep. That alone might be useful even if editing stays in the source editor.

## Try a reversible edit

For a literal value, the author could choose another storage type and review the Bicep
diff before applying it. Only the selected disk's assignment should change. Cancel would
leave the file untouched, and a single [undo](../undo-redo.md) would revert the edit.
If the source changed while the draft was open, the author would need to review it again.

If the value comes from a parameter shared by several disks, replacing the expression
with a literal changes how the template works. Would jumping to the parameter declaration
be more useful than offering an edit in the inspector?

[More visual designer ideas](../ideas.md)
