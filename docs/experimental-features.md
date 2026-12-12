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
- `<alias>::` references an artifact through an alias defined in the `artifacts.aliases` section of `bicepconfig.json`. An alias has a `type`:
  - `oci`: a `registry` and an optional `repositoryPrefix`. `company::storage:1.0.0` with `{ "type": "oci", "registry": "contoso.azurecr.io", "repositoryPrefix": "bicep/modules" }` references `oci:contoso.azurecr.io/bicep/modules/storage:1.0.0`. If `repositoryPrefix` is a complete repository, the reference can name only the tag or digest, as in `storage:::1.0.0`.
  - `ts`: a `subscriptionId` and `resourceGroup`. `specs::webapp:v1` references `ts:<subscriptionId>/<resourceGroup>/webapp:v1`.
  - `file`: a `path` relative to the `bicepconfig.json` that declares the alias. `modules::network/vnet.bicep` with `{ "type": "file", "path": "./modules" }` references `modules/network/vnet.bicep` next to that configuration file, from any folder that uses it.

  `mar::` (`mcr.microsoft.com/bicep`) and `avm::` (`mcr.microsoft.com/bicep/avm`) are predefined, for example `module storage 'avm::res/storage/storage-account:0.32.1'`. They can be overridden by `oci` aliases, for example to use a private mirror. Artifact aliases are independent of `moduleAliases`: `br/<alias>:` and `ts/<alias>:` keep using `moduleAliases`, and `<alias>::` only uses `artifacts.aliases`. Scheme names (`br`, `oci`, `ts` and `file`) can't be used as alias names.
- `loadTextContent`, `loadJsonContent`, `loadYamlContent`, `loadFileAsBase64` and `loadDirectoryFileInfo` accept `file:` paths and file aliases as well as relative paths, for example `loadJsonContent('config::settings.json')` or `loadDirectoryFileInfo('config::policies')` with `{ "type": "file", "path": "./config" }`; `loadDirectoryFileInfo('config::')` lists the alias root. A registry reference (`oci:`, `br:`, `ts:` or an `oci` or `ts` alias) can't be loaded.
- `artifacts.redirects` in `bicepconfig.json` replaces artifact references and the files that load functions read with local files, for local development. A key matches references written the same way, such as `"br/public:avm/res/storage/storage-account:{tag}"` or `"company::{...path}:{tag}"`. An `oci:`, `br:` or `ts:` key also matches every other spelling of the same artifact through its canonical identity (`oci:<registry>/<repository>:<tag>` or `@<digest>`, with the registry in lowercase; `ts:<subscriptionId>/<resourceGroup>/<name>:<version>` in lowercase), including `br/public:`, `br/<alias>:` and `<alias>::` references; a `br:` key is the same as its `oci:` form. `{name}` captures one segment and `{...name}` several. A value is a file path starting with `./` or `../`, relative to the configuration file that declares it, which can use the captures. For example, `"avm::res/storage/storage-account:{tag}": "./modules/storage.bicep"` or `"oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}": "./avm/res/{path}/main.bicep"`. Keys matching the spelling as written win over canonical keys, then exact keys over capture keys, then the capture key with the most literal characters; equally specific matches are an error. A key written as `br/<alias>:` wins over a `moduleAliasesMock` entry for the same alias, so to migrate from the mock, add a redirect such as `"br/company:{...path}:{tag}": "./modules/{path}.bicep"` and delete the mock entry. For load functions, keys only match a local spelling (a relative path, `file:` path or file alias) as written; a registry reference or an OCI or Template Spec alias is always an error. `loadDirectoryFileInfo` can't be redirected, because a redirect target must be a file; a key that matches its argument is an error. Every redirect is reported by the `artifact-redirect` linter rule (`Warning` by default; set it to `Error` to prohibit redirects), on each redirected reference, so `#disable-next-line artifact-redirect` suppresses one reference. The message shows the reference as written and the key that matched it. Publish targets are never redirected, and `bicep publish` fails if any of the module's dependencies were. To publish from a folder whose configuration has redirects, keep the shared settings in a base configuration without redirects, have `bicepconfig.json` extend it and add the redirects, and publish with `--config <base>`; a configuration can't remove redirects it inherits. A malformed redirect key is reported once per file as an error; the other redirects still apply.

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

Lets Bicep use the conditions you've already checked to understand the values inside them. For example, after checking `x != null`, Bicep knows that `x` isn't null, so you don't need a `!` non-null assertion or `any()` to avoid warnings. This only affects type checking and editor features; your compiled templates don't change. Disabled by default.

