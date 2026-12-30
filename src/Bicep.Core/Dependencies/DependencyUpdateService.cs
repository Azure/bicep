// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.SemanticVersioning;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Semver;

namespace Bicep.Core.Dependencies;

// Typed target for DependencyUpdateService.UpdateAsync (`ArtifactDependencyUpdateTarget` or `CliDependencyUpdateTarget`).
public abstract record DependencyUpdateTarget;

// Target for updating an OCI module or extension reference (`<artifact-ref>:<tag>`).
// Alias resolution (e.g. `br/public:...`, `company::...`) stays in DependencyUpdateService because aliases are scoped per bicepconfig.json.
public sealed record ArtifactDependencyUpdateTarget(string Reference) : DependencyUpdateTarget;

// Target for updating a `bicep.version` CLI pin in bicepconfig.json.
public sealed record CliDependencyUpdateTarget(string Version) : DependencyUpdateTarget;

// Input parameters for DependencyUpdateService.UpdateAsync (`bicep dependency update`).
public sealed record DependencyUpdateRequest(
    ImmutableArray<IOUri> EntryPointUris,
    IOUri WorkingDirectoryUri,
    DependencyUpdateTarget Target,
    string? FromVersion,
    ImmutableArray<string> ExcludePatterns);

// A single applied version edit reported by DependencyUpdateService.UpdateAsync.
public sealed record DependencyUpdateChange(
    string File,
    string Dependency,
    string OldVersion,
    string NewVersion,
    int Line,
    int Column);

// Top-level result returned by DependencyUpdateService.UpdateAsync and serialized by the CLI.
public sealed record DependencyUpdateResult(
    ImmutableArray<string> ChangedFiles,
    ImmutableArray<DependencyUpdateChange> Changes,
    ImmutableArray<DependencyError> Errors);

