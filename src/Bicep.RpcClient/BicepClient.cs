// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipelines;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Bicep.RpcClient;
using Bicep.RpcClient.JsonRpc;
using Bicep.RpcClient.Models;

namespace Bicep.RpcClient;

internal class BicepClient : IBicepClient
{
    private const string ConfigPathMinimumVersion = "0.48.0";
    private const int MaxRetainedErrorOutputLines = 20;

    private readonly Process? cliProcess;
    private readonly IJsonRpcClient jsonRpcClient;
    private readonly Task backgroundTask;
    private readonly CancellationTokenSource onDisposeCts;
    private string? cachedVersion;

    private BicepClient(Action onComplete, Process cliProcess, IJsonRpcClient jsonRpcClient)
    {
        this.cliProcess = cliProcess;
        this.jsonRpcClient = jsonRpcClient;
        this.onDisposeCts = new CancellationTokenSource();
        this.backgroundTask = jsonRpcClient.Listen(onComplete: onComplete, onDisposeCts.Token);
    }

    /// <summary>
    /// Test-only constructor that injects a JSON-RPC client without starting a CLI process.
    /// </summary>
    internal BicepClient(IJsonRpcClient jsonRpcClient)
    {
        this.cliProcess = null;
        this.jsonRpcClient = jsonRpcClient;
        this.onDisposeCts = new CancellationTokenSource();
        this.backgroundTask = jsonRpcClient.Listen(onComplete: () => { }, onDisposeCts.Token);
    }

    /// <summary>
    /// Initializes the Bicep CLI by starting the process and establishing a JSON-RPC connection using a named pipe transport.
    /// </summary>
    public static async Task<IBicepClient> InitializeWithNamedPipe(string bicepCliPath, TimeSpan connectionTimeout, CancellationToken cancellationToken)
    {
        var pipeName = Guid.NewGuid().ToString();
        var pipeStream = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);

