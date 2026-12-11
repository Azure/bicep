// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.IO.Abstraction;
using Bicep.LanguageServer.BicepConfig;
using Bicep.LanguageServer.Compilation;
using Bicep.LanguageServer.Extensions;
using MediatR;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Bicep.Wasm.LanguageServer;

[Method(SetWorkspaceFilesHandler.MethodName, Direction.ClientToServer)]
public record SetWorkspaceFilesParams(IReadOnlyDictionary<string, string> Files) : IRequest<Unit>;

/// <summary>
/// Mirrors the playground workspace into the in-memory file system, which the language server reads for files that
/// aren't open as documents (such as configuration and files loaded with load* functions).
/// </summary>
public sealed class SetWorkspaceFilesHandler : IJsonRpcNotificationHandler<SetWorkspaceFilesParams>
{
    public const string MethodName = "bicepPlayground/setWorkspaceFiles";
    public const string WorkspaceRootPath = "/workspace/";

    private readonly IFileExplorer fileExplorer;
    private readonly ICompilationManager compilationManager;
    private readonly IBicepConfigLifecycleManager bicepConfigLifecycleManager;
    private Dictionary<IOUri, string> files = [];

    public SetWorkspaceFilesHandler(IFileExplorer fileExplorer, ICompilationManager compilationManager, IBicepConfigLifecycleManager bicepConfigLifecycleManager)
    {
        this.fileExplorer = fileExplorer;
        this.compilationManager = compilationManager;
        this.bicepConfigLifecycleManager = bicepConfigLifecycleManager;
    }

    public async Task<Unit> Handle(SetWorkspaceFilesParams request, CancellationToken cancellationToken)
    {
        var nextFiles = request.Files.ToDictionary(file => GetWorkspaceFileUri(file.Key), file => file.Value);
        var fileEvents = new List<FileEvent>();

        foreach (var uri in files.Keys.Where(uri => !nextFiles.ContainsKey(uri)))
        {
            fileExplorer.GetFile(uri).Delete();
            fileEvents.Add(new() { Uri = uri.ToDocumentUri(), Type = FileChangeType.Deleted });
        }

        foreach (var (uri, content) in nextFiles)
        {
            var exists = files.TryGetValue(uri, out var previousContent);
            if (exists && previousContent == content)
            {
                continue;
            }

            var file = fileExplorer.GetFile(uri);
            file.GetParent().EnsureExists();
            await file.WriteAllTextAsync(content, cancellationToken);
            fileEvents.Add(new() { Uri = uri.ToDocumentUri(), Type = exists ? FileChangeType.Changed : FileChangeType.Created });
        }

        files = nextFiles;
        if (fileEvents.Count > 0)
        {
            bicepConfigLifecycleManager.HandleFileChanges(fileEvents);
            foreach (var fileEvent in fileEvents.Where(fileEvent =>
                fileEvent.Type != FileChangeType.Deleted && fileEvent.Uri.IsBicepConfigFile()))
            {
                // Mirrored edits are auto-saved; refresh configuration diagnostics just as a desktop save would.
                bicepConfigLifecycleManager.HandleBicepConfigSaveEvent(fileEvent.Uri);
            }

            compilationManager.HandleFileChanges(fileEvents);

            if (fileEvents.Any(fileEvent => fileEvent.Type == FileChangeType.Created))
            {
                // A new file may satisfy a reference that previously failed to resolve.
                compilationManager.RefreshAllActiveCompilations(forceReloadAuxiliaryFiles: true);
            }
        }

        return Unit.Value;
    }

    public static IOUri GetWorkspaceFileUri(string path)
    {
        var uri = IOUri.FromFilePath(WorkspaceRootPath).Resolve(path);
        if (path.Contains('\\') || path.Contains(':') || path.Contains('?') || path.Contains('#') ||
            path.Split('/').Any(segment => segment is "" or "." or "..") ||
            !uri.Path.StartsWith(WorkspaceRootPath, StringComparison.Ordinal))
        {
            throw new ArgumentException($"File path '{path}' is outside the playground workspace.");
        }

        return uri;
    }
}
