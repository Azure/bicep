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

stack global 'global.bicepparam' = {
  labels: { stage: 'global' }
}

group regional = [for region in config.regions: {
  stack app 'app.bicepparam' = {
    inputs: { location: region }
  }
}]

rule rollout 'stages' = {
  stages: ['canary', 'production']
}
```

Stacks and groups support conditional bodies (`if (...) { ... }`) and loops (`[for ...: { ... }]`), including filtered loops. Groups can contain decorated stack declarations alongside ordinary object properties. The declaration keywords remain usable as identifiers and property names.

The parser recognizes these declarations only when `orchestration` is enabled. With the feature off, parsing and error recovery are unchanged. With the feature on, the declarations are rejected outside the `orchestrator` target scope.

## Compilation and emission

Orchestrator files resolve stack `.bicepparam` references, bind `group::stack` dependencies, validate labels, loops, and cycles, and emit symbolic ARM templates with `OrchestrationStack` resources targeting the synthesized local-deploy extension.

**Current limitation:** deployment-stack execution and the `bicep orchestrate` CLI commands are not yet enabled on this branch.
