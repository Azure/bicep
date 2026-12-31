# One optional strip below the card

[Visualization plan](../visualization-plan.md#progress) · [Source experience](./source-experience.md) · [Node inspection](./inspection.md)

The card identifies the declaration. The strip shows information relevant to
the current task. When there's nothing to report, show only the card.

## Source

These playground screenshots show [#20778](https://github.com/Azure/bicep/pull/20778),
currently in review. Compare the same module before and after expansion:

| Collapsed                                                                                                                        | Expanded                                                                                                                                                 |
| -------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------- |
| <img width="268" src="./screenshots/module-collapsed.png" alt="badModule shows one error, two warnings and one hidden child." /> | <img width="318" src="./screenshots/module-expanded.png" alt="badModule retains its own diagnostics. The db resource shows its own error separately." /> |

- **Left: declaration diagnostics.** Show severity icons with nonzero counts,
  errors before warnings. Errors also change the border color. Warnings alone
  leave the normal border intact. Keep ordinary edges neutral.
- **Right: hidden children.** For a collapsed resource or module, show the
  layers icon and the number of immediate graph children. Omit the indicator
  when expanded, empty or unknown. Don't count descendants, loop iterations
  or resources found in Azure. The tooltip spells out "1 child" or "2 children".
- **Accessible description:** State the counts in words, including severity.
  Neither color nor the icon alone should carry the meaning.

The strip is informational. Use the toolbar or context menu to expand and
collapse. Keep the cloud folder for remote modules and the stacked outline
for collections. A collection and a container are different concepts.

### Diagnostic ownership

Attribute each diagnostic to its innermost declaring resource or module.
A module call can have a compiler error of its own; don't copy diagnostics
from the called file onto it. Keep restore failures and retry actions separate.
The [Problems link](./source-experience.md#diagnostics) uses the document
total, which also includes errors outside graph declarations.

<img width="830" src="./screenshots/nested-resources.png" alt="Only blobService shows an error and a warning. Its parent storage and child containers logs and uploads have no strip." />

### Layout and interaction

The strip takes its own space below the body or child region. Don't reserve
an empty footer. A leaf grows around its center; the enclosing frames and
edge endpoints follow the rendered geometry. A change in diagnostics must
not move neighboring cards, change selection, reset the camera or add an
undo step. Reset Layout can resolve overlaps.

Keep the sizing contract in the [implementation architecture](https://github.com/Azure/bicep/blob/9e12a133fb61136713f83434367274a482362f0d/src/vscode-bicep-ui/apps/visual-designer/docs/architecture.md#positions-and-drawing).
The strip doesn't require a special Graph API. Don't introduce conditional
markers or corner badges. Reserve [dashed outlines](./scopes-and-containment.md)
for references in step 6.

## Other experiences

These are conceptual mockups, not additional requirements for Source.
Replace the contents of the strip instead of stacking rows.

| Experience                                           | What the strip communicates                                                                                               |
| ---------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------- |
| [Snapshot](./mockups/context-strip/snapshot.png)     | Show unresolved values alongside a child count. Distinguish incomplete evaluation from compiler warnings.                 |
| [Snapshot diff](./mockups/context-strip/diff.png)    | Show added, changed or removed instances. Removed means absent from the new prediction, not deleted in Azure.             |
| [What-If](./mockups/context-strip/whatif.png)        | Show the reported change. Hide unchanged strips by default. Don't double-count summarized changes.                        |
| [Deployment](./mockups/context-strip/deployment.png) | Show reported operation status, timing or failure details. Keep successes visible. No report means no strip, not Pending. |

Keep unmatched results in the change or operation list. A deletion may have
no node in the proposed graph. The strip complements the property diff or
operation details; it doesn't replace them.

![What-If concept: shop-web-01 has three modified properties and shop-api would be created.](./mockups/context-strip/whatif.png)

Mockups use illustrative data and Microsoft Azure architecture icons.
See [icon credits](./source-experience.md#icon-credits).
