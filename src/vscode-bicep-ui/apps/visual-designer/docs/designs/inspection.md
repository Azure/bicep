# Inspect a declaration in place

[Source experience](./source-experience.md) · [Visualization plan](../visualization-plan.md#source-roadmap)

Proposal for steps 4–5. The mockups illustrate inspection, not the current
[canvas controls](./source-experience.md#canvas-controls) or [context strip](./context-strip.md).

**The card becomes the inspector.** Keep the icon, symbolic name and type as
its header. Show details inside the same boundary, without a second card,
connector or separate properties pane. The file explorer remains independent.

## Resources

Select `webVm` and choose **Inspect** from the floating node toolbar or
context menu. The node grows to show its properties and
dependencies. Inspect is not a cursor mode or a dock button.

![The webVm card shows three disk matches. Its dependency arrows still point to the network interface and the monitoring module.](./mockups/source/resource-inspection.png)

1. Show configured Bicep values and expressions, not evaluated deployment
   values. Identify the owning source file and offer Go to Source. Inspecting
   is read-only, even when resource creation is enabled.
2. Search by property name or Bicep path, including nested objects and arrays.
   Distinguish repeated paths using the parent name and index. In the example,
   `dataDisk02` is LUN 1, not the OS disk or `dataDisk01`. **Not set** means
   absent in source, not a known Azure default. The example illustrates a
   known optional field; exhaustive schema browsing and [property editing](./property-inspector.md)
   are not prerequisites for the first inspector.
3. Drill into an item without indenting every nested level. Back restores the
   search, scroll position and focus. Keep the header and footer visible,
   scroll the body and align values in a shared column. Wrap long expressions
   rather than hiding them or changing layout at an arbitrary character count.
4. Keep one inspector open. While inspecting, selecting another single node
   transfers inspection. Don't merge the properties of a multiple selection.
   Closing details with the header or close button keeps the node selected.

**Center on Node** belongs in the floating toolbar and node context menu, not
the expanded header. It works with details open or closed. When you right-click
a different node, center that node rather than the selected one.

## Modules

Ask two independent questions about `observability` in `main.bicep`:

- **Expand**: What resources are declared inside `monitoring.bicep`?
- **Inspect**: What arguments does this call pass, and what does it expose?

| Children  | Inspection | What the user sees                                                 |
| --------- | ---------- | ------------------------------------------------------------------ |
| Collapsed | Closed     | Module card with its symbolic name and type                        |
| Collapsed | Open       | The call, its inputs and outputs; no child graph                   |
| Expanded  | Closed     | A module frame containing the child graph                          |
| Expanded  | Open       | The frame header grows to show the call above the same child graph |

### Expanded

The VM depends on the module call. Inside the frame, Application Insights
depends on the Log Analytics workspace. The children belong to the module
file, so they don't appear in the caller's declaration list.

![Expanded observability module with a dependency from insights to workspace and Inspect available on the node toolbar](./mockups/source/module-expanded.png)

### Expanded and inspecting

Choose **Inspect**. The details appear between the module header and its
children. The VM's arrow still terminates at the module. The child cards and
their dependency remain visible. Closing inspection hides only the details;
collapsing the children hides only the child graph.

![The observability header now shows the caller's two arguments, the inherited tags default and the workspaceId output. Both child resources remain visible below it.](./mockups/source/module-inspection.png)

Start at the **call**. Here `main.bicep` supplies `location` and `environment`
as expressions and omits `tags`. Distinguish an inherited default from an
explicit empty object and a missing required input. Show output names and
types, not invented runtime values. If the user follows the definition,
identify `monitoring.bicep` and return to the same invocation, even if the
file is called twice.

Inspection should not force expansion or a module restore. Show what is known
from published metadata. When information is unavailable, show the existing
[source status and recovery actions](../architecture.md#remote-modules),
not an empty list suggesting there are no inputs.

### Other containers

Apply the same distinction to resource containers: inspecting a virtual
network shows its properties above its subnets. Preserve the children's
relative positions and individual fold states. If collapsing a parent hides
the inspected child, close those details and select the parent. Do not
silently replace child details with the parent's properties.

## Layout and refresh

- Use existing gaps first, then move neighboring nodes just enough to make
  room. Keep dependency endpoints attached to the current boundary during
  expansion and collapse. Never draw a separate line to inspection details.
- Treat the extra space as temporary. Don't write positions to source, add
  a history step, or run Reset Layout. Closing inspection restores unaffected
  positions without undoing deliberate moves or source changes made meanwhile.
  Preserve the existing history behavior for folding a container.
- Don't automatically fit or zoom out. Pan only as needed to keep the
  inspected card accessible. On small screens allow scrolling inside the card.
  With reduced motion, apply the final geometry without animation.
- Request details on demand. Discard late responses after the selection or
  compilation changes. A property edit can invalidate details without changing
  the [topology revision](../architecture.md#layout-contract). If a declaration
  disappears, close its inspector instead of showing stale data.

## Checks before moving on

Try the four module states in both orders. Repeat with two calls to the same
file, an unavailable module and a resource containing children. Inspect a
child, collapse an ancestor, undo the collapse and verify that hidden details
did not become a separate history entry. Test keyboard-only operation, a
split editor and export while inspection is open.

The mockups illustrate the interaction, not a layout algorithm. Validate
spacing on wide and deeply nested containers before choosing the final sizing
rules. See [icon credits](./source-experience.md#icon-credits).
