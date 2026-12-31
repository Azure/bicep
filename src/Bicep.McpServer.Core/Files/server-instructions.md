# Bicep MCP server instructions

This MCP server provides tools for authoring accurate, up-to-date Bicep files.
Because the Bicep language is constantly evolving, check the [Bicep documentation](https://learn.microsoft.com/azure/azure-resource-manager/bicep) when up-to-date information is needed.
Consider calling `get_bicep_best_practices` when authoring Bicep code where there are no pre-existing authoring conventions.

## Using MCP tools

- Prefer these MCP tools over running `bicep` or `az bicep` in a terminal, falling back to the CLI only when a repo pins a specific version or requires commands not exposed here.
- After editing Bicep files, validate with `build_bicep` or `build_bicepparam` (using `excludeOutput: true` when only checking diagnostics), and format with `format_bicep_file` when appropriate.
- When the result of a non-trivial expression matters (e.g. generated names and their length limits, CIDR calculations, array or object transformations), verify it with `evaluate_bicep_console` instead of predicting it.

## Reporting issues or missing functionality

If a bug or missing capability in Bicep (language, tooling, MCP server, or docs) materially complicates or blocks a task:

- Complete the user's task first.
- Verify the issue is real or the capability doesn't already exist; skip speculative or minor suggestions.
- Briefly note the issue or gap, any workaround, and the impact, then suggest filing a [Bicep issue](https://github.com/Azure/bicep/issues/new) (and offer to draft it).
- Never submit an issue without explicit user approval, and omit sensitive or customer-specific details.
