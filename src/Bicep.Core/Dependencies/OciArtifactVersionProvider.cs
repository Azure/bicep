// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Authentication;
using Azure;
using Azure.Identity;
using Bicep.Core.Artifacts;
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.SemanticVersioning;

namespace Bicep.Core.Dependencies;

public class OciArtifactVersionProvider(IOciRegistryTransportFactory transportFactory) : IArtifactVersionProvider
{
    private const int MaxConcurrentManifestFetches = 8;

    public async Task<ArtifactVersionLookupResult> ListVersionsAsync(
        IBicepCloudConfiguration cloud,
        string registry,
        string repository,
        bool useOrasSdk,
        string? minComparableVersion,
        CancellationToken cancellationToken,
        bool includePublishedAt = true,
        bool includeNonComparableTags = false)
    {
        // ACR's /acr/v1/_manifests API fails on non-ACR OCI registries (such as mcr.microsoft.com).
        // Use ORAS for non-ACR registries so standard /v2/{repo}/tags/list works regardless of the feature flag.
        var effectiveUseOrasSdk = useOrasSdk || !OciRegistryTransportFactory.IsAzureRegistry(registry);

        IReadOnlyList<string> rawTags;
        try
        {
            var transport = transportFactory.GetTransport(registry, effectiveUseOrasSdk);
            rawTags = await transport.GetRepositoryTagsAsync(cloud, registry, repository, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ArtifactVersionLookupResult([], ClassifyRegistryException(registry, repository, ex));
        }

        if (includeNonComparableTags)
        {
            // Return all distinct tags as-is for exact tag existence checks (including opaque tags like 'latest').
            var allTags = rawTags
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(tag => new ArtifactVersionInfo(tag))
                .ToImmutableArray();
            return new ArtifactVersionLookupResult(allTags);
        }

        // Keep only strict SemVer tags, deduplicated and sorted ascending by precedence.
        var comparableTags = StrictSemVersionHelper.ParseAndSortAscending(rawTags)
            .DistinctBy(entry => entry.Version, StringComparer.Ordinal)
            .ToImmutableArray();

        if (!includePublishedAt)
        {
            return new ArtifactVersionLookupResult([.. comparableTags.Select(entry => new ArtifactVersionInfo(entry.Version))]);
        }

        // Only resolve manifests for tags at or above minComparableVersion (or all tags if unset).
        var minVersion = StrictSemVersionHelper.TryParse(minComparableVersion, out var parsedMin) ? parsedMin : null;
        var tagsToResolve = comparableTags
            .Where(entry => minVersion is null || entry.SemVersion.ComparePrecedenceTo(minVersion) >= 0)
            .Select(entry => entry.Version)
            .ToImmutableArray();

        if (tagsToResolve.IsEmpty)
        {
            return new ArtifactVersionLookupResult([.. comparableTags.Select(entry => new ArtifactVersionInfo(entry.Version))]);
        }

        var publishedAtByTag = new ConcurrentDictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        try
        {
            await using var session = transportFactory.CreateSession(cloud, registry, repository, effectiveUseOrasSdk);
            await Parallel.ForEachAsync(
                tagsToResolve,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = MaxConcurrentManifestFetches,
                    CancellationToken = cancellationToken,
                },
                async (tag, ct) =>
                {
                    publishedAtByTag[tag] = await TryFetchPublishedAtAsync(session, registry, repository, tag, ct);
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsAuthenticationException(ex))
        {
            return new ArtifactVersionLookupResult([], ClassifyRegistryException(registry, repository, ex));
        }

        // Pair each sorted tag with its resolved publish timestamp (if fetched).
        var versions = comparableTags
            .Select(entry => new ArtifactVersionInfo(
                entry.Version,
                publishedAtByTag.TryGetValue(entry.Version, out var publishedAt) ? publishedAt : null))
            .ToImmutableArray();

        return new ArtifactVersionLookupResult(versions);
    }

    // Standard OCI tag listing only returns tag names with no timestamps, so we fetch each candidate
    // tag's manifest for org.opencontainers.image.created to populate publishedAt (used by Dependabot
    // and similar tools to enforce release cooldowns).
    private static async Task<DateTimeOffset?> TryFetchPublishedAtAsync(
        IRegistrySession session,
        string registry,
        string repository,
        string tag,
        CancellationToken cancellationToken)
    {
        try
        {
            var reference = new TagOciArtifactReference(registry, repository, tag);
            var (_, manifest) = await session.ResolveAsync(reference, cancellationToken);
            if (manifest.Annotations is not null &&
                manifest.Annotations.TryGetValue(OciAnnotationKeys.OciOpenContainerImageCreatedAnnotation, out var createdRaw) &&
                DateTimeOffset.TryParse(createdRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created))
            {
                return created;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsAuthenticationException(ex))
        {
            throw;
        }
        catch
        {
            // publishedAt is best-effort metadata; non-auth manifest read failures should not fail version discovery.
        }

        return null;
    }

    private static DependencyError ClassifyRegistryException(string registry, string repository, Exception exception)
    {
        if (IsAuthenticationException(exception))
        {
            return new DependencyError(
                DependencyErrorCodes.RegistryAuthFailed,
                $"Authentication failed while listing tags for '{registry}/{repository}'.");
        }

        return new DependencyError(
            DependencyErrorCodes.RegistryLookupFailed,
            $"Failed to list tags for '{registry}/{repository}': {exception.Message}");
    }

    private static bool IsAuthenticationException(Exception exception) =>
        EnumerableExtensions.EnumerateRecursively(exception, ex => ex.InnerException)
            .Any(ex => ex is
                AuthenticationFailedException or
                AuthenticationException or
                UnauthorizedAccessException or
                RequestFailedException { Status: 401 or 403 } or
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden });

    private sealed class TagOciArtifactReference(string registry, string repository, string tag)
        : OciArtifactAddressComponents(registry, repository, tag, null), IOciArtifactReference
    {
        public string FullyQualifiedReference => $"{ArtifactSchemes.Br}:{ArtifactId}";
    }
}
