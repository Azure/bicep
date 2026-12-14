# Scopes and containment

[Scenarios](../scenarios.md#canvas-scope-and-cross-cutting-tasks) · [Roadmap](../roadmap.md)

## S01: Distinguish references from deployments

In the [shared storage example](./resource-authoring.md#r02-reference-an-existing-resource),
`logs` deploys into the group but `sharedStorage` is only referenced. Both S01 and S02 are
viewer-only (stage 7). The explicit rewrite in S03 requires editing (stage 8).

**Dashed existing resources.** Carry an `isExisting` flag from the declaration through the graph
protocol, graph comparison, and rendering. Changing the flag alone is metadata,
not topology, so it never invalidates layout. Draw a dashed border on the node or expanded container,
with "existing" in its tooltip and accessible name instead of a badge. Keep the dashes visible under
selection, focus and error styling, and in grayscale exports. Selection thickens the existing border
and uses the theme's focus color, without a second outline or a tinted fill. Deployed nodes stay solid;
references keep their dashed borders. Use slightly rounded dash ends and space the dashes evenly around
the outline so each corner gets a single, centered dash. Apply the same treatment to frames.

## S02: Identify a referenced resource group

**Referenced resource groups.** An `existing` resource or a module whose `scope` names a resource group
the file does not declare, such as `resourceGroup(sharedSubscription, 'shared-rg')` or
`resourceGroup(rgName)`, is drawn inside a dashed frame for that resource group. Its header shows the
resource group (a literal, or `param:`/`var:` and a name) and, below it, the subscription or "this
subscription"; the tooltip shows the full scope expression. The frame identifies a reference, not
proof that the group exists in Azure or that this file deploys it. Members keep their own borders,
so a module the file deploys stays solid inside a dashed frame.

Group **within one module instance** by the tokens of the resolved `resourceGroup(...)` call, ignoring
whitespace and comments between tokens, never changing literal contents. Include both arguments when
present. Two different parameters stay separate even if they hold the same value at deployment.
Keep stage 4's parent and declared-scope precedence. Don't group unresolved scopes, `resourceGroup()`
(the current scope), or expressions that depend on loop-local bindings. Frames join layout like
containers; dragging a node in or out stays visual-only, and membership comes only from source. Frames
for subscriptions or management groups are out of scope; the subscription is shown in the label instead.
Give frames their own node kind and stable IDs distinct from declaration IDs. A frame has no declaration
to rename or reveal. Offer Collapse/Expand, not Rename or Go to Source; retain source navigation on
each member.

## S03: Declare a referenced group

**Declare as existing resource.** For a frame in a writable file, preview the declaration and every affected
`scope` before applying. Only offer the rewrite if the expression is valid at file scope and every
member can use the new symbol without changing its target. The action adds
`resource <name> 'Microsoft.Resources/resourceGroups@<version>' existing = { scope: subscription(...), name: ... }`
and rewrites its members' `scope` to `<name>`. The frame then becomes an ordinary declared resource group
and stage 4's containment applies. The symbolic name comes from the resource group's literal name or its
parameter's name (`'shared-rg'` and `sharedResourceGroup` both become `sharedRg`), avoiding every name in
the file. A resource-group-scoped file can declare it this way too. The resulting declared group is
still `existing`, so its border stays dashed. It is one source edit and one undo step.

![Give the shared group a symbol and review the two matching scope edits. The file's subscription target is a separate source-only setting.](./mockups/resources/scope.svg)

In the [storage example](./resource-authoring.md#r02-reference-an-existing-resource) both `logs`
and `sharedStorage` must keep the same group and subscription. The preview summarizes the identical
scope replacements; expand the count to inspect each location. Undo restores the implicit frame.

## S04: Change target scope

The scope indicator shows the current file's target. Changing it can invalidate declarations and
callers, so edit `targetScope` in source. After a change, refresh the indicator and the available
resource types; don't carry version choices across scopes. Moving a node never changes its scope.
