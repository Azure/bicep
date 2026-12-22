# Artifact Aliases and Redirects (Experimental!)

> [!NOTE]
> This feature is currently experimental while we collect feedback. It implements [REP 0022: artifact aliases and redirects](https://github.com/Azure/bicep/issues/19883).

## What is it?

Enabling the `artifactAliasesAndRedirects` experimental feature adds a unified artifact reference model for modules, extensions, and data files:

- **`oci:`** as the preferred scheme for OCI registries (modules and extensions)
- **`file:`** for explicit local module, extension, and data-file references
- **`<alias>::`** typed aliases configured under `artifacts.aliases` (`oci`, `ts`, and `file`), plus predefined `mar::` and `avm::` aliases
- **Data-file and directory loading** with `file:` and file aliases in `loadTextContent`, `loadJsonContent`, `loadYamlContent`, `loadFileAsBase64`, and `loadDirectoryFileInfo`
- **`artifacts.redirects`** to replace artifact references and data-file loads with local files during development, disclosed by the **`artifact-redirect`** linter rule

Existing `br:`, `br/public:`, `br/<alias>:`, `ts/<alias>:`, `moduleAliases`, and `moduleAliasesMock` continue to work without modification or migration warnings.

## How to enable it?

Add the feature flag to your `bicepconfig.json`:

```json
{
  "experimentalFeaturesEnabled": {
    "artifactAliasesAndRedirects": true
  }
}
```

## Example scenario

The examples in this document follow a platform team that publishes Bicep modules to `contoso.azurecr.io`, and an application team that consumes them. The two teams work in separate repositories, cloned side by side:

```text
src/
├── bicep-modules/                       # Platform team: modules published to contoso.azurecr.io/bicep/modules/<name>
│   ├── bicepconfig.base.json            # Aliases and linter settings; used by CI and publishing
│   ├── bicepconfig.json                 # Extends the base; holds redirects for local development
│   ├── shared/
│   │   ├── naming.bicep                 # Naming helpers, imported by modules (not published separately)
│   │   └── default-tags.json
│   └── modules/
│       ├── key-vault/
│       │   ├── main.bicep
│       │   └── tests/
│       │       └── main.test.bicep
│       └── storage-account/
│           ├── main.bicep               # Uses company::key-vault
│           └── tests/
│               ├── defaults/
│               │   └── main.test.bicep
│               └── customer-managed-key/
│                   └── main.test.bicep
└── payments-infra/                      # Application team: consumes published modules
    ├── bicepconfig.json
    ├── config/
    │   └── app-settings.json
    └── infra/
        └── main.bicep                   # Uses company::storage-account:1.4.0
```

The platform team's modules reference each other through the registry, so each module pins the versions it was tested against. Redirects let module authors test unpublished changes across modules and in consumer repositories, without editing any `.bicep` file or publishing prerelease versions. See [Testing modules before publishing](#testing-modules-before-publishing).

## Artifact schemes

### `oci:`

`oci:` is the preferred scheme for OCI registries (MCR, ACR, GHCR, or private OCI registries) and is equivalent to `br:`:

```bicep
// payments-infra/infra/main.bicep
module storage 'oci:contoso.azurecr.io/bicep/modules/storage-account:1.4.0' = {
  name: 'storage'
  params: {
    workload: 'payments'
    env: 'prod'
  }
}

extension 'oci:contoso.azurecr.io/bicep/extensions/contoso:1.0.0' as contoso
```

### `file:`

`file:` explicitly references a local module or extension file relative to the Bicep file containing the reference. Absolute paths are rejected.

```bicep
// bicep-modules/modules/storage-account/tests/defaults/main.test.bicep
module sut 'file:../../main.bicep' = {
  name: 'sut'
  params: {
    workload: 'test'
    env: 'ci'
  }
}
```

- Module references must point to a Bicep file (`.bicep`, `.bicepparam`) or an ARM template (`.json`, `.jsonc`, `.arm`).
- Extension references do not require a specific filename extension (`.tgz` is conventional); Bicep validates the package contents.
- In the `extensions` section of `bicepconfig.json`, `file:` paths are resolved relative to the configuration file that declares them.

## Artifact aliases (`artifacts.aliases`)

Define reusable aliases under `artifacts.aliases` and reference them with `<alias>::`. The platform team keeps its aliases in `bicep-modules/bicepconfig.base.json`:

```json
{
  "experimentalFeaturesEnabled": {
    "artifactAliasesAndRedirects": true
  },
  "artifacts": {
    "aliases": {
      "company": {
        "type": "oci",
        "registry": "contoso.azurecr.io",
        "repositoryPrefix": "bicep/modules"
      },
      "specs": {
        "type": "ts",
        "subscriptionId": "00000000-0000-0000-0000-000000000000",
        "resourceGroup": "platform-template-specs"
      },
      "shared": {
        "type": "file",
        "path": "./shared"
      }
    }
  },
  "analyzers": {
    "core": {
      "rules": {
        "artifact-redirect": {
          "level": "error"
        }
      }
    }
  }
}
```

Modules use short references that don't depend on folder depth:

```bicep
// bicep-modules/modules/storage-account/main.bicep

// Resolves to bicep-modules/shared/naming.bicep from any folder
import { resourceName } from 'shared::naming.bicep'

param workload string
param env string
param location string = resourceGroup().location

// Expands to oci:contoso.azurecr.io/bicep/modules/key-vault:2.1.0
module vault 'company::key-vault:2.1.0' = {
  name: 'vault'
  params: {
    name: resourceName(workload, env, 'kv')
  }
}

// Expands to ts:00000000-0000-0000-0000-000000000000/platform-template-specs/diagnostic-settings:v2
module diagnostics 'specs::diagnostic-settings:v2' = {
  name: 'diagnostics'
}
```

An `oci` alias whose `repositoryPrefix` is a complete repository can be followed directly by a tag or digest. With `"key-vault": { "type": "oci", "registry": "contoso.azurecr.io", "repositoryPrefix": "bicep/modules/key-vault" }`, `key-vault:::2.1.0` is the same as `company::key-vault:2.1.0`.

### Predefined `mar` and `avm` aliases

Two OCI aliases are built in:

- `mar::` -> `mcr.microsoft.com/bicep`
- `avm::` -> `mcr.microsoft.com/bicep/avm`

```bicep
module privateEndpoint 'avm::res/network/private-endpoint:0.11.0' = {
  name: 'privateEndpoint'
  params: {
    name: 'pe-payments'
    subnetResourceId: subnetId
  }
}
```

You can override `mar` or `avm` in `artifacts.aliases` (for example, to point to a private mirror), as long as the override keeps `"type": "oci"`.

### Alias rules

- Alias names contain ASCII letters, digits, hyphens, or underscores and are matched case-sensitively. Scheme names (`br`, `oci`, `ts`, `file`, `br-mock`) are reserved in any casing.
- `file` alias paths must be relative and resolve against the `bicepconfig.json` that declares the alias (including base configurations referenced via `extends`).
- `artifacts.aliases` is completely independent of legacy `moduleAliases`: `<alias>::` only reads `artifacts.aliases` (plus `mar`/`avm`), while `br/<alias>:` and `ts/<alias>:` only read `moduleAliases`.
- Scheme-qualified forms other than legacy `br/<alias>:` and `ts/<alias>:` (such as `oci/company:`) are not supported.
- Invalid alias definitions do not fail configuration loading; they are reported on references that use the alias.

## Data-file and directory loading

`loadTextContent`, `loadJsonContent`, `loadYamlContent`, `loadFileAsBase64`, and `loadDirectoryFileInfo` accept `file:` paths and `file` aliases alongside ordinary relative paths:

```bicep
// bicep-modules/modules/storage-account/main.bicep
var defaultTags = loadJsonContent('shared::default-tags.json')
var helpers = loadDirectoryFileInfo('shared::', '*.bicep') // lists bicep-modules/shared/*.bicep
```

Data files are always local. Passing a registry reference (`oci:`, `br:`, `ts:`, or an `oci`/`ts` alias) to any load function is an error (`BCP466`).

## Testing modules before publishing

`artifacts.redirects` maps artifact references to local files. The steps below show how the platform team uses redirects while changing `key-vault` and `storage-account` together, how they try the change in `payments-infra`, and how they publish it.

### Set up the configuration files

The platform team splits its configuration in two:

- `bicepconfig.base.json` (shown [above](#artifact-aliases-artifactsaliases)) has the aliases and sets `artifact-redirect` to `error`. It never has redirects. CI and release pipelines pass it with `--config`, so they always build what will be published, with dependencies restored from the registry.
- `bicepconfig.json` extends the base, lowers `artifact-redirect` to `info`, and holds the redirects for work in progress. The editor and plain CLI commands pick it up automatically.

```json
{
  "extends": "./bicepconfig.base.json",
  "artifacts": {
    "redirects": {}
  },
  "analyzers": {
    "core": {
      "rules": {
        "artifact-redirect": {
          "level": "info"
        }
      }
    }
  }
}
```

The CI pipeline validates and publishes with the base configuration:

```sh
bicep lint ./modules/storage-account/tests/defaults/main.test.bicep --config ./bicepconfig.base.json
bicep publish ./modules/storage-account/main.bicep --target company::storage-account:1.5.0 --config ./bicepconfig.base.json
```

A child configuration can't remove redirects it inherits through `extends`, which is why the redirects live in the child and not in the base.

### Test a change that spans modules

The author adds a `softDeleteRetentionInDays` parameter to `key-vault` for its next version, `2.2.0`, and wants `storage-account` to use it. First, they bump the pin in `storage-account` to the version that will be published:

```bicep
// bicep-modules/modules/storage-account/main.bicep
module vault 'company::key-vault:2.2.0' = {
  name: 'vault'
  params: {
    name: resourceName(workload, env, 'kv')
    softDeleteRetentionInDays: 30
  }
}
```

`key-vault:2.2.0` doesn't exist in the registry yet, so they redirect that exact version to its source in `bicepconfig.json`:

```json
"redirects": {
  "oci:contoso.azurecr.io/bicep/modules/key-vault:2.2.0": "./modules/key-vault/main.bicep"
}
```

Now the tests compile against the local `key-vault`, including type checking of the new parameter:

```sh
bicep build ./modules/storage-account/tests/customer-managed-key/main.test.bicep
```

```text
.../modules/storage-account/main.bicep(...) : Info artifact-redirect: "company::key-vault:2.2.0" was redirected to the local file "../key-vault/main.bicep" by "oci:contoso.azurecr.io/bicep/modules/key-vault:2.2.0" in "../../bicepconfig.json".
```

A few things to note:

- The key names the canonical `oci:` form, so it also matches `br:contoso.azurecr.io/bicep/modules/key-vault:2.2.0` and any alias that expands to the same artifact. See [Keys and captures](#keys-and-captures).
- The key names the exact version. Other modules that still pin `key-vault:2.1.0` keep using the published version, and the redirect has no effect until the pin is bumped. This way the test also checks the version you are about to publish.
- The diagnostic is reported in `storage-account/main.bicep`, not in the test file. A reference is redirected by the configuration that applies to the file containing the reference, so redirects for a module's dependencies must be in a configuration that covers the module, not in a `bicepconfig.json` inside `tests/`.

### Link every module in the repository

To always test modules against the latest source of the modules they use, redirect every version of every module under the repository prefix:

```json
"redirects": {
  "oci:contoso.azurecr.io/bicep/modules/{name}:{tag}": "./modules/{name}/main.bicep"
}
```

`{name}` and `{tag}` capture parts of the reference; `{tag}` is captured but unused, so every version resolves to the source. This is convenient, but it has two drawbacks:

- Every module under `contoso.azurecr.io/bicep/modules` must have its source in `modules/<name>/main.bicep`. A module that lives elsewhere fails with `BCP472` (the redirect target doesn't exist).
- The pinned version no longer affects local builds. If you forget to bump a pin, local tests pass against the new source, but the module is published against the old version. Always validate with `--config ./bicepconfig.base.json` before publishing.

### Try the change in a consumer repository

Before releasing `storage-account:1.5.0`, the author wants to check that it doesn't break `payments-infra`, which pins `1.4.0`. In their local clone of `payments-infra`, they add a redirect to `payments-infra/bicepconfig.json` that points to the module source in the `bicep-modules` clone next to it:

```json
{
  "experimentalFeaturesEnabled": {
    "artifactAliasesAndRedirects": true
  },
  "artifacts": {
    "aliases": {
      "company": {
        "type": "oci",
        "registry": "contoso.azurecr.io",
        "repositoryPrefix": "bicep/modules"
      }
    },
    "redirects": {
      "oci:contoso.azurecr.io/bicep/modules/storage-account:{tag}": "../bicep-modules/modules/storage-account/main.bicep"
    }
  }
}
```

```bicep
// payments-infra/infra/main.bicep
module storage 'company::storage-account:1.4.0' = {
  name: 'storage'
  params: {
    workload: 'payments'
    env: 'prod'
  }
}
```

```sh
bicep build ./infra/main.bicep
```

```text
.../payments-infra/infra/main.bicep(...) : Warning artifact-redirect: "company::storage-account:1.4.0" was redirected to the local file "../../bicep-modules/modules/storage-account/main.bicep" by "oci:contoso.azurecr.io/bicep/modules/storage-account:{tag}" in "../bicepconfig.json".
.../bicep-modules/modules/storage-account/main.bicep(...) : Info artifact-redirect: "company::key-vault:2.2.0" was redirected to the local file "../key-vault/main.bicep" by "oci:contoso.azurecr.io/bicep/modules/key-vault:2.2.0" in "../../bicepconfig.json".
```

- `infra/main.bicep` is unchanged. The `{tag}` capture matches whatever version the consumer pins, and the canonical key matches however the consumer spells the reference (`company::`, `br:`, or `br/<alias>:`).
- The redirected `storage-account` keeps using the `bicep-modules` configuration for its own references, so `key-vault:2.2.0` is also redirected to its local source. Each file is always resolved with the configuration that applies to it.
- The redirect is reported as a warning in `payments-infra`, which uses the default `artifact-redirect` level. Remove it before committing; a CI pipeline that sets `artifact-redirect` to `error` will reject it.

The same approach works for a fix to a module you don't own. For example, to test a fix to an Azure Verified Module in a local clone of [bicep-registry-modules](https://github.com/Azure/bicep-registry-modules) before it's released:

```json
"redirects": {
  "oci:mcr.microsoft.com/bicep/avm/res/network/private-endpoint:0.11.0": "../bicep-registry-modules/avm/res/network/private-endpoint/main.bicep"
}
```

The canonical key matches `avm::res/network/private-endpoint:0.11.0`, `br/public:avm/res/network/private-endpoint:0.11.0`, and `br:mcr.microsoft.com/bicep/avm/res/network/private-endpoint:0.11.0` alike. A key such as `avm::res/network/private-endpoint:0.11.0` would only match references spelled the same way.

### Publish in dependency order

Publish targets are never redirected, and `bicep publish` fails if any of the module's dependencies were redirected, even when `artifact-redirect` is set to `off`. Publishing `storage-account` with the development configuration fails:

```text
Cannot publish ".../bicep-modules/modules/storage-account/main.bicep" because "artifacts.redirects" replaced 1 reference(s) with local files:
  .../bicep-modules/modules/storage-account/main.bicep: "company::key-vault:2.2.0" -> ".../bicep-modules/modules/key-vault/main.bicep" ("oci:contoso.azurecr.io/bicep/modules/key-vault:2.2.0" in ".../bicep-modules/bicepconfig.json")
Remove the redirects, or use "--config" to publish with a configuration that doesn't declare any.
```

Publish with the base configuration, dependencies first:

```sh
bicep publish ./modules/key-vault/main.bicep --target company::key-vault:2.2.0 --config ./bicepconfig.base.json
bicep publish ./modules/storage-account/main.bicep --target company::storage-account:1.5.0 --config ./bicepconfig.base.json
```

With the base configuration, `storage-account` restores `key-vault:2.2.0` from the registry, so it can only be published once `key-vault:2.2.0` is. After both are published, delete the `key-vault:2.2.0` redirect from `bicepconfig.json`.

## Redirect reference

### Keys and captures

- Keys are templates, not regular expressions or globs (`*`, `?`, and `[` are not allowed):
  - `{name}` captures one segment (does not cross `/`, `:`, `::`, or `@`).
  - `{...name}` captures one or more `/`-separated segments (at most one multi-segment capture per key; does not cross `:`, `::`, or `@`).
- Targets substitute captures with `{name}` (without `...`), can repeat or omit captures, and may only reference captures declared in the key.
- Targets must start with `./` or `../`, resolve relative to the `bicepconfig.json` that declares the redirect, and point to an existing local file (not a directory). A target can be outside the folder of the configuration file, for example in a repository cloned next to it.
- Any capture substituted into a target must not contain `.` or `..` path segments.
- Keys can use any reference spelling, including legacy `br:`, `br/public:`, `br/<alias>:`, and `ts/<alias>:`.
  - `oci:`, `br:`, and `ts:` keys also match every other spelling of the same artifact via its canonical identity (`oci:<registry>/<repository>:<tag>` or `@<digest>` with lowercase registry; `ts:<subscriptionId>/<resourceGroup>/<name>:<version>` in lowercase).
  - A `br:` key is normalized to its `oci:` form, so declaring both `br:` and `oci:` keys for the same artifact is ambiguous (`BCP471`).
  - Local files have no canonical identity, so `file:` and file-alias references (including data-file loads) are matched only as written. For named and implicit extensions, this means the path in `extensions`, not a path relative to the consuming Bicep file.
- A reference is matched against the redirects of the configuration that applies to the file containing the reference.
- Redirects also apply to extensions, for example `"oci:contoso.azurecr.io/bicep/extensions/contoso:{tag}": "./extensions/contoso.tgz"`.
- Redirects apply to files read by load functions, for example `"config::app-settings.json": "./config/app-settings.local.json"`. `loadDirectoryFileInfo` is never redirected because a redirect target must be a file; a key matching its argument reports an error (`BCP473`).
- A malformed key (or a non-object `redirects` section) is reported once per file as an error (`BCP470`/`BCP463`), while remaining valid redirects continue to apply. Invalid targets are reported only when their key is selected.

### Matching precedence

For modules and extensions, redirects are evaluated in this order:

1. Exact match on the reference as written. Fully qualified `ts:` references are lowercased for both exact and capture matches because Template Spec identifiers are case-insensitive.
2. Capture match on the reference as written (most literal characters wins; a tie reports `BCP471`).
3. Legacy `moduleAliasesMock.br` entry (for `br/<alias>:` references; no redirect is applied after a mock match).
4. Exact match on the canonical identity (`oci:` or `ts:`).
5. Capture match on the canonical identity (most literal characters wins; a tie reports `BCP471`).
6. No redirect.

A redirect is applied at most once per reference. Redirected local content bypasses the remote artifact cache.

### Migrating from `moduleAliasesMock`

Because a key matching the reference as written runs before `moduleAliasesMock`, you can migrate incrementally by adding a `br/<alias>:` redirect key (which wins over the mock) and then removing the mock entry:

```json
{
  "artifacts": {
    "redirects": {
      "br/company:{...path}:{tag}": "./modules/{path}.bicep",
      "br/company:{...path}@{algorithm}:{digest}": "./modules/{path}.bicep"
    }
  }
}
```

### Disclosure (`artifact-redirect` linter rule)

Every applied redirect is reported by the `artifact-redirect` linter rule on each redirected reference, showing the reference as written, the local file it was redirected to, the matching key, and the configuration file that declares it.

- The default level is `warning`. Set it to `error` to prohibit redirects (for example, in a base configuration used by CI), or to `info` or `off` to reduce noise during development:

  ```json
  {
    "analyzers": {
      "core": {
        "rules": {
          "artifact-redirect": {
            "level": "error"
          }
        }
      }
    }
  }
  ```

- Use `#disable-next-line artifact-redirect` to suppress a single reference.
- Legacy `moduleAliasesMock` hits do not emit `artifact-redirect`.

### Publishing

Publish targets (`bicep publish`, `bicep publish-extension`) are never redirected. `bicep publish` fails if any dependency of the module was redirected, even when `artifact-redirect` is set to `off`, so local overrides can't reach a registry. See [Publish in dependency order](#publish-in-dependency-order).

## Raising bugs or feature requests

Please raise bug reports or feature requests under [Bicep Issues](https://github.com/Azure/bicep/issues) as usual.
