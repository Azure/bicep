// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Artifacts.References;
using Bicep.Core.SemanticVersioning;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Dependencies;

// Selects which dependency categories DependencyDiscoveryService queries (maps to `--kind`).
public enum DependencyKindFilter
{
    All,
    Artifact,
    Compiler,
}

// Input parameters for DependencyDiscoveryService.DiscoverAsync (`bicep dependency outdated`).
public sealed record DependencyDiscoveryRequest(
    ImmutableArray<IOUri> EntryPointUris,
    IOUri WorkingDirectoryUri,
    DependencyKindFilter KindFilter,
    ImmutableArray<string> ExcludePatterns,
    bool IncludePublishedAt = true);

// A single pinned reference site (in a .bicep/.bicepparam file or bicepconfig.json) and its check status.
public sealed record DependencyOccurrence(
    DependencyLocation Location,
    string Reference,
    string? Version,
    string Status,
    string? Reason = null);

// A single available version for a discovered dependency, carrying both the version string and
// the exact `--target` value to pass to `bicep dependency update`.
public sealed record DependencyVersionInfo(
    string Version,
    string Target,
    DateTimeOffset? PublishedAt = null);

// One canonical dependency (an OCI module/extension, template spec, or the Bicep CLI) paired with available
// versions and every workspace occurrence that references it.
public sealed record DependencyEntry(
    string Kind,
    string? Type,
    string Name,
    ImmutableArray<DependencyVersionInfo> Versions,
    ImmutableArray<DependencyOccurrence> Occurrences);

// Top-level result returned by DependencyDiscoveryService.DiscoverAsync and serialized by the CLI.
public sealed record DependencyDiscoveryResult(
    ImmutableArray<DependencyEntry> Dependencies,
    ImmutableArray<DependencyError> Errors);

// Offline scan record for a single remote artifact reference, carrying both its output Occurrence and the
// source span / JSON location / parsed OCI reference needed for registry queries and in-place updates.
public sealed record DiscoveredArtifactSite(
    IOUri FileUri,
    bool IsExcluded,
    string DependencyType,
    string CanonicalName,
    DependencyOccurrence Occurrence,
    StringSyntax? BicepStringLiteral = null,
    JsonStringLiteralLocation? JsonStringLocation = null,
    OciArtifactReference? OciReference = null,
    BicepSourceFile? SourceFile = null)
{
    public bool IsNonComparableTag =>
        Occurrence is
        {
            Status: DependencyOccurrenceStatus.Unsupported,
            Reason: DependencyUnsupportedReasons.NonComparableTag,
        };

    public bool CanReplaceTag =>
        Occurrence.Status == DependencyOccurrenceStatus.Checked ||
        IsNonComparableTag;
}

// Each bicep.version pin retains its original spelling and 1-based position for diagnostics and updates.
public sealed record DiscoveredCliPinSite(
    IOUri ConfigFileUri,
    string RelativeFilePath,
    bool IsExcluded,
    string RawConstraint,
    VersionRange ParsedRange,
    int Line,
    int Column)
{
    public SemanticVersion? ExactVersion => ParsedRange.IsExactVersion ? ParsedRange.LowerBound?.Version : null;
}

// Output of WorkspaceDependencyScanner.ScanWorkspace; shared by `outdated` and `update` so graph traversal,
// alias resolution, config provenance, and exclusion matching happen once.
public sealed record WorkspaceDependencyScan(
    ImmutableArray<DiscoveredArtifactSite> ArtifactSites,
    ImmutableArray<DiscoveredCliPinSite> CliPinSites,
    ImmutableArray<DependencyError> ConfigAndLoadErrors,
    ImmutableDictionary<IOUri, string?> ConfigContents);
