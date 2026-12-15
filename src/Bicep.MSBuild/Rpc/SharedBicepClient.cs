// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.RpcClient;
using Microsoft.Build.Framework;

namespace Azure.Bicep.MSBuild.Rpc;

/// <summary>
/// A Bicep CLI JSON-RPC process that is shared by all task invocations in an MSBuild node for the duration of a build.
/// MSBuild disposes it (terminating the process) when the build completes.
/// </summary>
internal sealed class SharedBicepClient(string bicepCliPath) : IDisposable
{
    private static readonly object RegistrationLock = new();

    private IBicepClient? client;

    /// <summary>
    /// Must be held while using <see cref="GetClient"/> and <see cref="Reset"/>.
    /// The Bicep CLI does not guarantee that concurrent requests are safe, so usage is serialized.
    /// </summary>
    public SemaphoreSlim Lock { get; } = new(1, 1);

    public static SharedBicepClient GetOrCreate(IBuildEngine4 buildEngine, string bicepCliPath)
    {
        var key = $"{typeof(SharedBicepClient).FullName}|{bicepCliPath}";

        lock (RegistrationLock)
        {
            if (buildEngine.GetRegisteredTaskObject(key, RegisteredTaskObjectLifetime.Build) is not SharedBicepClient sharedClient)
            {
                sharedClient = new SharedBicepClient(bicepCliPath);
                buildEngine.RegisterTaskObject(key, sharedClient, RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
            }

            return sharedClient;
        }
    }

    /// <summary>
    /// Returns the client, starting a new Bicep CLI process if none is running.
    /// </summary>
    public async Task<IBicepClient> GetClient(CancellationToken cancellationToken)
        => client ??= await new BicepClientFactory().Initialize(new() { ExistingCliPath = bicepCliPath }, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Terminates the Bicep CLI process (e.g. after the connection to it failed). A new process is started on the next call to <see cref="GetClient"/>.
    /// </summary>
    public void Reset()
    {
        client?.Dispose();
        client = null;
    }

    public void Dispose() => Reset();
}
