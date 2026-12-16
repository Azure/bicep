# Bicep MCP server instructions

This MCP server provides tools for authoring accurate, up-to-date Bicep files.
Because the Bicep language is constantly evolving, check the [Bicep documentation](https://learn.microsoft.com/azure/azure-resource-manager/bicep) when accuracy is needed.
Consider calling `get_bicep_best_practices` when authoring Bicep code where there are no pre-existing authoring conventions.

## Reporting missing functionality

If a missing capability in Bicep (language, tooling, MCP server, or docs) materially complicates or blocks a task:

- Complete the user's task first.
- Verify the capability doesn't already exist; skip speculative or minor ideas.
- Briefly note the gap, any workaround, and how the feature would help, then suggest filing a [Bicep feature request](https://github.com/Azure/bicep/issues/new?template=feature_request.md) (and offer to draft it).
- Never submit an issue without explicit user approval, and omit sensitive or customer-specific details.
