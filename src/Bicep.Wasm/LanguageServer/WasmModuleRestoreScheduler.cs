// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Threading.Channels;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Restore;
using Bicep.LanguageServer.Compilation;
using Bicep.LanguageServer.Features.Custom.ModuleRestore;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;

namespace Bicep.Wasm.LanguageServer;

/// <summary>
/// Restores modules without blocking a thread, which the single-threaded browser runtime does not allow.
/// </summary>
public sealed class WasmModuleRestoreScheduler : IModuleRestoreScheduler
{
    private record QueueItem(ICompilationManager CompilationManager, DocumentUri Uri, ImmutableArray<RemoteArtifactReference> ModuleReferences);

    private readonly Channel<QueueItem> queue = Channel.CreateUnbounded<QueueItem>(new() { SingleReader = true });
    private readonly IRemoteArtifactRestorer restorer;
    private readonly ILogger<WasmModuleRestoreScheduler> logger;
    private Task? consumerTask;

    public WasmModuleRestoreScheduler(IRemoteArtifactRestorer restorer, ILogger<WasmModuleRestoreScheduler> logger)
    {
        this.restorer = restorer;
        this.logger = logger;
    }

    public void Start() => consumerTask ??= ProcessQueueItemsAsync();

    public void RequestModuleRestore(ICompilationManager compilationManager, DocumentUri documentUri, IEnumerable<RemoteArtifactReference> references)
        => queue.Writer.TryWrite(new(compilationManager, documentUri, [.. references]));

    private async Task ProcessQueueItemsAsync()
    {
        await foreach (var item in queue.Reader.ReadAllAsync())
        {
            try
            {
                if (await restorer.RestoreAsync(item.ModuleReferences, RestoreMode.IfMissing))
                {
                    item.CompilationManager.RefreshCompilation(item.Uri);
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Restoring modules for {Uri} failed.", item.Uri);
            }
        }
    }
}
