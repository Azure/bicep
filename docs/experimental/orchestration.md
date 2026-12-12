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

This initial implementation only introduces the feature flag, target scope, and declaration restrictions. The `stack`, `group`, `rule`, and `configuration` syntax, their semantic model, orchestration-specific emission, and deployment support will follow separately. Orchestrator files are not yet usable for deployments.
