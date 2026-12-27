# Orchestration

Orchestration is an experimental feature under development. Enable it in `bicepconfig.json`:

```json
{
  "experimentalFeaturesEnabled": {
    "orchestration": true
  }
}
```

This enables the target scope:

```bicep
targetScope = 'orchestrator'
```

Orchestrator files cannot declare ordinary `resource`, `module`, or `output` declarations. Parameters, variables, and types remain available. Existing target scopes are unchanged, whether or not orchestration is enabled.

Use an array of symbolic component references for dependencies, for example `requires: [database, sites[0]::app]`. Quoted names like `requires: ['database']` are not references and produce BCP491. A valid reference to a filtered-out instance does not create an edge.

`bicep orchestration build` checks resolved `config<T>()` values for active components, including nested required properties, array elements, unions and nullability. Errors identify the instance and property path, for example `settings.ports[1]`. An explicit literal label set in `config<T>({ region: 'west' })` selects that configuration instead of the component's own. Lookups whose labels are not statically known are deferred.

## Authoring checks

In an orchestration entrypoint, IntelliSense uses the child parameter files' `config<T>()` calls to suggest keys, nested properties and literal choices inside inline `values` objects. Property documentation lists the consuming components. Literal layer labels narrow the suggestions using inherited group and component labels, or the explicit labels passed to `config<T>(labels)`. Dynamic labels keep possible matches in scope. Ordinary contracts do not describe named namespaces.

A layer can supply a subset of the contract and include extra metadata. An incompatible supplied value (BCP495) or likely misspelling (BCP496) is a warning, not a build error. For example, a more specific layer can replace an incompatible default. These checks do not inspect arbitrary helper function results. Run `bicep orchestration build` to check the resolved configuration (BCP494).

Inside a `component` body, IntelliSense suggests `labels`, `version`, `requires`, `region` and `inputs`, excluding properties already present. In a `requires` array, use component references such as `backend` or `apps::backend`, not quoted names.

The compiler suggests corrections for likely misspellings of component properties and the `StagedRollout` rule type. Custom rule types and component metadata remain extensible. A direct unknown property on a typed `config<T>()` object or its nested objects is an error unless the contract explicitly allows additional properties. Use safe access for optional lookups.

`StagedRollout` requires a `groups` array. A selector lambda takes one argument and returns a boolean. Unscoped stages also support label filter objects, `regions` or `stacks`. A stage can have no active members. When specified, `name` must be nonblank and unique within the rule (case-insensitive), and `order` must be a non-negative integer. Equal orders share a wave.

`minimumWaitTimeBetweenBatches` is a non-negative ISO-8601 duration such as `PT1H`. For scoped rollouts omit it or use zero (`PT0S`). Within a scoped target collection, siblings with the same nonempty set of effective labels are ambiguous. The same labels can be reused under different parents.

## First-party orchestration

To enable additional orchestration linter checks, set both flags in `bicepconfig.json`:

```json
{
  "experimentalFeaturesEnabled": {
    "orchestration": true,
    "orchestration1p": true
  }
}
```

Setting `orchestration1p` without `orchestration` is a configuration error, even if the linter is disabled. The additional flag does not change the syntax or output format.

The `max-staged-rollout-rules` linter rule allows one unscoped `StagedRollout` and one per target group collection. It counts conditional declarations even when their conditions are mutually exclusive. Other rule types do not count.

A scoped rule uses a symbolic collection reference such as `target: sites::slots`. Each `groups` selector receives a group instance with effective labels, for example `selector: (slot) => slot.labels.slot == 'trial'`. Each active instance must match exactly one stage. The compiler emits the qualified `target` and concrete `instances` for each stage. Consumers order selected subtrees independently within each parent. Scoped ordering does not modify component `requires` or the unscoped regional stages.

The `stack-region` rule checks an explicit `region` or, when omitted, the effective `region` label. A supplied region must be non-empty. Outer iterations of the same declaration must target distinct regions, ignoring case. Inner group positions can share a region. The deployment scope and location come from the child parameter file.

