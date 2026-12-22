// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using Azure.Bicep.Types;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.TypeSystem;

namespace Bicep.McpServer.Core.Extensions;

public class ExtensionTypeLoaderProvider
{
    private readonly IRemoteArtifactRestorer restorer;
    private readonly BicepEnvironmentSettings environmentSettings;

    private readonly ConcurrentDictionary<string, ITypeLoader> loaderCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> tagCache = new(StringComparer.OrdinalIgnoreCase);

    public ExtensionTypeLoaderProvider(
        IRemoteArtifactRestorer restorer,
        BicepEnvironmentSettings environmentSettings)
    {
        this.restorer = restorer;

        this.environmentSettings = environmentSettings;
    }

    /// <summary>
    /// Lists available tags (versions) for a well-known extension by querying MCR. Results are cached.
    /// </summary>
    /// <param name="extension">The well-known extension to query.</param>
    public async Task<IReadOnlyList<string>> GetAvailableTagsAsync(WellKnownExtension extension)
    {
        if (tagCache.TryGetValue(extension.Name, out var cached))
        {
            return cached;
        }

        var tags = await GetRepositoryTagsViaOciAsync(extension.Registry, extension.Repository);

        tagCache.TryAdd(extension.Name, tags);

        return tags;
    }

    /// <summary>
    /// Lists tags for a repository using the standard OCI Distribution /v2/{repo}/tags/list endpoint.
    /// The Azure SDK uses ACR-specific APIs that MCR doesn't support, so we call the standard endpoint directly.
    /// </summary>
    private static async Task<IReadOnlyList<string>> GetRepositoryTagsViaOciAsync(string registry, string repository)
    {
        using var httpClient = new HttpClient();
        var url = $"https://{registry}/v2/{repository}/tags/list";
        var response = await httpClient.GetStringAsync(url);
        using var tagsResponse = JsonDocument.Parse(response);
        return [.. tagsResponse.RootElement.GetProperty("tags")
            .EnumerateArray()
            .Select(t => t.GetString()!)];
    }

    /// <summary>
    /// Gets an <see cref="ITypeLoader"/> for a specific extension and tag.
    /// Uses <see cref="IRemoteArtifactRestorer"/> to restore the artifact from MCR (with caching handled by the compiler's OCI registry).
    /// Results are also cached in-memory for fast repeated access.
    /// </summary>
    /// <param name="extension">The well-known extension to load.</param>
    /// <param name="tag">The version tag (e.g., "1.0.0").</param>
    public async Task<ITypeLoader> GetTypeLoaderAsync(WellKnownExtension extension, string tag)
    {
        if (!environmentSettings.ArtifactCacheDirectory.IsSuccess(out var cacheDirectory, out var diagnostic))
        {
            throw new InvalidOperationException(diagnostic.Message);
        }

        var cacheKey = $"{extension.OciReference}:{tag}";

        if (loaderCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var reference = new OciArtifactReference(
            new OciArtifactContext(BicepConfiguration.BuiltIn.Cloud, cacheDirectory, BicepConfiguration.BuiltIn.ExperimentalFeaturesEnabled.OciEnabled), ArtifactType.Extension,
            extension.Registry, extension.Repository, tag, digest: null);

        // RestoreAsync is a no-op if already cached on disk
        await restorer.RestoreAsync([reference], RestoreMode.IfMissing);

        var typesFile = restorer.GetRestoreState(reference) switch
        {
            RemoteArtifactRestoreState.Restored { Artifact: ExtensionArtifact artifact } => artifact.Types,
            RemoteArtifactRestoreState.RestoreFailed failed => throw new InvalidOperationException(
                $"Failed to load extension '{extension.Name}:{tag}': {failed.Error(DiagnosticBuilder.ForDocumentStart()).Message}"),
            _ => throw new InvalidOperationException($"Failed to load extension '{extension.Name}:{tag}': the extension was not restored."),
        };

        var typeLoader = ArchivedTypeLoader.FromFileHandle(typesFile);
        loaderCache.TryAdd(cacheKey, typeLoader);

        return typeLoader;
    }
}
