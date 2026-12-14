# Value tracing

[Scenarios](../scenarios.md#preview-and-review) · [Roadmap](../roadmap.md) · [Expression editor](./expression-editor.md)

## E03: Follow a value

Start at a property, not a dependency arrow. In the [shop preview](./deployment-preview.md#p02-explore-predicted-resources),
select `shop-plan`, then **sku.name**. Show the evaluated value first, then the expression,
the parameter declaration and the assignment that supplied it. The template default is still
`B1`; the working tree overrides it with `P1v3`. At HEAD the same trace ends at the default.

**Template** can explain the expression without choosing a deployment. Don't show the default
as the effective value unless evaluation confirms it. A computed expression can have multiple
inputs: list them separately rather than inventing a linear chain. If a runtime function or
unavailable source stops the trace, explain where it stops. Never surface protected values.

![The selected plan's evaluated SKU leads back to the template default and the winning parameter assignment.](./mockups/preview/predicted-resources.svg)

## E04: Cross a module boundary

In the [network example](./module-authoring.md#m04-inspect-the-definition), start at `vnet.location`.
Each row links to the owning file. Back returns to the same instance and field.

| Step | File | What to show |
| --- | --- | --- |
| Property | `network.bicep` | `location: location` on `vnet` |
| Module input | `network.bicep` | `param location string`, required |
| Argument | `main.bicep` | `network.params.location` receives the caller's `location` |
| Template input | `main.bicep` | `param location string = 'westus2'`, default only |

If this call now passes `'eastus'` directly, stop at that literal. Other calls and the caller's
default haven't changed. If a published module exposes only its interface, stop at the boundary.
Offer [Find uses](./declarations.md#t07-find-uses) to follow the reverse direction.

![Two versions of a location trace. Passing the caller parameter leads to its default; passing a literal stops at the argument.](./mockups/expressions/trace.svg)

**Acceptance:** resolve symbols in the correct call and loop context, not by spelling. Don't
confuse the property key with the reference. Stop on cycles with a diagnostic. Navigation never
commits an edit or retargets a draft.
