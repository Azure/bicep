# Expression editor

[Scenarios](../scenarios.md#canvas-scope-and-cross-cutting-tasks) · [Shared interactions](./interactions.md)

## E01: Replace a literal with a reference

In the [storage account inspector](./property-inspector.md#r05-edit-nested-values), reuse the drop
form's `param:` and `var:` chips. Extend the picker with compatible properties, module outputs,
and functions (including supported `list*` functions). Filter against the destination's type,
scope, and evaluation rules. For instance, a parameter default cannot depend on a deployed resource.

**Replace a literal with a reference.** Choose **fx** beside **Location** to open the expression
picker. Show compatible suggestions first and explain why `locations` can't be used. Choosing
`param: location` previews an unquoted identifier, not the string `'location'`. Switching back to
**Literal** before applying restores the original `westus2` draft.

![The Location picker offers parameters, variables, resource properties and functions. Choosing the location parameter previews replacing the westus2 literal before Apply.](./mockups/expressions/bind-expression.svg)

**Acceptance:** selecting a suggestion updates the draft, not the file. The chip identifies the
symbol's kind; the preview shows the exact Bicep that Apply would write. An incompatible value
or a reference cycle explains why it cannot be applied.

For a resource reference, use this picker or [connect two resources on the canvas](./property-bindings.md#d03-connect-from-the-canvas).
Both routes edit the consumer's draft.

## E02: Inspect a computed value

Show `union(commonTags, extraTags)` as written and link to its source. Don't convert it to
key/value rows, evaluate functions against Azure, or rewrite the inputs. If an expression is
unsupported, opening and closing the editor must preserve it byte for byte.

![The tags expression has Edit in source instead of editable rows. A separate change to accessTier never rewrites tags.](./mockups/inspector/remove.svg)
