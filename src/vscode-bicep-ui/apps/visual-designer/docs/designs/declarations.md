# Template declarations

[Scenarios](../scenarios.md#template-declarations) · [Roadmap](../roadmap.md) · [Shared interactions](./interactions.md)

**Goal:** understand a file's public inputs, trace their uses, and change the declaration without
mistaking it for a deployment value. The outline and navigation are proposed for stage 12. The
editable fields below use the stage 13 inspector. Mockups are proposals, not screenshots.

## T01: View template parameters

Open **Declarations** in `main.bicep`. The outline shows symbols declared in this file, not a
merged list of inputs from every nested module. Expand **Parameters** to see names, types, and
which values are required. Select `location` to inspect it without opening the source editor.

This example also drives the [module walkthrough](./module-authoring.md#m04-inspect-the-definition).
The caller is `main.bicep`:

```bicep
@description('Default deployment region.')
param location string = 'westus2'
param addressPrefix string

module network './network.bicep' = {
  name: 'network'
  params: {
    location: location
    addressPrefix: addressPrefix
  }
}

output region string = location
output networkId string = network.outputs.id
```

![The main.bicep outline lists two parameters. Selecting location highlights the network call and lists both the call and region output as uses.](./mockups/declarations/inspect-parameter.svg)

**Acceptance:** opening or selecting an entry changes neither source nor layout. The outline works
with editing off. An empty section says "No parameters" and offers **Add parameter** only in a
writable file with editing enabled. An unresolved type is shown as unresolved, not as `string`.

## T02: Inspect a parameter

Show the declared type, description, decorators, default expression if present, and requiredness
from the language server. Label a default as a default, never as the deployed value. Preserve the
name of a user-defined type and link to its definition. Show `@allowed` choices and constraints
alongside the value. For `@secure()` inputs show the type and secure status, not a resolved value
or a plaintext preview. Leave edits that would expose protected values to source.

![Two other inputs: environment has an allowed list and a default; adminPassword shows the secure decorator and no value.](./mockups/declarations/constraints.svg)

## T03: Add a parameter

Choose **Add parameter**, enter a unique symbolic name and type, then optionally add a default
and description. Show the resulting declaration before applying. Explain when callers would need
to supply a new required argument. If the change requires coordinated caller edits, offer **Edit
in source** instead of silently breaking the calls.

![An optional environment parameter in main.bicep. Review shows the new description and default before insertion.](./mockups/declarations/add-parameter.svg)

**Acceptance:** a duplicate name or incompatible default keeps the draft open with the error.
Cancel inserts nothing. A successful insertion selects the new outline entry and undoes in one step.

## T04: Edit a parameter

Change the default for `location` from `'westus2'` to `'eastus'`. Review shows **main.bicep** and
the changed declaration, not a resolved region for each consumer. The module call still passes
`location`; explicit deployment overrides still win.

![Editing the default in main.bicep shows the previous and proposed param declaration. The module's argument and the deployment parameters file stay untouched.](./mockups/declarations/edit-default.svg)

Use the [expression editor](./expression-editor.md) for valid default expressions. Removing a default
is distinct from assigning an empty string. Recheck consumers before changing a type, constraint,
or requiredness. Preserve decorators the form can't edit. If their effect can't be validated, link
to source instead of guessing.

**Acceptance:** Apply replaces only the default expression in this example. Undo restores its exact
text. Neither action edits `network.bicep`, the call's `params`, or a `.bicepparam` file.

## T05 and T06: Rename or delete

Show references before either action. A caller, deployment parameters file, or external consumer
may depend on the name even if the file has no local uses. Don't equate an empty workspace search
with proof that deletion is safe. Defer visual changes to public names until the designer can
preview the affected files and replay the whole operation. This differs from
[renaming a resource symbol](./refactoring.md#f01-rename-a-resource-or-module).

![Two alternative actions on location. Rename previews the changed references and deployment assignment. Remove identifies the uses that block deletion.](./mockups/declarations/input-impact.svg)

In this variant `prod.bicepparam` also assigns `location`. Renaming the parameter changes the
value expression in `location: location`, not the module's argument key. Leave `region` named
`region`. Removing the parameter must not silently substitute its default at any of these sites.

## T07: Find uses

For `location`, **Used by** lists `network.params.location` and `region`. Highlight the module
on the canvas and the output in the outline. Follow a row to the exact binding or expression.
Back restores the selection and scroll position. A declaration with no uses shows an empty list,
not a missing panel. Don't count the property key `location:` as a second use of the parameter.

## Other declarations

| Task | View | Proposed editing boundary |
| --- | --- | --- |
| T08: variable | Show the inferred or explicit type, expression, and consumers. | Edit the defining expression once. Don't inline it at each use. |
| T09: output | Show its type and expression, with navigation to the producer. | Edit the expression in the defining file. Don't rewrite a caller's `.outputs` references. |
| T10: type | Show members, optionality, constraints, and uses. | Follow named types rather than recursively expanding cycles. Edit the definition in source. |
| T11: function or import | Show the signature or imported name, alias, origin, and references. | Navigate to the definition; distinguish published source from a writable alias declaration. |
| T14: add a variable or output | Offer Add from the corresponding outline group. | Require a name and expression, plus a declared type for outputs. Preview one insertion. |
| T15: rename or remove | Separate local references from external consumers of outputs. | Block removal on known uses. Check callers before renaming a public output. |
| T16: change a type, function, or import | Keep the full declaration accessible. | Use source for creation and structural edits until the designer can preserve the complete syntax. |
| T17: metadata, assertions and extensions | Group by declaration kind. Show a safe summary and its origin. | Navigate to source; never evaluate an assertion or reveal protected configuration to populate this list. |

**T08 and T09.** In a file with a `webApp`, try these as independent edits. For `prefix`, show
the inferred type after changing the expression. For `region`, check the new producer against
the declared output type. Neither edit changes the name or writes to the consumer.

![Two single-expression drafts: edit a string variable and replace the producer of an output.](./mockups/declarations/values.svg)

**T10, T11 and T16.** Selecting a named member follows its definition. A local import alias
opens the importing file for edits; **Open definition** follows the exported name instead.
When the definition isn't available, preserve the alias, origin and known signature.

![Inspect optional type members and distinguish the local function alias from its exported name.](./mockups/declarations/symbols.svg)

**T14 and T15.** The first pair shows alternative insertions before the symbols exist.
The second shows why a local rename and a public deletion need different checks.

![Add a variable with an inferred type, or expose a module output as a typed template output.](./mockups/declarations/add-values.svg)

![Renaming prefix updates the interpolation. Removing network's id output is blocked by a known caller.](./mockups/declarations/consumer-check.svg)

## T13: Deployment values

An assignment in a `.bicepparam` file supplies a value for a deployment. It does not declare the
parameter. Don't infer which parameters file is active or write a supplied value into a template
default. Editing deployment assignments remains a source task in this proposal.
To see the effect of an assignment, explicitly [open a deployment preview](./deployment-preview.md#p01-open-a-preview).

![Two source navigation tasks: inspect file-level declarations (T17) or open a specific deployment override without editing the template (T13).](./mockups/declarations/source.svg)