// Applies targeted version bumps for OCI artifacts (.bicep, .bicepparam, bicepconfig.json) and
// bicep.version pins. Validates targets against the registry/CDN and prepares all file edits in
// memory before writing sequentially with config cache invalidation on write.
public class DependencyUpdateService(
    IFileExplorer fileExplorer,
    ArtifactReferenceResolver artifactResolver,
    WorkspaceDependencyScanner workspaceScanner,
    IArtifactVersionProvider artifactVersionProvider,
    ICliReleaseProvider cliReleaseProvider,
    IBicepConfigurationManager configurationManager)
{
    public async Task<DependencyUpdateResult> UpdateAsync(
        DependencyUpdateRequest request,
        CancellationToken cancellationToken)
    {
        var scan = workspaceScanner.ScanWorkspace(request.EntryPointUris, request.WorkingDirectoryUri, request.ExcludePatterns);
        if (!scan.ConfigAndLoadErrors.IsEmpty)
        {
            return new([], [], scan.ConfigAndLoadErrors);
        }

        return request.Target switch
        {
            CliDependencyUpdateTarget cliTarget => await UpdateCliPinAsync(scan, cliTarget, request, cancellationToken),
            ArtifactDependencyUpdateTarget artifactTarget => await UpdateArtifactAsync(scan, artifactTarget, request, cancellationToken),
            _ => Failure(DependencyErrorCodes.InvalidInput, $"Unsupported dependency target '{request.Target.GetType().Name}'."),
        };
    }

    private async Task<DependencyUpdateResult> UpdateCliPinAsync(
        WorkspaceDependencyScan scan,
        CliDependencyUpdateTarget target,
        DependencyUpdateRequest request,
        CancellationToken cancellationToken)
    {
        var targetVersion = target.Version;
        if (!SemanticVersion.TryParse(targetVersion, out var targetSemVer) || targetSemVer.ToString() != targetVersion)
        {
            return Failure(DependencyErrorCodes.InvalidInput, $"Target Bicep CLI version '{targetVersion}' must be an exact major.minor.patch version without prerelease or build metadata.");
        }

        if (request.FromVersion is { } from && (!VersionRange.TryParse(from, out var range) || !range.IsExactVersion))
        {
            return Failure(DependencyErrorCodes.InvalidInput, $"The --from value '{from}' must be an exact 'bicep.version' constraint.");
        }

        // Filter by exclusions and optional --from before checking for range constraints so an unrelated range does not block a targeted --from update.
        var candidatePins = scan.CliPinSites
            .Where(pin =>
                !pin.IsExcluded &&
                (request.FromVersion is null ||
                    string.Equals(pin.RawConstraint, request.FromVersion, StringComparison.Ordinal) ||
                    (pin.ExactVersion is { } exact && string.Equals(exact.ToString(), request.FromVersion, StringComparison.Ordinal))))
            .OrderBy(p => p.RelativeFilePath, StringComparer.Ordinal)
            .ToImmutableArray();

        if (candidatePins.IsEmpty)
        {
            return Failure(DependencyErrorCodes.NoMatchingOccurrences, "No matching 'bicep.version' pins found to update.");
        }

        var matchingPins = new List<(DiscoveredCliPinSite Pin, SemanticVersion Version)>();
        foreach (var pin in candidatePins)
        {
            if (pin.ExactVersion is not { } current)
            {
                return Failure(
                    DependencyErrorCodes.NonExactCompilerPin,
                    $"Cannot update non-exact bicep.version constraint '{pin.RawConstraint}' in '{pin.RelativeFilePath}'.",
                    new DependencyLocation(pin.RelativeFilePath, pin.Line, pin.Column));
            }

            var comparison = current.CompareTo(targetSemVer);
            if (request.FromVersion is not null ? comparison != 0 : comparison < 0)
            {
                matchingPins.Add((pin, current));
            }
        }

        if (matchingPins.Count == 0)
        {
            var message = request.FromVersion is not null
                ? $"No 'bicep.version' pins at '{request.FromVersion}' needed to be updated to '{targetVersion}'."
                : $"No 'bicep.version' pins older than '{targetVersion}' matched the update criteria.";
            return Failure(DependencyErrorCodes.NoMatchingOccurrences, message);
        }

        // Verify target exists at the Bicep CLI release feed (or via HEAD fallback for older releases) before writing anything.
        var releaseLookup = await cliReleaseProvider.ListReleasesAsync(cancellationToken);
        if (releaseLookup.Error is not null)
        {
            return new([], [], [releaseLookup.Error]);
        }

        if (!releaseLookup.Releases.Any(r => string.Equals(r.Version, targetVersion, StringComparison.Ordinal)))
        {
            var fallback = await cliReleaseProvider.ReleaseExistsAsync(targetVersion, cancellationToken);
            if (fallback.Error is not null)
            {
                return new([], [], [fallback.Error]);
            }

            if (!fallback.Exists)
            {
                return Failure(DependencyErrorCodes.TargetVersionNotFound, $"Bicep CLI version '{targetVersion}' was not found in published releases.");
            }
        }

        // All pre-write checks passed; prepare all JSONC edits in memory first, then write.
        var plannedWrites = new List<PlannedFileWrite>(matchingPins.Count);

        foreach (var (pin, current) in matchingPins)
        {
            var pinLocation = new DependencyLocation(pin.RelativeFilePath, pin.Line, pin.Column);
            var read = await ReadFileWithEncodingAsync(pin.ConfigFileUri, pinLocation, cancellationToken);
            if (!read.IsSuccess(out var file, out var error))
            {
                return new([], [], [error]);
            }

            var (content, encoding) = file;
            if (content != scan.ConfigContents.GetValueOrDefault(pin.ConfigFileUri))
            {
                return StaleConfig(pinLocation);
            }

            var location = BicepConfigJsonEditor.TryFindBicepVersion(content);
            if (location is null)
            {
                return Failure(
                    DependencyErrorCodes.ConfigReadFailed,
                    $"Could not locate 'bicep.version' string literal in '{pin.RelativeFilePath}'.",
                    pinLocation);
            }

            var updated = BicepConfigJsonEditor.ReplaceStringLiteral(content, location, targetVersion);
            plannedWrites.Add(new(pin.ConfigFileUri, pinLocation, updated, encoding,
                [new(pin.RelativeFilePath, "bicep", current.ToString(), targetVersion, location.Line, location.Column)]));
        }

        return await WritePlannedEditsAsync(plannedWrites, cancellationToken);
    }

    private async Task<DependencyUpdateResult> UpdateArtifactAsync(
        WorkspaceDependencyScan scan,
        ArtifactDependencyUpdateTarget target,
        DependencyUpdateRequest request,
        CancellationToken cancellationToken)
    {
        if (!ResolveArtifactTarget(request.EntryPointUris, target.Reference, request.FromVersion, request.WorkingDirectoryUri, request.ExcludePatterns)
                .IsSuccess(out var resolvedTarget, out var targetError))
        {
            return new([], [], [targetError]);
        }

        if (!SelectArtifactSites(scan, resolvedTarget.CanonicalName, resolvedTarget.Tag, resolvedTarget.SemVer, request.FromVersion)
                .IsSuccess(out var selection, out var selectionError))
        {
            return new([], [], [selectionError]);
        }

        // Verify target tag exists at the OCI registry before writing anything.
        // Every site in selection.Sites shares the same canonical registry/repository.
        var ociReference = selection.OciReference;
        var versionLookup = await artifactVersionProvider.ListVersionsAsync(
            ociReference.Context.Cloud,
            ociReference.Registry,
            ociReference.Repository,
            ociReference.UseOrasSdk,
            resolvedTarget.Tag,
            cancellationToken,
            includePublishedAt: false,
            includeNonComparableTags: true);

        if (versionLookup.Error is not null)
        {
            return new([], [], [versionLookup.Error]);
        }

        if (!versionLookup.Versions.Any(v => string.Equals(v.Version, resolvedTarget.Tag, StringComparison.Ordinal)))
        {
            return Failure(
                DependencyErrorCodes.TargetVersionNotFound,
                $"Version '{resolvedTarget.Tag}' was not found for '{resolvedTarget.CanonicalName}'.");
        }

        // All pre-write checks passed; prepare all file edits in memory first, then write.
        var plannedWrites = new List<PlannedFileWrite>();

        foreach (var fileGroup in selection.Sites.GroupBy(s => s.FileUri))
        {
            var sitesInFile = fileGroup.ToImmutableArray();
            var firstSite = sitesInFile.First();
            var relativePath = firstSite.Occurrence.Location.File;
            var read = await ReadFileWithEncodingAsync(fileGroup.Key, firstSite.Occurrence.Location, cancellationToken);
            if (!read.IsSuccess(out var file, out var error))
            {
                return new([], [], [error]);
            }

            var (content, encoding) = file;
            if (firstSite.SourceFile is null && content != scan.ConfigContents.GetValueOrDefault(fileGroup.Key))
            {
                return StaleConfig(firstSite.Occurrence.Location);
            }

            Result<string, DependencyError> editResult = firstSite switch
            {
                { SourceFile: { } sourceFile } => PlanBicepSourceEdit(relativePath, sitesInFile, content, sourceFile.Text, resolvedTarget.Tag),
                { JsonStringLocation: not null } => PlanJsonConfigEdit(relativePath, sitesInFile, content, resolvedTarget.Tag),
                _ => new(new DependencyError(DependencyErrorCodes.ConfigReadFailed, $"Could not locate extension reference in '{relativePath}'.", firstSite.Occurrence.Location)),
            };

            if (!editResult.IsSuccess(out var updated, out var editError))
            {
                return new([], [], [editError]);
            }

            var changes = ImmutableArray.CreateBuilder<DependencyUpdateChange>(sitesInFile.Length);
            foreach (var site in sitesInFile)
            {
                changes.Add(new(
                    relativePath,
                    resolvedTarget.CanonicalName,
                    site.Occurrence.Version ?? string.Empty,
                    resolvedTarget.Tag,
                    site.Occurrence.Location.Line,
                    site.Occurrence.Location.Column));
            }

            plannedWrites.Add(new(fileGroup.Key, firstSite.Occurrence.Location, updated, encoding, changes.MoveToImmutable()));
        }

        return await WritePlannedEditsAsync(plannedWrites, cancellationToken);
    }

    // Resolves the CLI target string (e.g. `br:registry/repo:tag`, `br/public:...`, or `company::...`)
    // through each entrypoint's effective configuration into a single canonical OCI identity and validated tag
    // (requiring strict SemVer when --from is omitted).
    private Result<ResolvedArtifactTarget, DependencyError> ResolveArtifactTarget(
        ImmutableArray<IOUri> entryPointUris,
        string target,
        string? fromVersion,
        IOUri workingDirectoryUri,
        ImmutableArray<string> excludePatterns)
    {
        // Prefer non-excluded entrypoints so excluding another workspace disambiguates local aliases;
        // if all are excluded, we still need their aliases for included transitive dependencies.
        var isExcluded = WorkspacePathMatcher.CreateExclusionPredicate(excludePatterns);
        var nonExcludedEntryPoints = entryPointUris
            .Where(uri => !isExcluded(WorkspacePathMatcher.GetNormalizedRelativePath(uri, workingDirectoryUri)))
            .ToImmutableArray();
        var resolutionUris = nonExcludedEntryPoints.IsEmpty ? entryPointUris : nonExcludedEntryPoints;

        var resolvedTargets = ImmutableArray.CreateBuilder<OciArtifactReference>();
        string? resolutionError = null;
        foreach (var entryPointUri in resolutionUris)
        {
            // ArtifactType.Module accepts every OCI reference form (br:, oci:, <alias>::, br/<alias>:),
            // including OCI extension references.
            if (artifactResolver.TryResolveModule(entryPointUri, new(target)).IsSuccess(out var resolution, out var errorBuilder))
            {
                if (resolution.Redirect is not null)
                {
                    return new(new DependencyError(DependencyErrorCodes.InvalidInput, $"Target dependency '{target}' is redirected in '{entryPointUri}'."));
                }

                if (resolution.Reference is OciArtifactReference ociRef)
                {
                    resolvedTargets.Add(ociRef);
                }
            }
            else
            {
                resolutionError ??= errorBuilder(DiagnosticBuilder.ForDocumentStart()).Message;
            }
        }

        if (resolvedTargets.Count == 0)
        {
            var message = resolutionError is not null
                ? $"Could not resolve target dependency '{target}': {resolutionError}"
                : $"Could not resolve target dependency '{target}'.";
            return new(new DependencyError(DependencyErrorCodes.InvalidInput, message));
        }

        var distinctTargets = resolvedTargets
            .DistinctBy(WorkspaceDependencyScanner.GetOciCanonicalName, StringComparer.Ordinal)
            .OrderBy(WorkspaceDependencyScanner.GetOciCanonicalName, StringComparer.Ordinal)
            .ToImmutableArray();

        // Reject aliases that resolve to different canonical registries or repositories across entrypoints.
        if (distinctTargets is not [var resolvedTarget])
        {
            var canonicalNames = distinctTargets.Select(WorkspaceDependencyScanner.GetOciCanonicalName);
            return new(new DependencyError(
                DependencyErrorCodes.AmbiguousDependency,
                $"Target dependency '{target}' resolves to multiple artifacts across entrypoints: {string.Join(", ", canonicalNames)}. Pass the canonical 'br:...' reference from 'bicep dependency outdated'."));
        }

        // Digest-pinned targets (@sha256:...) resolve with a null Tag and are out of scope for tag-based updates.
        var targetTag = resolvedTarget.Tag;
        if (string.IsNullOrWhiteSpace(targetTag))
        {
            return new(new DependencyError(
                DependencyErrorCodes.InvalidInput,
                $"Target dependency '{target}' must specify a version tag as '<artifact-ref>:<tag>'."));
        }

        // Only strict SemVer 2.0.0 tags (no leading 'v') can be ordered automatically; opaque tags like 'latest'
        // or 'v1.3.0' require --from so the caller explicitly names the existing tag to replace.
        var targetSemVer = StrictSemVersionHelper.TryParse(targetTag, out var parsedTargetSemVer)
            ? parsedTargetSemVer
            : null;

        if (fromVersion is null && targetSemVer is null)
        {
            return new(new DependencyError(
                DependencyErrorCodes.NonComparableTag,
                $"Target tag '{targetTag}' in '{target}' is not a strict SemVer version, so older occurrences cannot be determined automatically. Pass --from <tag> to replace a specific existing tag."));
        }

        return new(new ResolvedArtifactTarget(
            WorkspaceDependencyScanner.GetOciCanonicalName(resolvedTarget),
            targetTag,
            targetSemVer));
    }

    // Selects eligible occurrences in deterministic source order.
    // Without --from, performs an ordered upgrade (strict SemVer current < target), skipping non-comparable tags.
    // With --from, performs an exact-match migration in any direction, including opaque tags such as 'latest'.
    private static Result<SelectedArtifactSites, DependencyError> SelectArtifactSites(
        WorkspaceDependencyScan scan,
        string canonicalName,
        string targetTag,
        SemVersion? targetSemVer,
        string? fromVersion)
    {
        var candidateSites = scan.ArtifactSites
            .Where(s =>
                !s.IsExcluded &&
                string.Equals(s.CanonicalName, canonicalName, StringComparison.Ordinal) &&
                (fromVersion is null || string.Equals(s.Occurrence.Version, fromVersion, StringComparison.Ordinal)))
            .OrderBy(s => s.Occurrence.Location.File, StringComparer.Ordinal)
            .ThenBy(s => s.Occurrence.Location.Line)
            .ThenBy(s => s.Occurrence.Location.Column)
            .ToImmutableArray();

        ImmutableArray<DiscoveredArtifactSite> matchingSites;
        if (fromVersion is not null)
        {
            matchingSites = candidateSites
                .Where(s =>
                    s.CanReplaceTag &&
                    !string.Equals(s.Occurrence.Version, targetTag, StringComparison.Ordinal))
                .ToImmutableArray();

            if (matchingSites.IsEmpty)
            {
                return new(new DependencyError(
                    DependencyErrorCodes.NoMatchingOccurrences,
                    $"No occurrences of '{canonicalName}' at '{fromVersion}' needed to be updated to '{targetTag}'."));
            }
        }
        else
        {
            if (targetSemVer is null)
            {
                throw new InvalidOperationException($"Expected a comparable SemVer target for '{canonicalName}' when --from is not specified.");
            }

            matchingSites = candidateSites
                .Where(s =>
                    s.Occurrence.Status == DependencyOccurrenceStatus.Checked &&
                    s.Occurrence.Version is not null &&
                    StrictSemVersionHelper.TryParse(s.Occurrence.Version, out var currentSemVer) &&
                    currentSemVer.ComparePrecedenceTo(targetSemVer) < 0)
                .ToImmutableArray();

            if (matchingSites.IsEmpty)
            {
                if (!candidateSites.Any(s => s.Occurrence.Status == DependencyOccurrenceStatus.Checked) &&
                    candidateSites.FirstOrDefault(s => s.IsNonComparableTag) is { } nonComparableSite)
                {
                    return new(new DependencyError(
                        DependencyErrorCodes.NonComparableTag,
                        $"Cannot update non-comparable tag '{nonComparableSite.Occurrence.Version ?? nonComparableSite.Occurrence.Reference}' in '{nonComparableSite.Occurrence.Location.File}' without --from.",
                        nonComparableSite.Occurrence.Location));
                }

                return new(new DependencyError(
                    DependencyErrorCodes.NoMatchingOccurrences,
                    $"No occurrences of '{canonicalName}' older than '{targetTag}' matched the update criteria."));
            }
        }

        if (matchingSites is not [{ OciReference: { } ociReference }, ..])
        {
            throw new InvalidOperationException($"Selected artifact site for '{canonicalName}' is missing an OCI reference.");
        }

        return new(new SelectedArtifactSites(matchingSites, ociReference));
    }

    private static Result<string, DependencyError> PlanJsonConfigEdit(
        string relativePath,
        ImmutableArray<DiscoveredArtifactSite> sitesInFile,
        string content,
        string targetTag)
    {
        var replacements = new List<(JsonStringLiteralLocation Location, string NewValue)>(sitesInFile.Length);
        foreach (var site in sitesInFile)
        {
            if (site.JsonStringLocation is not { } jsonLoc ||
                site.Occurrence.Version is not { } oldVersion ||
                !site.Occurrence.Reference.EndsWith($":{oldVersion}", StringComparison.Ordinal))
            {
                return new(new DependencyError(
                    DependencyErrorCodes.ConfigReadFailed,
                    $"Could not identify an editable tag suffix for the extension in '{relativePath}' at line {site.Occurrence.Location.Line}.",
                    site.Occurrence.Location));
            }

            replacements.Add((jsonLoc, $"{site.Occurrence.Reference[..^oldVersion.Length]}{targetTag}"));
        }

        return new(BicepConfigJsonEditor.ReplaceStringLiterals(content, replacements));
    }

    // Verifies the .bicep / .bicepparam file has not changed since scanning, then splices only the `:oldVersion`
    // suffix in a single forward pass.
    private static Result<string, DependencyError> PlanBicepSourceEdit(
        string relativePath,
        ImmutableArray<DiscoveredArtifactSite> sitesInFile,
        string content,
        string scannedContent,
        string targetTag)
    {
        if (!string.Equals(content, scannedContent, StringComparison.Ordinal))
        {
            return new(new DependencyError(
                DependencyErrorCodes.InvalidInput,
                $"File '{relativePath}' changed since scanning; refusing to apply stale edits.",
                sitesInFile.FirstOrDefault()?.Occurrence.Location));
        }

        var builder = new StringBuilder(content.Length);
        var lastCopiedIndex = 0;

        foreach (var site in sitesInFile)
        {
            if (site.BicepStringLiteral is not { } literal ||
                site.Occurrence.Version is not { } oldVersion ||
                literal.Span.Position < lastCopiedIndex ||
                literal.Span.GetEndPosition() > content.Length)
            {
                return new(new DependencyError(
                    DependencyErrorCodes.InvalidInput,
                    $"Could not locate reference in '{relativePath}' at line {site.Occurrence.Location.Line}.",
                    site.Occurrence.Location));
            }

            var span = literal.Span;
            var currentLiteral = content.AsSpan(span.Position, span.Length);
            var closingDelimiter = literal.IsMultiLineString()
                ? Lexer.MultilineStringSequence
                : LanguageConstants.StringDelimiter;
            var oldSuffix = $":{oldVersion}{closingDelimiter}";
            if (currentLiteral.Length < oldSuffix.Length + closingDelimiter.Length ||
                !currentLiteral.EndsWith(oldSuffix.AsSpan(), StringComparison.Ordinal))
            {
                return new(new DependencyError(
                    DependencyErrorCodes.InvalidInput,
                    $"Could not safely update version ':{oldVersion}' in '{relativePath}' at line {site.Occurrence.Location.Line} because the literal does not end with an unescaped ':{oldVersion}' suffix.",
                    site.Occurrence.Location));
            }

            var suffixStart = span.GetEndPosition() - oldSuffix.Length;
            builder.Append(content.AsSpan(lastCopiedIndex, suffixStart - lastCopiedIndex));
            builder.Append(':');
            builder.Append(targetTag);
            builder.Append(closingDelimiter);
            lastCopiedIndex = span.GetEndPosition();
        }

        builder.Append(content.AsSpan(lastCopiedIndex));
        return new(builder.ToString());
    }

    private async Task<Result<(string Content, Encoding Encoding), DependencyError>> ReadFileWithEncodingAsync(
        IOUri fileUri, DependencyLocation location, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = new StreamReader(fileExplorer.GetFile(fileUri).OpenRead(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);
            var content = await reader.ReadToEndAsync(cancellationToken);
            return new((content, reader.CurrentEncoding));
        }
        catch (Exception exception) when (exception.IsFileSystemException())
        {
            return new(new DependencyError(DependencyErrorCodes.FileReadFailed, $"Could not read '{location.File}': {exception.Message}", location));
        }
    }

    private async Task<DependencyUpdateResult> WritePlannedEditsAsync(List<PlannedFileWrite> plannedWrites, CancellationToken cancellationToken)
    {
        var files = ImmutableArray.CreateBuilder<string>(plannedWrites.Count);
        var changes = ImmutableArray.CreateBuilder<DependencyUpdateChange>();
        foreach (var write in plannedWrites)
        {
            try
            {
                await fileExplorer.GetFile(write.FileUri).ReplaceContentsAsync(async (stream, token) =>
                {
                    await using var writer = new StreamWriter(stream, write.Encoding, leaveOpen: true);
                    await writer.WriteAsync(write.UpdatedContent.AsMemory(), token);
                }, cancellationToken);
            }
            catch (Exception exception) when (exception.IsFileSystemException())
            {
                var error = new DependencyError(DependencyErrorCodes.FileWriteFailed, $"Could not write '{write.Location.File}': {exception.Message}", write.Location);
                return new(files.ToImmutable(), changes.ToImmutable(), [error]);
            }

            files.Add(write.Location.File);
            changes.AddRange(write.Changes);
            configurationManager.InvalidateFile(write.FileUri);
        }

        return new(files.MoveToImmutable(), changes.ToImmutable(), []);
    }

    private static DependencyUpdateResult StaleConfig(DependencyLocation location)
        => Failure(DependencyErrorCodes.ConfigReadFailed, $"File '{location.File}' changed since scanning; refusing to apply stale edits.", location);

    private static DependencyUpdateResult Failure(string code, string message, DependencyLocation? location = null)
        => new([], [], [new DependencyError(code, message, location)]);

    private sealed record ResolvedArtifactTarget(
        string CanonicalName,
        string Tag,
        SemVersion? SemVer);

    private sealed record SelectedArtifactSites(
        ImmutableArray<DiscoveredArtifactSite> Sites,
        OciArtifactReference OciReference);

    private sealed record PlannedFileWrite(
        IOUri FileUri,
        DependencyLocation Location,
        string UpdatedContent,
        Encoding Encoding,
        ImmutableArray<DependencyUpdateChange> Changes);
}
