# Experimental Features

> [!WARNING]
> Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.
>
> Microsoft customer support cannot provide assistance for issues that are caused by the use of an experimental feature, so use at your own risk.

Bicep exposes experimental features as a means of previewing new functionality that hasn't yet been stabilized for general availability. This provides a valuable way for us to release functionality and collect feedback, without affecting existing users, or introducing features that may require breaking changes.

## List of features

The following features can be optionally enabled through your `bicepconfig.json` file. For information on how to enable them, see [Configure your Bicep environment](https://aka.ms/bicep/config).

### `artifactAliasesAndRedirects`

Enables the artifact reference features from [REP 0022: artifact aliases and redirects](https://github.com/Azure/bicep/issues/19883), which are being implemented in stages. Currently:

- `oci:` is another spelling of `br:`, for example `module storage 'oci:contoso.azurecr.io/bicep/modules/storage:1.0.0'`.
- `file:` references a local module or extension, for example `module network 'file:../shared/network.bicep'` or `extension 'file:./extensions/foo.tgz' as foo`. In the `extensions` section of `bicepconfig.json`, a `file:` path is relative to the configuration file.

### `assertions`

Should be enabled in tandem with `testFramework` experimental feature flag for expected functionality. Allows you to author boolean assertions using the `assert` keyword comparing the actual value of a parameter, variable, or resource name to an expected value. Assert statements can only be written directly within the Bicep file whose resources they reference. For more information, see [Bicep Experimental Test Framework](https://github.com/Azure/bicep/issues/11967).

### `azExtensionConfig`

Enables configuration for the built-in `az` extension. This allows templates to specify a list of Azure resource provider namespaces via the `providers` property, which are registered at the start of a deployment. ARM will trigger a provider registration for each listed namespace on the target subscription.

Example:

```bicep
extension az with {
  providers: [
    'Microsoft.Storage' 
    'Microsoft.Compute'
  ]
}
```

(Note: This feature will not work until the backend service support has been deployed.)

### `conditionalFlowAnalysis`

Enables flow-sensitive type analysis. Bicep uses the conditions that guard an expression to refine the types of values inside it. This removes nullability warnings and type errors that previously required `!` non-null assertions or `any()` casts. Disabled by default.

```json
{
  "experimentalFeaturesEnabled": {
    "conditionalFlowAnalysis": true
  }
}
```

The declared types of parameters, variables, and outputs never change; only references inside a guarded location are refined. Emitted templates are unaffected.

#### Where conditions apply

A condition is applied to the following locations:

| Location | Assumes |
| --- | --- |
| The body of a conditional resource or module: `resource r '...' = if (condition) { ... }` | `condition` is true |
| The true branch of a ternary: `condition ? whenTrue : whenFalse` | `condition` is true |
| The false branch of a ternary | `condition` is false |
| The right operand of `&&`: `condition && right` | `condition` is true |
| The right operand of `\|\|`: `condition \|\| right` | `condition` is false |

Conditions compose across nested locations. A true `a && b` proves both `a` and `b`. A false `a || b` proves both `a` and `b` are false. Parentheses and `!` are supported.

Facts apply to parameters, variables, lambda and loop locals, and property paths rooted at one of them (for example, `config.network.subnetId`). Dot access and literal string indexes are equivalent, so `config.value` and `config['value']` refer to the same path.

#### Null checks

`x != null` and `x == null` narrow `x` in the appropriate branch:

```bicep
param vnet { name: string, resourceGroupName: string }?

resource vnetResource 'Microsoft.Network/virtualNetworks@2024-01-01' existing = if (vnet != null) {
  name: vnet.name
  scope: resourceGroup(vnet.resourceGroupName)
}

param tags object?
output tagCount int = tags == null ? 0 : length(tags)

param config { value: { name: string }? }
output name string = config.value != null ? config.value.name : ''
```

A successful safe-access check also proves the parent path exists. In the following example, both `config` and `config.value` are non-null in the true branch:

```bicep
param config { value: { name: string }? }?
output name string = config.?value != null ? config.value.name : ''
```

In an ordinary null branch (`x == null ? x : ...`), `x` has type `null`, so dereferencing it is an error. A safe-access null branch stays conservative, because a null result doesn't identify which part of the path was null.

#### `empty()` guards

A successful built-in `!empty(x)` check proves `x` is non-null. This is common for optional resource IDs:

```bicep
param storageAccountName string
param location string = resourceGroup().location

@description('Optional Log Analytics workspace to send diagnostics to.')
param logAnalyticsWorkspaceResourceId string?

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageAccountName
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
}

resource diagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = if (!empty(logAnalyticsWorkspaceResourceId)) {
  name: 'to-${last(split(logAnalyticsWorkspaceResourceId, '/'))}'
  scope: storage
  properties: {
    workspaceId: logAnalyticsWorkspaceResourceId
    metrics: [{ category: 'Transaction', enabled: true }]
  }
}
```

An `empty(x)` result does **not** prove `x` is null, because empty strings, arrays, and objects are also non-null. Only the built-in `sys.empty()` function is recognized; user-defined functions named `empty` are ignored.

#### Conditional resources and modules

Accessing a conditional resource or module normally raises [BCP318](https://aka.ms/bicep/core-diagnostics#BCP318), because it might not be deployed. If the surrounding guard proves the deployment condition, the warning is not raised:

```bicep
param location string = resourceGroup().location

param network {
  vnetName: string
  enableBastion: bool
}

resource bastionPip 'Microsoft.Network/publicIPAddresses@2024-01-01' = if (network.enableBastion) {
  name: '${network.vnetName}-bastion-pip'
  location: location
  sku: { name: 'Standard' }
  properties: { publicIPAllocationMethod: 'Static' }
}

// No warning: the guard proves bastionPip is deployed.
output bastionPublicIp string = network.enableBastion ? bastionPip.properties.ipAddress : ''
```

A guard proves a deployment condition when it:

- uses the same Boolean reference or property path, optionally negated (`enabled`, `!enabled`, `settings.enabled`);
- uses an equivalent literal comparison (`mode == 'prod'`, `'prod' == mode`, `!(mode != 'prod')`, or `enabled == true` for a non-nullable Boolean);
- uses an equivalent null or `empty()` check;
- implies a compound condition (`a && b` proves `a`; `(a && b)` proves `a && b`);
- excludes every other value of a literal union (see [Literal unions](#literal-unions)).

Nested resources require their parents' conditions as well. A guard does not prove that an `@nullIfNotFound()` resource exists, or that an indexed element of a conditional resource or module collection exists.

Comparisons with nullable Booleans keep three-valued logic: for `enabled bool?`, `enabled != false` does not prove `enabled == true`.

#### Literal unions

Literal `==` and `!=` comparisons refine literal union types in both branches:

```bicep
type productionSku = 'Premium_LRS' | 'Premium_ZRS'

param environment 'dev' | 'test' | 'prod'
param sku 'Standard_LRS' | 'Premium_LRS' | 'Premium_ZRS'

func premiumReplication(sku productionSku) string => sku == 'Premium_ZRS' ? 'zone-redundant' : 'locally-redundant'

// sku has type 'Premium_LRS' | 'Premium_ZRS' in the true branch.
output replication string = sku != 'Standard_LRS' ? premiumReplication(sku) : 'standard'

resource monitoring 'Microsoft.Insights/actionGroups@2023-01-01' existing = if (environment == 'prod') {
  name: 'prod-oncall'
}

// Excluding 'dev' and 'test' proves environment == 'prod', so monitoring is deployed.
output alertGroup string = environment != 'dev' && environment != 'test' ? monitoring.properties.groupShortName : ''
```

Comparing a non-literal `string`, `int`, or `bool` with `==` refines it to the matching literal type in the true branch.

#### Tagged unions

A comparison on the discriminator of a [tagged union](https://learn.microsoft.com/azure/azure-resource-manager/bicep/data-types#tagged-union-data-type) selects the matching members, so member-specific properties can be used without warnings:

```bicep
@discriminator('kind')
type ingressConfig = {
  kind: 'public'
  customDomain: string
  certificateId: string
} | {
  kind: 'internal'
  allowedSubnetId: string
}

param ingress ingressConfig

output endpoint string = ingress.kind == 'public'
  ? 'https://${ingress.customDomain}'
  : 'internal:${ingress.allowedSubnetId}'
```

This also applies to conditional resource and module bodies, and to tagged unions reached through property paths (for example, `settings.ingress.kind == 'public'`).

#### Editor support

- Hover shows the refined type at a guarded reference, such as `param input: int` instead of `int | null`, or `mode: 'prod'` instead of `'dev' | 'prod'`.
- Property and index completions use the refined type. After a discriminator check, completions include the selected tagged-union member's properties. If multiple members remain possible, only the discriminator is offered.

#### Limitations

The following are not analyzed yet. Existing diagnostics are retained in these cases:

- Aliases: facts about `x` do not apply to `var alias = x`, and `var hasValue = x != null` does not act as a guard.
- Case-insensitive comparisons (`=~`, `!~`) prove matching deployment conditions but do not refine value types.
- Dynamic or numeric indexes (`items[0]`, `config[key]`) and paths rooted at function calls.
- Numeric ranges, collection lengths, and functions other than `empty()`, such as `contains()` or `length()`.
- Facts common to every alternative of an `||` condition, such as `(x != null && a) || (x != null && b)`.
- Contradictory conditions are not treated as unreachable.

### `deployCommands`

Enables `deploy`, `what-if` and `teardown` command groups, as well as the `with` syntax in a `.bicepparam` file. For more information, see [Using the Deploy Commands](./experimental/deploy-commands.md).

### `legacyFormatter`

Enables code formatting with the legacy formatter. This feature flag is introduced to ensure a safer transition to the v2 formatter that implements a pretty-printing algorithm. It is intended for temporary use and will be phased out soon.

### `localDeploy`

Enables Bicep to run deployments locally, so that you can run Bicep extensions without a dependency on Azure (for example, to run scripts, or to interact with non-Azure APIs like Kubernetes or GitHub). For more information, see [Using Local Deploy](./experimental/local-deploy.md).

### `moduleExtensionConfigs`

Moves defining extension configurations to the module level rather than from within a template. The feature also
includes enhancements for Deployment stacks extensibility integration. This feature is not ready for use.

### `ociEnabled`

Switches all OCI registry operations to the ORAS transport, including Azure Container Registry (ACR), and enables Docker-based authentication for non-Azure registries (e.g. GitHub Container Registry, Docker Hub, self-hosted registries). When disabled (the default), Bicep continues to use the ACR SDK. For more information, see [Using OCI Registries](./experimental/oci-registries.md).

### `patch`

Enables the `@patch()` decorator for deploying resources using the PATCH HTTP method instead of PUT. This feature is restricted to Azure Policy DeployIfNotExists (DINE) scenarios, allowing policies to make incremental changes to existing resources without full redeployment.

> **Note**: This feature is intended for internal Azure Policy scenarios and is not intended for general public use. It requires specific backend support that is only available in Policy-initiated deployments.

```bicep
@patch()
resource existingVm 'Microsoft.Compute/virtualMachines@2023-01-01' = {
  name: 'my-existing-vm'
  properties: {
    hardwareProfile: {
      vmSize: 'Standard_D4s_v3'  // Only this property will be patched
    }
  }
}
```

### `resourceInfoCodegen`

Enables the 'resourceInfo' function for simplified code generation.

### `resourceTypedParamsAndOutputs`

Enables the type for a parameter or output to be of type resource to make it easier to pass resource references between modules. This feature is only partially implemented. See [Simplifying resource referencing](https://github.com/azure/bicep/issues/2245).

### `runtimeValuesInTagsAndSku`

Allows the use of runtime values (such as this.existingResource()) in `tags` and `sku` properties. By default, these properties are flagged as deploy-time constants, meaning they cannot reference runtime resource properties. Enabling this feature relaxes that restriction. (Note: This feature will not work until the backend service support has been deployed)

```bicep
resource example 'Microsoft...' = {
  name: 'example'
  location: resourceGroup().location
  sku: {
    name: this.existingResource().?sku.name ?? 'Standard'
  }
  tags: this.existingResource().?tags ?? {}
}
```

### `sourceMapping`

Enables basic source mapping to map an error location returned in the ARM template layer back to the relevant location in the Bicep file.

### `symbolicNameCodegen`

Allows the ARM template layer to use a new schema to represent resources as an object dictionary rather than an array of objects. This feature improves the semantic equivalence of the Bicep and ARM templates, resulting in more reliable code generation. Enabling this feature has no effect on the Bicep layer's functionality.

### `testFramework`

Should be enabled in tandem with `assertions` experimental feature flag for expected functionality. Allows you to author client-side, offline unit-test test blocks that reference Bicep files and mock deployment parameters in a separate `test.bicep` file using the new `test` keyword. Test blocks can be run with the command *bicep test <filepath_to_file_with_test_blocks>* which runs all `assert` statements in the Bicep files referenced by the test blocks. For more information, see [Bicep Experimental Test Framework](https://github.com/Azure/bicep/issues/11967).
### `userDefinedConstraints`

Enables the `@validate()` decorator on types, type properties, parameters, and outputs. The decorator takes two arguments: 1) a lambda function that accepts the decorator target's value and returns a boolean indicating if the value is valid (`true`) or not (`false`), and 2) an optional error message to use if the lambda returns `false`.

```bicep
@validate(x => startsWith(x, 'foo')) // <-- Accepts 'food' or 'fool' but causes the deployment to fail if 'booed' was supplied
param p string
```

### `waitUntil`

The feature introduces waitUntil decorators on resource data type. waitUntil() decorator waits for the resource until its usable based on the desired property's state. 

## Other experimental functionality

### `publish-extension` CLI Command

Command that allows the publishing of extensions to container registries. For more information, see [Using the Publish Extension Command](./experimental/publish-extension-command.md).

### Bicep MCP Server

See [Using Bicep MCP Server in VS Code (Preview!)](./experimental/mcp-tools.md).

### `docs` CLI Command

Generates module documentation. For command and template model details, see [Generate module documentation](./experimental/docs-commands.md).
