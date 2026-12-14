# Module authoring

[Scenarios](../scenarios.md#module-calls-and-definitions) · [Roadmap](../roadmap.md) · [Shared interactions](./interactions.md)

There are two places to work: **the call** supplies arguments for one deployment, and **the
definition** declares the inputs shared by every caller. The inspector opens on the call.
Changing an argument must never edit the definition.

For a new call, start with [workspace modules](#m01-browse-modules) or
[registry modules](#m10-use-a-registry-module-or-template-spec). The walkthrough below starts
with a call that already exists.

## M04: Inspect the definition

Start with the `network` call in [main.bicep](./declarations.md#t01-view-template-parameters).
Choose **View definition** to see the module's input types, requiredness, descriptions, and
defaults, even when the module node is collapsed. In this example `network.bicep` contains:

```bicep
param location string
param addressPrefix string
param tags object = {}

resource vnet 'Microsoft.Network/virtualNetworks@2023-11-01' = {
  name: 'shared-network'
  location: location
  tags: tags
  properties: {
    addressSpace: {
      addressPrefixes: [addressPrefix]
    }
  }
}

output id string = vnet.id
```

**Acceptance:** the definition names `network.bicep`, not `main.bicep`. `location` is required
here even though the caller's same-named parameter has a default. Back returns to the exact call,
including when two declarations reference the same module.

## M05: Inspect the call

Select `network` in `main.bicep`. For each input, show the expression supplied by **this call**,
the module default if omitted, or **Missing** if required. An omitted `tags` is not the same as
explicitly supplying `{}`. An expression such as `location` is not its value at deployment.

![The caller in main.bicep passes two parameters and inherits tags. View definition opens network.bicep, where both strings are required and tags defaults to an empty object.](./mockups/modules/call-and-definition.svg)

**Acceptance:** viewing never materializes omitted values. Published module definitions are
read-only, but arguments in a writable caller remain editable. If only compiled metadata is
available, show known inputs and outputs without claiming the original Bicep is available. If
metadata is missing, show restore status and Retry, not an empty parameter list.

## M06: Supply a missing argument

Suppose the call is missing `addressPrefix`. Open the missing field and choose the compatible
`addressPrefix` parameter from **main.bicep**. The picker must not suggest the module's own input
as a value. Keep the missing-value indicator until a valid expression is supplied.

![The call has a missing addressPrefix. A draft supplies the caller's parameter and overrides location with a literal. Review shows both edits in main.bicep only.](./mockups/modules/edit-bindings.svg)

## M07: Change a binding

In the same draft, replace `location: location` with `location: 'eastus'`. This pins **only this
call** to a literal. To change the fallback for all consumers of the caller's parameter instead,
[edit the template default](./declarations.md#t04-edit-a-parameter). For optional `tags`, **Use
module default** removes the argument rather than copying the default into the caller.

![In a call with an explicit tags override, Use module default previews deleting just that argument.](./mockups/modules/clear.svg)

**Acceptance for M06 and M07:** validate the draft against the selected module's current interface.
Block Apply for missing required values or type mismatches. If the interface changes, retain the
draft for review. Apply both edits to the caller in one undo step. Leave the definition and any
second call unchanged. If `params` is computed and an individual argument can't be changed safely,
show the expression with **Edit in source**.

## M08: Consume an output

Expand **Outputs** and select `id` to see the type `string` and where `network.outputs.id` is used.
In the example, follow `networkId` to the caller's output. To create a new use, start from a
compatible destination field and pick `network.outputs.id` in the [expression editor](./expression-editor.md).
Preview the destination edit, not a change to `network.bicep`. Don't attempt to display a live Azure ID.

![Inspect the id output in the definition, then select network.outputs.id from a caller's expression picker.](./mockups/modules/output.svg)

## M09: Edit a local definition

Choose **View definition** and then **Edit definition** in a writable local file. Clearly identify
the affected file and known callers before editing a shared default. For example, changing the
default for `tags` affects calls that omit it, not explicit overrides. Reuse the
[parameter editor](./declarations.md#t04-edit-a-parameter). Offer no definition edits for published
modules; changes requiring caller rewrites remain source-only.

![With an additional backup call, only network inherits the new default. The proposed edit belongs to network.bicep.](./mockups/modules/shared-default.svg)

## M01: Browse modules

Open **Add** and choose **Modules** in the [Add panel mockup](./mockups/resources/add-panel.svg).

**The Modules tab** has a **Source** picker; this stage adds its first source, **This workspace**. It
lists **New module file** first, then the workspace's other Bicep files as paths relative to the
document (capped, so a large workspace cannot stall the panel). A file that targets another scope is
shown disabled, with the reason.

## M02: Reference a workspace file

**Referencing a file.** The drop form confirms the symbolic name, from the file's name, and names the
required parameters that will be inserted empty, rather than asking for values: they are usually
expressions best written in source or the inspector. The language server checks that the path is
relative, the file exists, is not the document, does not reference it, and targets the document's
scope, then inserts `module <name> '<path>' = { params: { ... } }` after the last module or resource.
The module arrives collapsed, with the stage 2 appearance, so the initial layout change stays small.

![Two alternative drops in main.bicep: call network.bicep with two inputs to complete, or create security.bicep and its call together.](./mockups/modules/place.svg)

**Acceptance:** start with a resource-group template before `network` exists. Confirming the
left form adds one call, not another file. Both required arguments are visibly unfinished.
Use [M06](#m06-supply-a-missing-argument) to complete them. Undo leaves the original module intact.

## M03: Create a module file

**New module file.** Ask for the file name and folder. Show the resulting relative path and inherit
the caller's target scope, just as for a workspace reference. A blank Bicep file targets a resource
group; for other targets, show and write the matching `targetScope` declaration. Defer other targets
until the form can also express the module's deployment scope. A module without children is a leaf.

Creating the file and declaring the module are one undo step, but file operations aren't atomic.
Before create or redo, check the parent version and require an unused path. Before undo, verify the
parent edit and that the created file is unchanged and not dirty. Never delete a user's subsequent
work. On partial failure, identify which change succeeded and how to recover; don't report success
or record a completed step.

## M10: Use a registry module or template spec

The Source picker adds `br/public`, each registry alias in `bicepconfig.json`, and each template spec
alias. Calling it a source, inside the Modules tab, keeps browsing a registry from reading as adding
one. A registry's modules load as the list scrolls, search filters them, and the search box also accepts
a typed `br:` or `ts:` reference. A module's version is chosen before it is dropped. A source that
cannot be reached says why and offers Retry; template specs need Azure sign-in to list.

Resolve the chosen version's target scope and required parameters before enabling confirmation.
If this needs a restore, make it explicit in the form, with Retry and Cancel. A failed lookup leaves
the draft intact; it must not insert a declaration with guessed parameters. Confirmation inserts
the versioned reference with empty required values, as for a workspace module. The node arrives
collapsed; availability of published Bicep source for expansion is a separate stage 3 concern.

![A restore failure keeps the registry choice and offers Retry. In a later upgrade review, incompatible bindings block the version change.](./mockups/modules/registry.svg)

Here `team` is an illustrative registry alias. The version numbers and interface are examples,
not a promise that a particular module is available. Confirming a call never changes the alias.

![Browsing a template spec alias requires sign-in. A separately restored registry call has a read-only interface without published source.](./mockups/modules/remote.svg)

## M11: Change versions

Before changing a pinned version, compare required inputs, removed arguments, and outputs used by
the caller. Defer switching in the designer until it can explain breaking changes without removing
bindings. For moving existing declarations into a new module, see [M12](./refactoring.md#m12-extract-a-module).

## M13: Remove a call

Start with `networkId` reading `network.outputs.id`. Reveal the blocking expression, then
return after replacing it in source. Recheck the call and its consumers before confirmation.
Removing `network` must leave `network.bicep` and any other call such as `backup` intact.

![Remove is blocked until networkId stops reading the output. Confirmation then targets only the network call.](./mockups/modules/remove.svg)