Bicep applies a condition:

- inside a conditional resource or module: `resource r '...' = if (condition) { ... }`
- in the branches of a ternary: `condition ? whenTrue : whenFalse`
- on the right-hand side of `&&` and `||`, for example `x != null && length(x) > 0`

Conditions can be combined with `&&`, `||`, `!`, and parentheses. They work with parameters, variables, function and lambda parameters, loop variables, resource properties, module outputs, and the properties of any of these (such as `config.network.subnetId`).

#### Null checks

After `x != null` or `!empty(x)`, Bicep treats `x` as non-null:

```bicep
param vnet { name: string, resourceGroupName: string }?

resource vnetResource 'Microsoft.Network/virtualNetworks@2024-01-01' existing = if (vnet != null) {
  name: vnet.name
  scope: resourceGroup(vnet.resourceGroupName)
}

param config { value: { name: string }? }?
output name string = config.?value != null ? config.value.name : ''
```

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

The opposite checks work too: in `x == null ? ... : x`, `x` is non-null in the second branch. However, `empty(x)` doesn't mean that `x` is null, because empty strings, arrays, and objects aren't null.

#### Conditional resources and modules

Accessing a conditional resource or module normally raises [BCP318](https://aka.ms/bicep/core-diagnostics#BCP318), because it might not be deployed. If you check the same condition first, the warning goes away:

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

// No warning: bastionPip is deployed whenever this branch is used.
output bastionPublicIp string = network.enableBastion ? bastionPip.properties.ipAddress : ''
```

Your check doesn't have to be written identically. For example, `mode == 'prod'` matches `'prod' == mode`, and `enabled && other` covers a resource whose condition is just `enabled`. For a nested resource, its parent's condition must be checked as well.

This doesn't apply to `@nullIfNotFound()` resources, or to items in a conditional resource or module loop. For a nullable `bool?`, `enabled != false` doesn't imply `enabled == true`, because `enabled` could be null.

#### Literal unions

Comparing a value with `==` or `!=` narrows a literal union in both branches:

```bicep
type productionSku = 'Premium_LRS' | 'Premium_ZRS'

param environment 'dev' | 'test' | 'prod'
param sku 'Standard_LRS' | 'Premium_LRS' | 'Premium_ZRS'

func premiumReplication(sku productionSku) string => sku == 'Premium_ZRS' ? 'zone-redundant' : 'locally-redundant'

// sku is 'Premium_LRS' | 'Premium_ZRS' here.
output replication string = sku != 'Standard_LRS' ? premiumReplication(sku) : 'standard'

resource monitoring 'Microsoft.Insights/actionGroups@2023-01-01' existing = if (environment == 'prod') {
  name: 'prod-oncall'
}

// Ruling out 'dev' and 'test' means environment is 'prod', so monitoring is deployed.
output alertGroup string = environment != 'dev' && environment != 'test' ? monitoring.properties.groupShortName : ''
```

#### Tagged unions

Checking the discriminator of a [tagged union](https://learn.microsoft.com/azure/azure-resource-manager/bicep/data-types#tagged-union-data-type) lets you use the properties of the matching type:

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

#### Editor support

Hover shows the narrowed type of a checked value, such as `int` instead of `int | null`. Property completions also follow your checks, so after `ingress.kind == 'public'`, completions for `ingress.` include `customDomain`.

#### Removing redundant null handling

The [`no-redundant-null-checks`](https://aka.ms/bicep/linter-diagnostics#no-redundant-null-checks) linter rule flags `!`, `.?`, `??`, and `== null` / `!= null` checks that are no longer needed because Bicep already knows the value isn't null. Each one has a quick fix:

```bicep
param value string?

// Warning: `!` is redundant, because `value` has already been checked.
output upper string = value != null ? toUpper(value!) : ''
```

The rule only runs when this feature is enabled.

#### Limitations

These checks aren't recognized yet, so you'll still see the usual warnings:

- Checks don't carry over through variables. Checking `x` doesn't affect `var alias = x`, and `var hasValue = x != null` can't be used as a check.
- Checks on nested resource references (`parent::child`), on items in a resource or module loop, or through indexes such as `items[0]` or `config[key]`.
- Case-insensitive comparisons (`=~`, `!~`) don't narrow values.
- Functions other than `empty()`, such as `contains()` or `length()`.
- A check repeated in every part of an `||`, such as `(x != null && a) || (x != null && b)`.
- Checking a resource's `kind` doesn't make kind-specific resource properties available.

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
