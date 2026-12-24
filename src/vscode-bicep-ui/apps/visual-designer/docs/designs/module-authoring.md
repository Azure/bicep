# Drag and drop a module

The **Modules** tab in the [Add panel](./resource-authoring.md) uses the same placement
gesture as resources. A drop can reuse a Bicep file or create a new one.

![Two alternative drops in main.bicep: reference network.bicep or create security.bicep and its first call.](./mockups/modules/place.svg)

## Reuse a workspace file

Drag `network.bicep` onto `main.bicep`'s canvas. The form suggests `network` as the
symbolic name and lists the required inputs. Confirming adds a collapsed module at the
drop point. Only `main.bicep` changes. A file that would introduce a cycle or requires
an unsupported deployment scope is unavailable, with the reason shown beside it.

The call still needs values for its required inputs. [Inspecting it](./inspection.md#modules) shows what the caller
supplies and which defaults come from the module. For example, bind `addressPrefix` to
a parameter in `main.bicep` and override `location` for just this call.

![The module inspector previews two argument changes in main.bicep without editing network.bicep.](./mockups/modules/edit-bindings.svg)

## Create a file with its first call

Drag **New module file**, choose a folder and enter `security.bicep`. Before confirmation,
show the new file's path, its target scope and the declaration to insert in `main.bicep`.

Creating the file and adding the call form one [undo step](../undo-redo.md). Unlike undoing
a reference to a workspace file, this may remove a file. If the author has since edited
`security.bicep`, stop rather than delete their work. If only one file operation succeeds,
show what changed and how to recover.
