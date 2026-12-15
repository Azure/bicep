// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;
using Bicep.RpcClient;

namespace Azure.Bicep.MSBuild.Rpc;

/// <summary>
/// Compiles .bicep files into ARM templates using a long-lived Bicep CLI JSON-RPC process.
/// </summary>
public class BicepRpcCompile : BicepRpcCompileTaskBase
{
    protected override string FileExtension => ".bicep";

    // keep in sync with UnrecognizedBicepFileExtensionMessage in Bicep.Cli, which the per-file task reports
    protected override string GetUnrecognizedFileExtensionMessage(string sourceFile)
        => $"The specified input \"{sourceFile}\" was not recognized as a Bicep file. Bicep files must use the .bicep extension.";

    protected override async Task<CompileResult> Compile(IBicepClient client, string sourceFile, CancellationToken cancellationToken)
    {
        var response = await client.Compile(new(sourceFile), cancellationToken).ConfigureAwait(false);

        return new(response.Diagnostics, response.Contents);
    }
}

/// <summary>
/// Compiles .bicepparam files into ARM parameters files using a long-lived Bicep CLI JSON-RPC process.
/// </summary>
public class BicepParamRpcCompile : BicepRpcCompileTaskBase
{
    // honored by 'bicep build-params', so must also be honored here
    private const string ParametersOverridesEnvironmentVariable = "BICEP_PARAMETERS_OVERRIDES";

    private Dictionary<string, JsonNode> parameterOverrides = [];

    protected override string FileExtension => ".bicepparam";

    // keep in sync with UnrecognizedBicepparamsFileExtensionMessage in Bicep.Cli, which the per-file task reports
    protected override string GetUnrecognizedFileExtensionMessage(string sourceFile)
        => $"The specified input \"{sourceFile}\" was not recognized as a Bicep Parameters file. Bicep parameters files must use the .bicepparam extension.";

    public override bool Execute()
    {
        // read before the base class yields, as MSBuild may change the environment while the task is yielded
        if (Environment.GetEnvironmentVariable(ParametersOverridesEnvironmentVariable) is { Length: > 0 } overridesJson)
        {
            try
            {
                parameterOverrides = JsonSerializer.Deserialize<Dictionary<string, JsonNode>>(overridesJson) ?? [];
            }
            catch (JsonException exception)
            {
                Log.LogError($"Failed to parse the {ParametersOverridesEnvironmentVariable} environment variable. {exception.Message}");
                return false;
            }
        }

        return base.Execute();
    }

    protected override async Task<CompileResult> Compile(IBicepClient client, string sourceFile, CancellationToken cancellationToken)
    {
        var response = await client.CompileParams(new(sourceFile, parameterOverrides), cancellationToken).ConfigureAwait(false);

        return new(response.Diagnostics, response.Parameters);
    }
}
