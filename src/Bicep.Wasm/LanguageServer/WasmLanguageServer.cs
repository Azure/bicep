// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Bicep.Core.Artifacts.Catalog.Brm;
using Bicep.Core.Artifacts.Registries;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using Bicep.LanguageServer;
using Bicep.LanguageServer.Features.Custom.ModuleRestore;
using Bicep.LanguageServer.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OmniSharp.Extensions.LanguageServer.Server;

namespace Bicep.Wasm.LanguageServer;

/// <summary>
/// Hosts the Bicep language server in-process and exchanges unframed JSON-RPC messages with the caller.
/// </summary>
public sealed class WasmLanguageServer : IAsyncDisposable
{
    private const string ContentLengthHeader = "Content-Length:";
    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();

    // The browser runtime is single-threaded, so neither pipe may block a writer with back pressure.
    private static readonly PipeOptions UnboundedPipeOptions = new(pauseWriterThreshold: 0, resumeWriterThreshold: 0, useSynchronizationContext: false);

    private readonly Pipe inputPipe = new(UnboundedPipeOptions);
    private readonly Pipe outputPipe = new(UnboundedPipeOptions);
    private readonly CancellationTokenSource cancellationTokenSource = new();
    private readonly Action<string> onMessage;
    private readonly Server server;
    private Task? runTask;

    public WasmLanguageServer(Action<string> onMessage, Action<IServiceCollection>? configureServices = null)
    {
        this.onMessage = onMessage;
        server = new Server(
            new BicepLangServerOptions(),
            options => options
                .WithInput(inputPipe.Reader)
                .WithOutput(outputPipe.Writer)
                .WithHandler<SetWorkspaceFilesHandler>()
                .WithServices(services =>
                {
                    services.AddBicepWasmLanguageServer();
                    configureServices?.Invoke(services);
                }));
    }

    /// <summary>
    /// Starts the server. The returned task completes when the server exits.
    /// </summary>
    public Task RunAsync()
        => runTask ??= Task.WhenAll(
            server.RunAsync(cancellationTokenSource.Token),
            PumpOutputAsync(cancellationTokenSource.Token));

    /// <summary>
    /// Delivers a single JSON-RPC message from the client to the server.
    /// </summary>
    public void SendMessage(string message)
    {
        var body = Encoding.UTF8.GetBytes(message);
        var writer = inputPipe.Writer;
        writer.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
        writer.Write(body);

        // The pipe never pauses its writer, so the flush completes synchronously.
        _ = writer.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await cancellationTokenSource.CancelAsync();
        await inputPipe.Writer.CompleteAsync();
        await outputPipe.Writer.CompleteAsync();
        server.Dispose();
        cancellationTokenSource.Dispose();
    }

    private async Task PumpOutputAsync(CancellationToken cancellationToken)
    {
        var reader = outputPipe.Reader;
        try
        {
            while (true)
            {
                var result = await reader.ReadAsync(cancellationToken);
                var buffer = result.Buffer;

                while (TryReadMessage(ref buffer, out var message))
                {
                    onMessage(message);
                }

                reader.AdvanceTo(buffer.Start, buffer.End);

                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    private static bool TryReadMessage(ref ReadOnlySequence<byte> buffer, out string message)
    {
        message = string.Empty;
        var sequenceReader = new SequenceReader<byte>(buffer);
        if (!sequenceReader.TryReadTo(out ReadOnlySequence<byte> headers, HeaderTerminator, advancePastDelimiter: true))
        {
            return false;
        }

        var contentLength = GetContentLength(Encoding.ASCII.GetString(headers));
        if (sequenceReader.Remaining < contentLength)
        {
            return false;
        }

        var body = buffer.Slice(sequenceReader.Position, contentLength);
        message = Encoding.UTF8.GetString(body);
        buffer = buffer.Slice(body.End);

        return true;
    }

    private static int GetContentLength(string headers)
    {
        foreach (var header in headers.Split("\r\n"))
        {
            if (header.StartsWith(ContentLengthHeader, StringComparison.OrdinalIgnoreCase))
            {
                return int.Parse(header[ContentLengthHeader.Length..].Trim(), CultureInfo.InvariantCulture);
            }
        }

        throw new InvalidOperationException("The language server emitted a message without a Content-Length header.");
    }
}

public static class WasmLanguageServerServiceCollectionExtensions
{
    public static IServiceCollection AddBicepWasmLanguageServer(this IServiceCollection services)
    {
        services.RemoveAll<IFileExplorer>();
        services.AddSingleton<IFileExplorer, InMemoryFileExplorer>();
        services.RemoveAll<IBrmMetadataProvider>();
        services.AddSingleton<IBrmMetadataProvider, WasmBrmMetadataProvider>();
        services.RemoveAll<IRemoteArtifactRegistry>();
        services.AddSingleton<IRemoteArtifactRegistry>(sp => sp.GetRequiredService<OciArtifactRegistry>());
        services.RemoveAll<IModuleRestoreScheduler>();
        services.AddSingleton<IModuleRestoreScheduler, WasmModuleRestoreScheduler>();

        return services;
    }
}
