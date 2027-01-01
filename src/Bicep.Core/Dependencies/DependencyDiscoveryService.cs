// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Extensions;
using Bicep.Core.SemanticVersioning;
using Semver;

namespace Bicep.Core.Dependencies;

// Queries OCI registries and the Bicep CLI release feed for dependencies discovered by WorkspaceDependencyScanner.
// Used by `bicep dependency outdated`.
public class DependencyDiscoveryService(
    WorkspaceDependencyScanner workspaceScanner,
    IArtifactVersionProvider artifactVersionProvider,
    ICliReleaseProvider cliReleaseProvider)
{
    private const int MaxConcurrentRegistryQueries = 8;

    // Runs the offline workspace scan, then queries registries and the CLI release feed to build the discovery result.
    public async Task<DependencyDiscoveryResult> DiscoverAsync(
        DependencyDiscoveryRequest request,
        CancellationToken cancellationToken)
    {
        var scan = workspaceScanner.ScanWorkspace(request.EntryPointUris, request.WorkingDirectoryUri, request.ExcludePatterns);
        var errors = scan.ConfigAndLoadErrors.ToBuilder();
        var dependencies = ImmutableArray.CreateBuilder<DependencyEntry>();

        if (request.KindFilter is DependencyKindFilter.All or DependencyKindFilter.Artifact)
        {
            var artifactEntries = await BuildArtifactDependenciesAsync(
                scan.ArtifactSites,
                request.IncludePublishedAt,
                errors,
                cancellationToken);
            dependencies.AddRange(artifactEntries);
        }

        if (request.KindFilter is DependencyKindFilter.All or DependencyKindFilter.Compiler)
        {
            var pins = scan.CliPinSites.Where(pin => !pin.IsExcluded).ToImmutableArray();
            if (!pins.IsEmpty)
            {
                dependencies.Add(await BuildCliDependencyAsync(pins, errors, cancellationToken));
            }
        }

        return new DependencyDiscoveryResult(
            dependencies.ToImmutable(),
            errors.ToImmutable());
    }

    // Groups non-excluded artifact sites by canonical name and queries registries in parallel (once per artifact).
    private async Task<ImmutableArray<DependencyEntry>> BuildArtifactDependenciesAsync(
        ImmutableArray<DiscoveredArtifactSite> allSites,
        bool includePublishedAt,
        ImmutableArray<DependencyError>.Builder errors,
        CancellationToken cancellationToken)
    {
        // Group occurrences by (type, canonical name) in deterministic order so each artifact is queried once.
        var groups = allSites
            .Where(s => !s.IsExcluded)
            .GroupBy(s => (s.DependencyType, s.CanonicalName))
            .OrderBy(g => g.Key.DependencyType, StringComparer.Ordinal)
            .ThenBy(g => g.Key.CanonicalName, StringComparer.Ordinal)
            .ToImmutableArray();

        var results = new (DependencyEntry Entry, DependencyError? Error)[groups.Length];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, groups.Length),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxConcurrentRegistryQueries,
                CancellationToken = cancellationToken,
            },
            async (index, ct) =>
            {
                var group = groups[index];

                // Order occurrences deterministically within each artifact group.
                var sites = group
                    .OrderBy(s => s.Occurrence.Location.File, StringComparer.Ordinal)
                    .ThenBy(s => s.Occurrence.Location.Line)
                    .ThenBy(s => s.Occurrence.Location.Column)
                    .ToImmutableArray();

                var checkedSites = sites.Where(s => s.Occurrence.Status == DependencyOccurrenceStatus.Checked);
                ArtifactVersionLookupResult? lookupResult = null;

                DependencyError? errorWithLocation = null;
                if (checkedSites.FirstOrDefault() is { OciReference: { } ociRef } firstSite)
                {
                    var minVersion = includePublishedAt
                        ? StrictSemVersionHelper.ParseAll(checkedSites.Select(s => s.Occurrence.Version).WhereNotNull())
                            .MinBy(entry => entry.SemVersion, SemVersion.PrecedenceComparer).Version
                        : null;

                    lookupResult = await artifactVersionProvider.ListVersionsAsync(
                        ociRef.Context.Cloud,
                        ociRef.Registry,
                        ociRef.Repository,
                        ociRef.UseOrasSdk,
                        minVersion,
                        ct,
                        includePublishedAt);
                    if (lookupResult.Error is { } error)
                    {
                        errorWithLocation = error with { Location = firstSite.Occurrence.Location };
                    }
                }

                var occurrences = sites.Select(site =>
                    errorWithLocation is not null && site.Occurrence.Status == DependencyOccurrenceStatus.Checked
                        ? site.Occurrence with { Status = DependencyOccurrenceStatus.Error }
                        : site.Occurrence).ToImmutableArray();

                ImmutableArray<DependencyVersionInfo> versions = lookupResult is not null
                    ? [.. lookupResult.Versions.Select(v => new DependencyVersionInfo(v.Version, $"{group.Key.CanonicalName}:{v.Version}", v.PublishedAt))]
                    : [];

                var entry = new DependencyEntry(
                    DependencyKind.Artifact,
                    group.Key.DependencyType,
                    group.Key.CanonicalName,
                    versions,
                    occurrences);

                results[index] = (entry, errorWithLocation);
            });

        var entries = ImmutableArray.CreateBuilder<DependencyEntry>(results.Length);
        foreach (var (entry, error) in results)
        {
            entries.Add(entry);
            if (error is not null)
            {
                errors.Add(error);
            }
        }

        return entries.MoveToImmutable();
    }

    private async Task<DependencyEntry> BuildCliDependencyAsync(
        ImmutableArray<DiscoveredCliPinSite> pins,
        ImmutableArray<DependencyError>.Builder errors,
        CancellationToken cancellationToken)
    {
        ImmutableArray<DependencyVersionInfo> cliVersions = [];
        var exactPinStatus = DependencyOccurrenceStatus.Checked;
        if (pins.Any(pin => pin.ExactVersion is not null))
        {
            var lookup = await cliReleaseProvider.ListReleasesAsync(cancellationToken);
            if (lookup.Error is { } error)
            {
                errors.Add(error);
                exactPinStatus = DependencyOccurrenceStatus.Error;
            }
            else
            {
                cliVersions = [.. lookup.Releases
                    .Where(r => SemanticVersion.TryParse(r.Version, out _))
                    .Select(r => new DependencyVersionInfo(r.Version, r.Version, r.PublishedAt))];
            }
        }

        var cliOccurrences = pins
            .OrderBy(pin => pin.RelativeFilePath, StringComparer.Ordinal)
            .Select(pin =>
            {
                var location = new DependencyLocation(pin.RelativeFilePath, pin.Line, pin.Column);
                return pin.ExactVersion is { } version
                    ? new DependencyOccurrence(location, pin.RawConstraint, version.ToString(), exactPinStatus)
                    : new DependencyOccurrence(
                        location,
                        pin.RawConstraint,
                        null,
                        DependencyOccurrenceStatus.Unsupported,
                        DependencyUnsupportedReasons.VersionRange);
            })
            .ToImmutableArray();

        return new DependencyEntry(
            DependencyKind.Compiler,
            Type: null,
            Name: "bicep",
            Versions: cliVersions,
            Occurrences: cliOccurrences);
    }
}
