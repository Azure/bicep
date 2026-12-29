// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.ComponentModel;
using System.Text.Json;
using Azure.Deployments.Core.Entities;
using Bicep.Core;
using Bicep.Core.Extensions;
using Bicep.Core.Utils.Snapshots;
using Bicep.IO.Abstraction;
using ModelContextProtocol.Server;

namespace Bicep.McpServer.Core;

[McpServerToolType]
public sealed class BicepDeploymentTools(
    BicepCompiler compiler)
{
    public record SnapshotResult(
        [Description("The predicted resources in the deployment snapshot")]
        ImmutableArray<JsonElement> PredictedResources,
        [Description("The diagnostics produced during snapshot generation")]
        ImmutableArray<string> Diagnostics,
        [Description("The predicted outputs in the deployment snapshot")]
        ImmutableDictionary<string, JsonElement> Outputs);

    public record SnapshotParameterFileScenario(
        [Description("Suggested file name for the generated .bicepparam file (e.g., 'minimal.bicepparam')")]
        string FileName,
        [Description("Human-readable description of the scenario covered by this parameters file")]
        string Description,
        [Description("The generated Bicep parameters file (.bicepparam) content")]
        string Content);

    public record GenerateSnapshotParameterFilesResult(
        [Description("The generated .bicepparam test scenario files")]
        ImmutableArray<SnapshotParameterFileScenario> Files,
        [Description("Warnings about parameters or module diagnostics that could not be fully synthesized")]
        ImmutableArray<string> Warnings);

    [McpServerTool(Title = "Generate snapshot parameter files", Destructive = false, Idempotent = true, OpenWorld = true, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Analyzes a Bicep module's parameter schema (including user-defined types, resource-derived types, nested objects, typed dictionaries, arrays, tuples, discriminated and undiscriminated unions, and constraints) and generates multiple Bicep parameters file (.bicepparam) scenarios with synthetic mock values for local snapshot testing.

    Use this tool to:
    - Scaffold baseline .bicepparam test files for a Bicep module to use with get_deployment_snapshot or `bicep snapshot`
    - Exercise optional parameters, discriminated and union branches, boolean toggles, and allowed/literal union values
    - Catch regressions across module parameter schemas without deploying to Azure

    The file path must be absolute and must point to a .bicep module or a .bicepparam file with a resolvable 'using' target.
    This tool returns the suggested file names, descriptions, and formatted .bicepparam contents without writing files to disk.
    Generated values are synthetic mock data intended strictly for local snapshot testing and should not be deployed as-is (especially for @secure() parameters).
    """)]
    public async Task<GenerateSnapshotParameterFilesResult> GenerateSnapshotParameterFiles(
        [Description("The absolute path to the .bicep or .bicepparam file")] string filePath,
        [Description("Optional path for the 'using' statement in generated .bicepparam files. Defaults to './<fileName>' for .bicep files or the existing 'using' declaration for .bicepparam files.")] string? usingPath = null,
        [Description("Maximum number of scenario files to generate (1-64). Default: 16")] int maxScenarios = SnapshotParamsFileGenerator.DefaultMaxScenarios,
        CancellationToken cancellationToken = default)
    {
        var fileUri = IOUri.FromFilePath(filePath);
        if (!fileUri.HasBicepExtension() && !fileUri.HasBicepParamExtension())
        {
            throw new ArgumentException("The specified file must have a .bicep or .bicepparam extension.", nameof(filePath));
        }

        var compilation = await compiler.CreateCompilation(fileUri);
        var semanticModel = compilation.GetEntrypointSemanticModel();

        return SnapshotParamsFileGenerator.Generate(semanticModel, usingPath, maxScenarios, cancellationToken);
    }

    [McpServerTool(Title = "Get deployment snapshot", Destructive = false, Idempotent = true, OpenWorld = true, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Creates a deployment snapshot from a Bicep parameters file (.bicepparam) by compiling it and pre-expanding the resulting ARM template.
    The snapshot contains the predicted resources (as they would appear in a deployment), predicted outputs, and any diagnostics produced during preflight.

    Use this tool to:
    - Preview what resources a deployment would create without running a deployment
    - Validate that parameters resolve as expected
    - Troubleshoot why a deployment would produce unexpected resource IDs, names, or locations
    - Inspect preflight diagnostics produced by template expansion

    This tool can also provide regression evidence when comparing two Bicep implementations:
    - Generate a snapshot for each version (using the same parameter values and metadata)
    - Compare the resulting predicted resources, outputs, and diagnostics to identify differences for those inputs

    This is especially useful for automated refactoring, where text-level diffs are noisy but the intended deployment result should remain unchanged.
    Inspect diagnostics and unresolved expressions as well. Matching snapshots do not guarantee equivalent behavior for other inputs or successful deployment to Azure.

    The file path must be absolute and must point to a .bicepparam file.
    The optional tenant/subscription/resource group/location/deployment name values are used as deployment metadata during snapshot generation.
    If a value is omitted, the snapshot may contain unresolved placeholder expressions for the corresponding metadata.
    """)]
    public async Task<SnapshotResult> GetDeploymentSnapshot(
        [Description("The absolute path to the .bicepparam file")] string filePath,
        [Description("Optional Azure tenant ID to use as deployment metadata")] string? tenantId = null,
        [Description("Optional Azure management group ID to use as deployment metadata")] string? managementGroupId = null,
        [Description("Optional Azure subscription ID to use as deployment metadata")] string? subscriptionId = null,
        [Description("Optional Azure resource group name to use as deployment metadata")] string? resourceGroup = null,
        [Description("Optional Azure location to use as deployment metadata")] string? location = null,
        [Description("Optional deployment name to use as deployment metadata")] string? deploymentName = null,
        CancellationToken cancellationToken = default)
    {
        var fileUri = IOUri.FromFilePath(filePath);
        if (!fileUri.HasBicepParamExtension())
        {
            throw new ArgumentException("The specified file must have a .bicepparam extension.", nameof(filePath));
        }

        var compilation = await compiler.CreateCompilation(fileUri);

        if (compilation.Emitter.Parameters() is not { } result ||
            result.Template?.Template is not { } templateContent ||
            result.Parameters is not { } parametersContent)
        {
            throw new InvalidOperationException("The parameters file could not be compiled.");
        }

        var snapshot = await SnapshotHelper.GetSnapshot(
            targetScope: compilation.GetEntrypointSemanticModel().TargetScope,
            templateContent: templateContent,
            parametersContent: parametersContent,
            tenantId: tenantId,
            managementGroupId: managementGroupId,
            subscriptionId: subscriptionId,
            resourceGroup: resourceGroup,
            location: location,
            deploymentName: deploymentName,
            cancellationToken: cancellationToken,
            externalInputs: []);

        return new(
             PredictedResources: snapshot.PredictedResources,
             Diagnostics: snapshot.Diagnostics,
             Outputs: snapshot.Outputs);
    }
}
