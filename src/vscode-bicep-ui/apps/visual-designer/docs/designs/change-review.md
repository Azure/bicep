# Reviewing a snapshot diff in Git

A reviewer opens the Git diff of `prod.snapshot.json` in VS Code. They don't have the
original template or parameters. Could they understand the change from the two snapshots
alone?

## Follow one change

In the [preview example](./deployment-preview.md), a visual comparison could highlight
the new site and workspace separately from the modified App Service plan. Selecting
`shop-plan` would show `sku.name` changing from `B1` to `P1v3` and take the reviewer
back to that property in the JSON diff.

The comparison would use the two revisions behind the Git diff. For example, if only
the SKU change is staged, reviewing the staged diff should show just that change, even
if the working tree includes the new resources. There's no need to regenerate a snapshot
or sign in to Azure.

## What counts as a change?

- Match resources by full resource ID, including scope, rather than by position in the
  file. Reordering the resource list alone shouldn't appear as a change.
- If an ID is ambiguous or evaluation was incomplete, show that uncertainty rather than
  reporting a definite addition or removal.
- A site whose `serverFarmId` matches the plan's ID references that plan. The snapshots
  alone don't establish a deployment dependency or identify the expression that changed.
- A resource missing from the new prediction isn't necessarily going to be deleted in Azure.

Would a list of changed resources with links to JSON be enough, or does seeing the
unchanged site next to the modified plan help reviewers understand the impact?

[More visual designer ideas](../ideas.md)
