// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Threading.Channels;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Restore;
using Bicep.LanguageServer.Compilation;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;

namespace Bicep.LanguageServer.Features.Custom.ModuleRestore
{
    /// <summary>
    /// Restores modules in the background. The scheduler waits for requests asynchronously rather than blocking a thread,
    /// so that it also works in the single-threaded browser runtime.
    /// </summary>
    public sealed class ModuleRestoreScheduler : IModuleRestoreScheduler, IAsyncDisposable
    {
        private record QueueItem(ICompilationManager CompilationManager, DocumentUri Uri, ImmutableArray<RemoteArtifactReference> ModuleReferences);

        private readonly Channel<QueueItem> queue = Channel.CreateUnbounded<QueueItem>(new() { SingleReader = true });

        private readonly CancellationTokenSource cancellationTokenSource = new();

        private readonly IRemoteArtifactRestorer restorer;

        private readonly ILogger<ModuleRestoreScheduler> logger;

        private bool disposed = false;
        private Task? consumerTask;

        public ModuleRestoreScheduler(IRemoteArtifactRestorer restorer, ILogger<ModuleRestoreScheduler> logger)
        {
            this.restorer = restorer;
            this.logger = logger;
        }

        /// <summary>
        /// Requests that the specified modules be restored to the local file system.
        /// Does not wait for the operation to complete and returns immediately.
        /// </summary>
        /// <param name="compilationManager"></param>
        /// <param name="artifacts">The artifacts</param>
        /// <param name="documentUri">The document URI that needs to be recompiled once restore completes asynchronously</param>
        public void RequestModuleRestore(ICompilationManager compilationManager, DocumentUri documentUri, IEnumerable<RemoteArtifactReference> artifacts)
        {
            this.CheckDisposed();

            this.queue.Writer.TryWrite(new(compilationManager, documentUri, [.. artifacts]));
        }

        public void Start()
        {
            this.CheckDisposed();
            this.consumerTask ??= Task.Run(this.ProcessQueueItemsAsync);
        }

        public async ValueTask DisposeAsync()
        {
            // this is a sealed class - no need for full IDisposable implementation
            if (!this.disposed)
            {
                this.disposed = true;
                this.queue.Writer.TryComplete();
                await this.cancellationTokenSource.CancelAsync();

                if (this.consumerTask is not null)
                {
                    await this.consumerTask;
                    this.consumerTask = null;
                }

                this.cancellationTokenSource.Dispose();
            }
        }

        private async Task ProcessQueueItemsAsync()
        {
            var token = this.cancellationTokenSource.Token;
            try
            {
                await foreach (var item in this.queue.Reader.ReadAllAsync(token))
                {
                    try
                    {
                        // the restorer stores the results internally and manages their lifecycle
                        if (await this.restorer.RestoreAsync(item.ModuleReferences, RestoreMode.IfMissing))
                        {
                            // notify compilation manager that restore is completed
                            // to recompile the affected modules
                            token.ThrowIfCancellationRequested();
                            item.CompilationManager.RefreshCompilation(item.Uri);
                        }
                    }
                    catch (Exception exception) when (!token.IsCancellationRequested)
                    {
                        // keep processing later requests
                        this.logger.LogError(exception, "Restoring modules for {Uri} failed.", item.Uri);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // the scheduler was disposed
            }
        }

        private void CheckDisposed()
        {
            if (this.disposed)
            {
                throw new ObjectDisposedException($"The {nameof(ModuleRestoreScheduler)} has already been disposed.", innerException: null);
            }
        }
    }
}