        try
        {
            return await InitializeWithArgs(bicepCliPath, $"jsonrpc --pipe {pipeName}", drainStandardOutput: true, cancellationToken, async (process, combinedCancellationToken) =>
            {
                await WaitForPipeConnection(pipeStream, connectionTimeout, combinedCancellationToken).ConfigureAwait(false);

                var client = new JsonRpcClient(PipeReader.Create(pipeStream), PipeWriter.Create(pipeStream));

                // the client owns the pipe from here on, and disposes it when the connection completes
                return new BicepClient(pipeStream.Dispose, process, client);
            }).ConfigureAwait(false);
        }
        catch
        {
            pipeStream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Initializes the Bicep CLI by starting the process and establishing a JSON-RPC connection using a stdin/stdout transport.
    /// </summary>
    public static Task<IBicepClient> InitializeWithStdio(string bicepCliPath, CancellationToken cancellationToken)
        => InitializeWithArgs(bicepCliPath, "jsonrpc --stdio", drainStandardOutput: false, cancellationToken, async (process, combinedCancellationToken) =>
        {
            var reader = PipeReader.Create(process.StandardOutput.BaseStream);
            var writer = PipeWriter.Create(process.StandardInput.BaseStream);

            var client = new JsonRpcClient(reader, writer);

            return new BicepClient(onComplete: () => { }, process, client);
        });

    private static async Task<IBicepClient> InitializeWithArgs(string bicepCliPath, string arguments, bool drainStandardOutput, CancellationToken cancellationToken, Func<Process, CancellationToken, Task<BicepClient>> initializeFunc)
    {
        var process = new Process
        {
            StartInfo = new()
            {
                FileName = bicepCliPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        };

        var combinedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        process.EnableRaisingEvents = true;
        process.Exited += (sender, args) => combinedCts.Cancel();

        // Output that isn't used as the transport must be read continuously; otherwise the process blocks once the
        // pipe buffer fills (e.g. with BICEP_TRACING_ENABLED). Only the most recent error output is kept, for diagnostics.
        var recentErrorOutput = new Queue<string>();
        process.ErrorDataReceived += (sender, args) =>
        {
            if (args.Data is { } line)
            {
                lock (recentErrorOutput)
                {
                    recentErrorOutput.Enqueue(line);
                    if (recentErrorOutput.Count > MaxRetainedErrorOutputLines)
                    {
                        recentErrorOutput.Dequeue();
                    }
                }
            }
        };

        process.Start();
        process.BeginErrorReadLine();
        if (drainStandardOutput)
        {
            process.BeginOutputReadLine();
        }

        try
        {
            return await initializeFunc(process, combinedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && process.HasExited)
        {
            // e.g. the CLI version does not support the requested JSON-RPC transport
            // the process has exited; this waits for the redirected output to be fully read
            process.WaitForExit();
            string errorOutput;
            lock (recentErrorOutput)
            {
                errorOutput = string.Join(Environment.NewLine, recentErrorOutput).Trim();
            }

            throw new InvalidOperationException($"The Bicep CLI process exited with code {process.ExitCode} before a connection was established.{(errorOutput.Length > 0 ? $" {errorOutput}" : "")}");
        }
        catch
        {
            TryKillProcess(process);
            throw;
        }
    }

    internal static async Task WaitForPipeConnection(NamedPipeServerStream pipeStream, TimeSpan connectionTimeout, CancellationToken cancellationToken)
    {
        var timeoutCts = new CancellationTokenSource(connectionTimeout);
        using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            await pipeStream.WaitForConnectionAsync(connectionCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out waiting for the Bicep CLI process to connect after {connectionTimeout.TotalSeconds:0} seconds.");
        }
    }

    /// <inheritdoc/>
    public Task<CompileResponse> Compile(CompileRequest request, CancellationToken cancellationToken)
        => SendRequest<CompileRequest, CompileResponse>("bicep/compile", request, request.ConfigPath, cancellationToken);

    /// <inheritdoc/>
    public Task<CompileParamsResponse> CompileParams(CompileParamsRequest request, CancellationToken cancellationToken)
        => SendRequest<CompileParamsRequest, CompileParamsResponse>("bicep/compileParams", request, request.ConfigPath, cancellationToken);

    /// <inheritdoc/>
    public async Task<FormatResponse> Format(FormatRequest request, CancellationToken cancellationToken)
    {
        await EnsureMinimumVersion("0.37.1", nameof(Format), cancellationToken).ConfigureAwait(false);
        return await SendRequest<FormatRequest, FormatResponse>("bicep/format", request, request.ConfigPath, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<GenerateDocsResponse> GenerateDocs(GenerateDocsRequest request, CancellationToken cancellationToken)
    {
        await EnsureMinimumVersion("0.47.0", nameof(GenerateDocs), cancellationToken).ConfigureAwait(false);
        return await SendRequest<GenerateDocsRequest, GenerateDocsResponse>("bicep/generateDocs", request, request.ConfigPath, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<GetDeploymentGraphResponse> GetDeploymentGraph(GetDeploymentGraphRequest request, CancellationToken cancellationToken)
        => SendRequest<GetDeploymentGraphRequest, GetDeploymentGraphResponse>("bicep/getDeploymentGraph", request, request.ConfigPath, cancellationToken);

    /// <inheritdoc/>
    public Task<GetFileReferencesResponse> GetFileReferences(GetFileReferencesRequest request, CancellationToken cancellationToken)
        => SendRequest<GetFileReferencesRequest, GetFileReferencesResponse>("bicep/getFileReferences", request, request.ConfigPath, cancellationToken);

    /// <inheritdoc/>
    public Task<GetMetadataResponse> GetMetadata(GetMetadataRequest request, CancellationToken cancellationToken)
        => SendRequest<GetMetadataRequest, GetMetadataResponse>("bicep/getMetadata", request, request.ConfigPath, cancellationToken);

    /// <inheritdoc/>
    public async Task<GetSnapshotResponse> GetSnapshot(GetSnapshotRequest request, CancellationToken cancellationToken)
    {
        await EnsureMinimumVersion("0.36.1", nameof(GetSnapshot), cancellationToken).ConfigureAwait(false);
        if (request.Metadata.ManagementGroupId is not null)
        {
            await EnsureMinimumVersion("0.47.16", $"{nameof(GetSnapshot)} with ManagementGroupId", cancellationToken).ConfigureAwait(false);
        }

        return await SendRequest<GetSnapshotRequest, GetSnapshotResponse>("bicep/getSnapshot", request, request.ConfigPath, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<string> GetVersion(CancellationToken cancellationToken)
    {
        // This method is called frequently for version checks - cache the result
        if (cachedVersion is null)
        {
            var response = await jsonRpcClient.SendRequest<VersionRequest, VersionResponse>("bicep/version", new(), cancellationToken).ConfigureAwait(false);
            // No locks needed here, since replacing a reference is atomic
            cachedVersion = response.Version;
        }

        return cachedVersion;
    }

    private async Task<TResponse> SendRequest<TRequest, TResponse>(string method, TRequest request, string? configPath, CancellationToken cancellationToken, [CallerMemberName] string operationName = "")
    {
        // Older CLI versions silently ignore unknown fields, which would compile with the wrong configuration.
        if (configPath is not null)
        {
            await EnsureMinimumVersion(ConfigPathMinimumVersion, $"{operationName} with ConfigPath", cancellationToken).ConfigureAwait(false);
        }

        return await jsonRpcClient.SendRequest<TRequest, TResponse>(method, request, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureMinimumVersion(string requiredVersion, string operationName, CancellationToken cancellationToken)
    {
        var actualVersion = await GetVersion(cancellationToken).ConfigureAwait(false);
        if (!Version.TryParse(actualVersion.Split('+')[0], out var parsedVersion) || parsedVersion < Version.Parse(requiredVersion))
        {
            throw new InvalidOperationException($"Operation '{operationName}' requires Bicep CLI version '{requiredVersion}' or later, whereas '{actualVersion}' is currently installed.");
        }
    }

    public void Dispose()
    {
        onDisposeCts.Cancel();
        jsonRpcClient.Dispose();
        if (cliProcess is { })
        {
            TryKillProcess(cliProcess);
        }
    }

    private static void TryKillProcess(Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        try
        {
            process.Kill();
            // wait for 10 seconds for the process to exit
            process.WaitForExit(10000);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
