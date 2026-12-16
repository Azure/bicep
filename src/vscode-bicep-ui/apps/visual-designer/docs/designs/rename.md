# Rename a symbol inline

Select the App Service plan and press `F2`, or choose **Rename** from the node toolbar.
The symbolic name becomes an editable field. The icon, resource type and connection to
the web app stay in place.

![Left: F2 selects plan on the canvas. Right: entering webApp shows a name conflict beside the field.](./mockups/refactoring/rename.svg)

`webApp` is already taken, so the field stays open. Enter `hostingPlan` instead and press
Enter. The web app's `serverFarmId` changes from `plan.id` to `hostingPlan.id`. Renaming
the symbol doesn't rename the Azure resource or change its `name` property.

The same interaction applies to module calls in writable files. Escape cancels the draft.
After a rename or [undo](../undo-redo.md), the node keeps its position and selection.
Double-click still opens the declaration in source.
