# Onboarding and discoverability

[Scenarios](../scenarios.md#understand-and-share) · [Roadmap](../roadmap.md) · [Explore the graph](./graph-exploration.md)

Help should explain the diagram already in front of the reader. All examples below are proposals.
**Help** in the bottom right opens the legend, shortcuts, a tour and **What's new**. Keep those
available with editing off. Never put a mandatory tour between opening a file and reading it.

## H01: Read the legend

**Help** opens a popover directly above the button, aligned to its right edge with the same
8 px gap as the Add popover. Keep Help visibly active. If space is tight, scroll the symbol list
instead of covering the history controls. Opening the legend doesn't replace the inspector or
change the viewport. Choose Help again or click outside to dismiss it.

On the [shop template](./deployment-preview.md#example-a-parameter-only-change), choose **Help**
and focus **Dependency**. The arrow points from the consumer `sites` to the plan it needs.
The conditional `logs` workspace has no such relationship. Highlighting the edge and both
endpoints answers the question without selecting or moving anything.

![Graph legend above the active Help button in the bottom right. The pinned dependency highlights the arrow from sites to plan and dims logs.](./mockups/understand/legend.svg)

- Explain arrows in context. **Dependency** in Template comes from the compiler. In deployment
  previews and snapshot diffs, **[Property reference](./deployment-preview.md#property-references-in-snapshots)**
  means a field points to another predicted resource, not that one must deploy first. For the
  working tree, highlight both web apps and the plan and leave the workspace dimmed.
- Show the marks used in this view first. **All symbols** includes modules, references,
  containers, errors and restore states with their actual glyphs. Reuse the same visual treatment
  as the graph. A dashed border means [reference](./scopes-and-containment.md), not disabled or
  uncertain. A frame groups contents; it is not a dependency arrow.
- Count matching declarations, not loop instances. A conditional collection matches two rows;
  don't sum the rows. In preview count predicted resources instead. State whether counts are
  for the visible graph or include hidden results.
- Hover or keyboard focus previews a highlight. Activate to pin it. Escape clears a pin first;
  with no pin, Escape closes the popover and returns focus to Help. Dismissing the popover clears
  any highlight. Preserve the prior selection, camera and filters.
- Announce the match count and provide a list of matches, not just a color change. An empty
  category explains its symbol without offering a highlight.

## H02: Try a feature

Offer **Take a tour** on first use. For returning users, **What's new** lists only features
available to them. An optional cue points to the actual control rather than a release note.
Here the reader has opened the deployment preview walkthrough:

![Full template canvas with a small first-step callout below Deployment preview. The graph, scope, viewing controls and Help launcher remain available.](./mockups/understand/preview-tour.svg)

1. **Choose inputs.** Open the preview picker. In the sample, choose `prod.bicepparam`.
2. **Find the instances.** Follow `sites` to the two predicted web apps. Explain why the
   template showed one stack. If mapping is unavailable, open the sample explanation instead.
3. **Inspect the plan.** Select `shop-plan` and [trace the SKU](./value-tracing.md#e03-follow-a-value).

Keep steps short, anchored and skippable. Never advance on a timer. Don't cover the target or
steal focus on open. Offer Back, Skip and replay from Help. Remember dismissal per user and
feature, not in the workspace. If the target disappears, offer the isolated sample or exit.
No step should require enabling edits, changing the user's file or generating a snapshot file.

## H03: Start from an empty file

For a valid template with no graph nodes, explain what appears on the canvas. Offer **Explore
sample** in a separate temporary view and **View declarations** for a file containing only inputs
or outputs. With editing enabled, **Browse resources** opens Add; it doesn't insert a resource.
When compilation fails, show diagnostics instead of implying that the file is empty.

![Full Template view with one parameter and no graph nodes. The sample, declarations and resource catalog are separate choices.](./mockups/understand/empty.svg)

**Acceptance:** closing the sample restores the original empty graph, selection and file.
It must not create a file, dirty the editor or add an undo entry.

## H04: Learn a shortcut

List actions for the current mode and platform, including Select (`V`), Hand (`H`), holding
Space to pan, and returning to source. Show the same bindings in tooltips. Don't intercept typing
in search or inspector fields. Closing Help returns focus to its launcher.

![Keyboard shortcuts in the Help popover, with Windows bindings and Add available in an editable template.](./mockups/understand/shortcuts.svg)