The rule checks unconditional declarations for missing or blank literal regions in the orchestration file. Build the orchestration with a parameter file to check loop instances and conditions. The linter defers checks it cannot evaluate.

The `stack-deployment` rule requires each active component's parameter file to use `using ... with` with `mode: 'deployment'` or `mode: 'stack'`. Enable `deployCommands` for these parameter files. The rule checks both modes for a tenant, management group, subscription or resource group scope. Deployment-stack names, when provided, must be unique across active stacks, ignoring case. Scopes and names can vary by region. Build with the orchestration parameter file to check values derived from configuration layers. A missing property on a known configuration path used in the scope is an error even for untyped `sys.config()`. External inputs that are not yet available remain deferred.

The `stack-dependencies` rule checks active components even without a `StagedRollout`. A dependency on a whole collection (even one instance) or on another region starts the post-regional phase. Its dependents also run in that phase. An indexed dependency in the same region does not by itself start a new phase.

All post-regional components must target one region. Instances of a single declaration must run in the same phase and require the same set of declarations within it. For example, `app[0]` can require `database[0]` while `app[1]` requires `database[1]`. If only the second database is skipped, the apps no longer have matching prerequisites.

The `regional-rollout` rule requires each active regional component to match exactly one stage of an enabled unscoped `StagedRollout`. A stage may be empty. Post-regional components are excluded. A selector matching East US followed by one matching every region selects East US twice; exclude East US from the second selector. These coverage checks do not apply without `orchestration1p`.

The rule then checks the **effective waves** after delaying dependents until their prerequisites can run. All regional components in a region must run in one wave. For example, scheduling the East US database in wave 0 and its app in wave 1 splits East US. Groups with the same order share a wave, but a component still cannot match both groups.

The editor schema accepts only `error` for these rules. The compiler uses the standard linter settings and suppression behavior.

## Declaration syntax

With the feature enabled, Bicep parses, formats, and highlights these declarations:

```bicep
targetScope = 'orchestrator'

config settings = {
  labels: {}
  values: {
    regions: ['eastus', 'westus']
  }
}

component global 'global.bicepparam' = {
  labels: { stage: 'global' }
}

group regional = [for region in config.regions: {
  component app 'app.bicepparam' = {
    inputs: { location: region }
  }
}]

rule rollout 'stages' = {
  stages: ['canary', 'production']
}
```

Components and groups support conditional bodies (`if (...) { ... }`) and loops (`[for ...: { ... }]`), including filtered loops. Groups can contain decorated component declarations alongside ordinary object properties. The declaration keywords remain usable as identifiers and property names.

Groups can nest. Inner arrays may be computed from their parent, have different lengths or be empty. Labels are inherited through the hierarchy. A dependency on a sibling component selects the current instance; a parent component requiring `children::app` waits for all active `app` instances of `children` within that parent. Iteration order does not create dependencies.

Earlier experiments used `stack` instead of `component`. Rename the declaration keyword only. The child parameter file still selects `mode: 'deployment'` or `mode: 'stack'`.

The parser recognizes these declarations only when `orchestration` is enabled. With the feature off, parsing and error recovery are unchanged. With the feature on, the declarations are rejected outside the `orchestrator` target scope.

## Compilation and emission

Use `bicep orchestration build <file.bicepparam>` to emit schema `2.0`. This evaluates group and component loops, conditions, dependencies and rule selectors against the supplied parameters at build time. Rebuild to change those inputs.

`template` contains the native orchestration, not an ARM template. Each scope contains `groups` and `components`. A component's `requires` lists concrete instance names; `collectionBarrier` distinguishes whole-collection dependencies from local group references. Loop indices retain source positions across filters, for example `sites::roles::app[2][0]`. `children` stores each declaration's deployment template and parameter file once. Only these child deployments use ARM templates. The older symbolic template emission path is not used by `orchestration build`.

**Current limitation:** deployment-stack execution and the `bicep orchestrate` CLI commands are not yet enabled on this branch.
