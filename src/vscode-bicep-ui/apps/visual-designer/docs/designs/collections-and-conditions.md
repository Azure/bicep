# Collections and conditions

[Scenarios](../scenarios.md#resources) · [Roadmap](../roadmap.md)

## R12: Repeat a deployment or make it conditional

**Collections and conditions (stage 14).** Repeat a resource or module a number of times or for each item
of an array (`[for ... in ...: {...}]`), or deploy it only if a condition holds (`if (...)`), from the drop
form and the inspector. Collections already draw as stacked nodes; conditions need a subtle marker of
their own. Editing an existing loop must keep the parts the designer does not understand, such as a
filtered or nested loop, editable only in source.

**Example:** use `if (enableLogs)` on a module, then inspect it with the condition visible.
The marker says *conditional*, not that the module will run. For a loop, show the item variable
and collection expression, not guessed deployment instances. Distinguish a repeated declaration
from an [array-valued property](./property-inspector.md#r05-edit-nested-values).

![Two declarations from shop.bicep. The workspace uses includeLogs, while sites repeats over range(1, siteCount).](./mockups/resources/repeat.svg)

Try both editors on the [shop template](./deployment-preview.md#example-a-parameter-only-change).
The excerpts show the start of each expression. Review the complete wrapper and unchanged body
before Apply. Changing `siteCount` in a parameters file changes the predicted instance count,
not this template's stack or its loop expression.

**Acceptance:** validate conditions as booleans and check loop variable collisions. Applying or
undoing a supported edit preserves the body and its comments. If removing a loop would leave an
item reference unbound, explain why and open the declaration in source.
