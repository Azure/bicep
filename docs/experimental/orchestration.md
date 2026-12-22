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

The `max-staged-rollout-rules` linter rule reports an error on each `StagedRollout` declaration after the first in an orchestrator file. It counts conditional declarations even when their conditions are mutually exclusive. Other rule types do not count.

The `stack-region` rule requires a non-empty `region` for each active component. Instances of the same declaration must target distinct regions, ignoring case. Different declarations can share a region. For example, if `region: r` is inside a group loop over `regions`, `['eastus', 'westus']` is valid but `['eastus', 'EastUS']` is not.

The rule checks unconditional declarations for missing or blank literal regions in the orchestration file. Build the orchestration with a parameter file to check loop instances and conditions. The linter defers checks it cannot evaluate.

The `stack-deployment` rule requires each active component's parameter file to use `using ... with` with `mode: 'deployment'` or `mode: 'stack'`. Enable `deployCommands` for these parameter files. The rule checks both modes for a tenant, management group, subscription or resource group scope. Deployment-stack names, when provided, must be unique across active stacks, ignoring case. Scopes and names can vary by region. Build with the orchestration parameter file to check values derived from configuration layers. The rule defers unresolved properties independently.

The `stack-dependencies` rule checks active components even without a `StagedRollout`. A dependency on a whole collection (even one instance) or on another region starts the post-regional phase. Its dependents also run in that phase. An indexed dependency in the same region does not by itself start a new phase.

All post-regional components must target one region. Instances of a single declaration must run in the same phase and require the same set of declarations within it. For example, `app[0]` can require `database[0]` while `app[1]` requires `database[1]`. If only the second database is skipped, the apps no longer have matching prerequisites.

The `regional-rollout` rule checks the **effective waves** of a `StagedRollout`. All regional components in a region must run in one wave. For example, scheduling the East US database in wave 0 and its app in wave 1 splits East US. Selecting just the app is fine if its database rolls out in the same wave. Overlapping selectors are also fine when the resulting schedule keeps each region together.

Explicit component matches take precedence over region and label matches. The first match at each priority wins. Unassigned prerequisites move into the earliest wave that needs them, and dependents wait for their prerequisites. Components that depend on a whole collection or on another region, and their dependents, can run later in the same location.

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

Earlier experiments used `stack` instead of `component`. Rename the declaration keyword only. The child parameter file still selects `mode: 'deployment'` or `mode: 'stack'`.

The parser recognizes these declarations only when `orchestration` is enabled. With the feature off, parsing and error recovery are unchanged. With the feature on, the declarations are rejected outside the `orchestrator` target scope.

## Compilation and emission

Orchestrator files resolve component `.bicepparam` references, bind `group::component` dependencies, validate labels, loops, and cycles, and emit symbolic ARM templates with `OrchestrationStack` resources targeting the synthesized local-deploy extension.

**Current limitation:** deployment-stack execution and the `bicep orchestrate` CLI commands are not yet enabled on this branch.
