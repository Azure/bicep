# Bicep best-practices
This list of best-practices builds on top of information available at https://learn.microsoft.com/azure/azure-resource-manager/bicep. It provides a more opinionated and up-to-date set of rules for generating high-quality Bicep code. You should aim to follow these rules whenever generating or modifying Bicep code.

## Rules
### General
1. For new modules, omit `name` unless an explicit deployment name is needed. Preserve existing explicit names unless changing deployment identity is intentional.
1. For new interfaces, consider user-defined object types for values that form a coherent contract. Preserve existing parameter and output contracts unless an interface change is requested, and update consumers when making one.
1. If generating parameters, default to generating Bicep parameters files (`*.bicepparam`), instead of ARM parameters files (`*.json`).
1. Follow the repository's supported Bicep version and existing configuration. Do not enable experimental features or upgrade API or module versions merely to silence diagnostics.
1. Compile or lint changed entrypoints and affected parameter files using the project's tooling. Report checks that could not be completed. Successful compilation does not guarantee successful Azure deployment.

### Resources
1. Do not add references from child resources to parent resources by using `/` characters in the child resource `name` property. Instead, use the `parent` property with a symbolic reference to the parent resource.
1. If you are generating a child resource type, sometimes this may require you to add an `existing` resource for the parent if the parent is not already present in the file.
1. For property type (`BCP036`) or unknown-property (`BCP037`) diagnostics, inspect the reported object type and the relevant declaration or resource schema. `BCP081` means Bicep lacks type definitions for that resource and API version; it does not by itself establish that Azure rejects it. Verify the intended API before changing versions or properties.
1. When resource properties or module inputs are uncertain, inspect the exact version's schema, source, or documentation rather than guessing. Preserve pinned versions unless an upgrade is intended.
1. Avoid using multiple `resourceId()` functions and `reference()` function where possible. Instead use symbolic names to refer to ids or properties, creating `existing` resources if needed. For example, write `foo.id` or `foo.properties.id`, instead of `resourceId('...')` or `reference('...').id`.

### Types
1. Avoid using open types such as `array` or `object` when referencing types where possible (e.g. in `output` or `param` statements). Instead, use User-defined types to define a more precise type.
1. Use typed variables instead of untyped variables when exporting values with the `@export()` decorator. For example, use `var foo string = 'blah'` instead of `var foo = bar`.
1. When using User-defined types, aim to avoid repetition, and comment properties with `@description()` where the context is unclear.
1. Use resource-derived types (`resourceInput<'type@version'>` and `resourceOutput<'type@version'>`) when the interface intentionally mirrors a resource schema. Prefer a focused user-defined type when the module exposes a smaller, stable abstraction.

### Security
1. Do not hardcode secrets in templates or parameter files. Use `@secure()` on supported sensitive parameter and output types, and avoid exposing secrets through ordinary outputs, logs, or generated artifacts. A secure decorator does not make a committed secret safe.

### Syntax
1. Use safe dereferencing (`.?`) when absence is expected. Add a `??` fallback only when that fallback is intended behavior. If a value is required, address its optionality or validation rather than inventing a default. Preserve existing null-handling semantics when refactoring: `a.?b ?? c` and `a != null ? a.b : c` differ when `a` exists but `a.b` is null.

### Extensions
1. Extensions can be referenced directly in an `extension` statement or through an alias configured in `bicepconfig.json`. Reuse the project's existing convention. When using an alias (e.g., `extension microsoftGraphV1_0`), ensure its configuration maps to the intended extension reference. Add or merge configuration without overwriting existing settings. For example, for Microsoft Graph v1.0:
   ```json
   {
     "extensions": {
       "microsoftGraphV1_0": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:1.0.0"
     }
   }
   ```
1. The `list_well_known_extensions` MCP tool can help discover supported well-known extensions and their versions. Its catalog is not exhaustive, and the MCP extension schema tools currently accept only supported well-known extension references.

### Formatting
1. Only include comments if they provide additional context. Use simple single line comments for smaller blocks of text, e.g. `// this is a comment`, and avoid adding unnecessary demarcation - e.g. `// ====`.

## Glossary
* Child resource: an Azure resource type with type name consisting of more than 1 `/` characters. For example, `Microsoft.Network/virtualNetworks/subnets` is a child resource. `Microsoft.Network/virtualNetworks` is not.
