// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Navigation;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.SemanticVersioning;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Dependencies;

// Offline workspace scanner: merges entry-point source graphs and collects remote artifact sites,
// bicep.version CLI pins, and config/load errors without making any network calls.
// Shared by DependencyDiscoveryService (`outdated`) and DependencyUpdateService (`update`).
public class WorkspaceDependencyScanner(
    IFileExplorer fileExplorer,
    ArtifactReferenceResolver referenceResolver,
    IRemoteArtifactRestorer artifactRestorer,
    ISourceFileFactory sourceFileFactory,
    BicepEnvironmentSettings environmentSettings,
    IBicepConfigurationManager configurationManager)
{
    // Merges entry-point graphs and collects all artifact sites, bicep.version pins, and errors locally.
    public WorkspaceDependencyScan ScanWorkspace(
        ImmutableArray<IOUri> entryPointUris,
        IOUri workingDirectoryUri,
        ImmutableArray<string> excludePatterns)
    {
        var isExcluded = WorkspacePathMatcher.CreateExclusionPredicate(excludePatterns);
        var configContents = ImmutableDictionary.CreateBuilder<IOUri, string?>();
        var diagnostics = new ScanDiagnostics(workingDirectoryUri, FindBicepVersion);
        var (reachableFiles, artifacts, implicitExtensions) = BuildWorkspaceGraph(entryPointUris, diagnostics);
        var cliPins = new Dictionary<IOUri, DiscoveredCliPinSite>();
        var configExtensions = new Dictionary<(IOUri ConfigUri, string Alias), (string Value, ArtifactDependency? Dependency)>();
        var extensionsByFile = new Dictionary<IOUri, ExtensionsConfiguration>();

        // Pass 1: collect bicepconfig.json diagnostics, bicep.version pins, and implicit extensions declared in config.
        foreach (var sourceFile in reachableFiles)
        {
            var uri = sourceFile.FileHandle.Uri;
            var chain = configurationManager.GetConfigurationChain(uri);
            var config = chain.GetEffectiveConfiguration();
            extensionsByFile[uri] = config.Extensions;
            diagnostics.RecordConfigErrors(chain);

            if (config.Compiler is { Version: { } range, DeclaringConfigUri: { } declaringUri } && !cliPins.ContainsKey(declaringUri))
            {
                var path = diagnostics.GetRelativePath(declaringUri);
                var pin = FindBicepVersion(declaringUri);
                cliPins.Add(declaringUri, new(
                    declaringUri, path, isExcluded(path), pin?.Value ?? range.ToString(), range,
                    pin?.Line ?? 1, pin?.Column ?? 1));
            }

            if (!implicitExtensions.TryGetValue(uri, out var extensions))
            {
                continue;
            }

            // Implicit extensions come from bicepconfig.json (no .bicep syntax node), so errors point to the config file.
            foreach (var (name, dependency) in extensions)
            {
                if (dependency is ArtifactDependency.Failed failed)
                {
                    var errorUri = config.Extensions.TryGetExtensionSource(name).TryUnwrap()?.DeclaringConfigUri ?? uri;
                    diagnostics.RecordFileError(errorUri, failed.Error(DiagnosticBuilder.ForPosition(TextSpan.Nil)).Message);
                }

                if (dependency is not null)
                {
                    AddConfigExtension(config.Extensions, name, dependency);
                }
            }
        }

        // Pass 2: collect explicit artifact references declared in .bicep syntax (modules, extensions, tests).
        var sites = ImmutableArray.CreateBuilder<DiscoveredArtifactSite>();
        foreach (var (syntax, dependency) in artifacts)
        {
            var sourceFile = dependency.ReferencingFile;

            if (dependency is ArtifactDependency.Failed failed)
            {
                var errorLocation = diagnostics.RecordReferenceError(sourceFile, syntax, failed.Error);
                if (syntax is ExtensionDeclarationSyntax { SpecificationString: IdentifierSyntax failedIdentifier })
                {
                    AddConfigExtension(extensionsByFile[sourceFile.FileHandle.Uri], failedIdentifier.IdentifierName, failed);
                }
                else if (CreateFailedArtifactSite(syntax, failed, errorLocation, isExcluded) is { } failedSite)
                {
                    sites.Add(failedSite);
                }
                continue;
            }

            // `extension <alias>` declares its OCI reference in bicepconfig.json, not in the .bicep file.
            if (syntax is ExtensionDeclarationSyntax { SpecificationString: IdentifierSyntax identifier })
            {
                AddConfigExtension(extensionsByFile[sourceFile.FileHandle.Uri], identifier.IdentifierName, dependency);
                continue;
            }

            if (dependency.Reference is not RemoteArtifactReference remoteRef ||
                syntax.Path is not StringSyntax pathSyntax ||
                pathSyntax.TryGetLiteralValue() is not { } rawReference)
            {
                continue;
            }

            var location = diagnostics.GetLocation(sourceFile, pathSyntax.Span);
            var forceUnsupportedReason = syntax is TestDeclarationSyntax
                ? DependencyUnsupportedReasons.ReferenceKindNotSupported
                : null;
            sites.Add(CreateArtifactSite(
                sourceFile.FileHandle.Uri,
                location,
                isExcluded(location.File),
                rawReference,
                remoteRef,
                pathSyntax,
                jsonStringLocation: null,
                forceUnsupportedReason,
                sourceFile));
        }

        foreach (var ((uri, alias), (entryValue, dependency)) in configExtensions)
        {
            if (dependency is { Reference: LocalArtifactReference } and not ArtifactDependency.Failed)
            {
                continue;
            }

            var path = diagnostics.GetRelativePath(uri);
            var value = ReadConfig(uri) is { } text ? BicepConfigJsonEditor.TryFindExtensionEntry(text, alias) : null;
            var rawReference = value?.Value ?? entryValue;
            var location = new DependencyLocation(path, value?.Line ?? 1, value?.Column ?? 1);
            if (dependency is null)
            {
                diagnostics.RecordAmbiguousExtension(alias, rawReference, location);
            }
            else if (dependency is ArtifactDependency.Failed failed)
            {
                if (failed.Reference is not RemoteArtifactReference && !IsRemoteArtifactReferenceText(rawReference))
                {
                    continue;
                }

                var (name, version) = GetReferenceIdentity(failed.Reference) ?? ExtractFailedReferenceIdentity(rawReference);
                sites.Add(new(
                    uri,
                    isExcluded(path),
                    ArtifactDependencyType.Extension,
                    name,
                    new DependencyOccurrence(location, rawReference, version, DependencyOccurrenceStatus.Error),
                    JsonStringLocation: value,
                    OciReference: failed.Reference as OciArtifactReference));
            }
            else if (dependency.Reference is RemoteArtifactReference reference)
            {
                sites.Add(CreateArtifactSite(
                    uri, location, isExcluded(path), rawReference, reference,
                    bicepStringLiteral: null, jsonStringLocation: value, forceUnsupportedReason: null));
            }
        }

        return new(sites.ToImmutable(), [.. cliPins.Values], diagnostics.Errors, configContents.ToImmutable());

        // Local helpers for ScanWorkspace.
        string? ReadConfig(IOUri uri) =>
            configContents.GetOrAdd(uri, key => fileExplorer.GetFile(key).TryReadAllText().TryUnwrap());

        JsonStringLiteralLocation? FindBicepVersion(IOUri uri) =>
            ReadConfig(uri) is { } text ? BicepConfigJsonEditor.TryFindBicepVersion(text) : null;

        void AddConfigExtension(ExtensionsConfiguration extensions, string alias, ArtifactDependency dependency)
        {
            if (extensions.TryGetExtensionSource(alias).TryUnwrap() is not { BuiltIn: false, DeclaringConfigUri: { } uri } entry)
            {
                return;
            }

            // An inherited declaration has one editable literal, but each project resolves its own aliases.
            // Once two resolutions disagree, no later use can make the declaration safe to edit.
            var key = (uri, alias);
            if (!configExtensions.TryGetValue(key, out var existing))
            {
                configExtensions.Add(key, (entry.Value, dependency));
            }
            else if (existing.Dependency is { } previous && !SameTarget(previous.Reference, dependency.Reference))
            {
                configExtensions[key] = (entry.Value, null);
            }
        }

        static bool SameTarget(ArtifactReference? first, ArtifactReference? second) => (first, second) switch
        {
            (OciArtifactReference a, OciArtifactReference b) => a.AddressComponents.Equals(b.AddressComponents),
            (LocalArtifactReference, LocalArtifactReference) => true,
            _ => Equals(first, second),
        };
    }

    // SourceFileGroupingBuilder.Build follows one entry point at a time. Merge the graphs for the workspace scan
    // without restoring remote artifacts or creating a compilation.
    private (ImmutableArray<BicepSourceFile> Files,
        Dictionary<IArtifactReferenceSyntax, ArtifactDependency> Artifacts,
        Dictionary<IOUri, ImmutableHashSet<ImplicitExtension>> ImplicitExtensions)
        BuildWorkspaceGraph(ImmutableArray<IOUri> entryPointUris, ScanDiagnostics diagnostics)
    {
        var workspace = new ActiveSourceFileSet();
        var artifacts = new Dictionary<IArtifactReferenceSyntax, ArtifactDependency>();
        var implicitExtensions = new Dictionary<IOUri, ImmutableHashSet<ImplicitExtension>>();
        var reportedFailedSourceUris = new HashSet<IOUri>();

        foreach (var entryUri in entryPointUris.Distinct())
        {
            SourceFileGrouping grouping;
            try
            {
                grouping = SourceFileGroupingBuilder.Build(
                    fileExplorer, referenceResolver, artifactRestorer, workspace, sourceFileFactory, environmentSettings, entryUri);
            }
            catch (DiagnosticException ex)
            {
                diagnostics.RecordFileError(entryUri, ex.Diagnostic.Message);
                continue;
            }

            // Reuse the same syntax nodes for shared modules so we count each artifact reference only once.
            workspace.UpsertSourceFiles(grouping.SourceFiles);
            foreach (var (sourceFile, extensions) in grouping.ImplicitExtensions)
            {
                implicitExtensions[sourceFile.FileHandle.Uri] = extensions;
            }

            // Report load errors at the module reference first. Only fall back to line 1 of the failed file
            // if we haven't already reported the error for that URI.
            foreach (var (syntax, dependency) in grouping.ArtifactLookup)
            {
                artifacts.TryAdd(syntax, dependency);
                if (dependency is ArtifactDependency.Loaded { Artifact: ModuleArtifact module } &&
                    grouping.SourceFileLookup.TryGetValue(module.EntryPoint.Uri, out var fileResult) &&
                    !fileResult.IsSuccess(out _, out var errorBuilder))
                {
                    reportedFailedSourceUris.Add(module.EntryPoint.Uri);
                    diagnostics.RecordReferenceError(dependency.ReferencingFile, syntax, errorBuilder);
                }
            }

            foreach (var (fileUri, fileResult) in grouping.SourceFileLookup)
            {
                if (!fileResult.IsSuccess(out _, out var errorBuilder) && reportedFailedSourceUris.Add(fileUri))
                {
                    diagnostics.RecordFileError(fileUri, errorBuilder(DiagnosticBuilder.ForPosition(TextSpan.Nil)).Message);
                }
            }
        }

        // Keep the config scan in a stable order regardless of entry point order or current culture.
        var files = workspace.OfType<BicepSourceFile>().OrderBy(f => f.FileHandle.Uri.Path, StringComparer.Ordinal);
        return ([.. files], artifacts, implicitExtensions);
    }

    // Collects deduplicated scan errors and converts file URIs / spans to relative 1-based DependencyLocations.
    private sealed class ScanDiagnostics(IOUri workingDirectoryUri, Func<IOUri, JsonStringLiteralLocation?> findBicepVersion)
    {
        private readonly ImmutableArray<DependencyError>.Builder errors = ImmutableArray.CreateBuilder<DependencyError>();
        // Multiple reachable files often share a bicepconfig.json chain, so deduplicate repeated diagnostics.
        private readonly HashSet<(string Code, string Message, string? File, int? Line)> seenErrors = [];

        public ImmutableArray<DependencyError> Errors => errors.ToImmutable();

        public string GetRelativePath(IOUri uri) =>
            WorkspacePathMatcher.GetNormalizedRelativePath(uri, workingDirectoryUri);

        public DependencyLocation GetLocation(BicepSourceFile sourceFile, TextSpan span)
        {
            var (line, column) = TextCoordinateConverter.GetPosition(sourceFile.LineStarts, span.Position);
            return new(GetRelativePath(sourceFile.FileHandle.Uri), line + 1, column + 1);
        }

        public DependencyLocation RecordReferenceError(
            BicepSourceFile sourceFile,
            IArtifactReferenceSyntax syntax,
            DiagnosticBuilder.DiagnosticBuilderDelegate error)
        {
            var span = syntax.Path?.Span ?? (syntax as SyntaxBase)?.Span ?? TextSpan.Nil;
            var location = GetLocation(sourceFile, span);
            AddError(DependencyErrorCodes.InvalidInput, error(DiagnosticBuilder.ForPosition(span)).Message, location);
            return location;
        }

        public void RecordFileError(IOUri uri, string message) =>
            AddError(DependencyErrorCodes.InvalidInput, message, new(GetRelativePath(uri), 1, 1));

        public void RecordAmbiguousExtension(string alias, string reference, DependencyLocation location) =>
            AddError(DependencyErrorCodes.AmbiguousDependency,
                $"Extension '{alias}' resolves '{reference}' to different targets in projects that share this declaration.", location);

        private static readonly ConfigurationPropertyPath BicepVersionPropertyPath =
            ConfigurationPropertyPath.Create(BicepConfiguration.CompilerKey, "version");

        public void RecordConfigErrors(IBicepConfigurationChain chain)
        {
            foreach (var entry in chain.Diagnostics)
            {
                if (entry.File is not { } uri)
                {
                    if (entry.CausedFallback)
                    {
                        AddError(DependencyErrorCodes.ConfigReadFailed, entry.Diagnostic.Message, null);
                    }
                    continue;
                }

                if (!entry.CausedFallback && entry.Diagnostic.Level != DiagnosticLevel.Error)
                {
                    continue;
                }

                var isVersionError = entry.PropertyPath == BicepVersionPropertyPath;
                var code = isVersionError ? DependencyErrorCodes.BicepVersionInvalid : DependencyErrorCodes.ConfigReadFailed;
                var version = isVersionError ? findBicepVersion(uri) : null;
                AddError(code, entry.Diagnostic.Message, new(GetRelativePath(uri), version?.Line ?? 1, version?.Column ?? 1));
            }
        }

        private void AddError(string code, string message, DependencyLocation? location)
        {
            if (seenErrors.Add((code, message, location?.File, location?.Line)))
            {
                errors.Add(new DependencyError(code, message, location));
            }
        }
    }

    // Remote references that fail to parse/resolve still appear in dependencies[] with status=error so callers
    // (e.g. Dependabot) don't silently miss broken external pins; broken local file paths belong only in errors[].
    private static DiscoveredArtifactSite? CreateFailedArtifactSite(
        IArtifactReferenceSyntax syntax,
        ArtifactDependency.Failed failed,
        DependencyLocation location,
        Func<string, bool> isExcluded)
    {
        if (syntax.Path is not StringSyntax path ||
            path.TryGetLiteralValue() is not { } rawReference ||
            (failed.Reference is not RemoteArtifactReference && !IsRemoteArtifactReferenceText(rawReference)))
        {
            return null;
        }

        var dependencyType = syntax is ExtensionDeclarationSyntax
            ? ArtifactDependencyType.Extension
            : ArtifactDependencyType.Module;
        var (name, version) = GetReferenceIdentity(failed.Reference) ?? ExtractFailedReferenceIdentity(rawReference);
        return new(
            failed.ReferencingFile.FileHandle.Uri,
            isExcluded(location.File),
            dependencyType,
            name,
            new DependencyOccurrence(location, rawReference, version, DependencyOccurrenceStatus.Error),
            BicepStringLiteral: path,
            OciReference: failed.Reference as OciArtifactReference,
            SourceFile: failed.ReferencingFile);
    }

    // Classifies a resolved remote reference as Checked (SemVer OCI tag) or Unsupported and records its edit location.
    private static DiscoveredArtifactSite CreateArtifactSite(
        IOUri fileUri,
        DependencyLocation location,
        bool isExcluded,
        string rawReference,
        RemoteArtifactReference remoteRef,
        StringSyntax? bicepStringLiteral,
        JsonStringLiteralLocation? jsonStringLocation,
        string? forceUnsupportedReason,
        BicepSourceFile? sourceFile = null)
    {
        var (name, version) = GetReferenceIdentity(remoteRef) ?? (remoteRef.FullyQualifiedReference, null);
        var reason = forceUnsupportedReason ?? remoteRef switch
        {
            OciArtifactReference { Digest: not null } => DependencyUnsupportedReasons.DigestReference,
            OciArtifactReference oci when !StrictSemVersionHelper.TryParse(oci.Tag, out _) =>
                DependencyUnsupportedReasons.NonComparableTag,
            OciArtifactReference => null,
            TemplateSpecArtifactReference => DependencyUnsupportedReasons.TemplateSpec,
            _ => DependencyUnsupportedReasons.ReferenceKindNotSupported,
        };

        var dependencyType = remoteRef is OciArtifactReference { Type: ArtifactType.Extension }
            ? ArtifactDependencyType.Extension
            : ArtifactDependencyType.Module;
        var status = reason is null ? DependencyOccurrenceStatus.Checked : DependencyOccurrenceStatus.Unsupported;

        return new(
            fileUri,
            isExcluded,
            dependencyType,
            name,
            new DependencyOccurrence(location, rawReference, version, status, reason),
            bicepStringLiteral,
            jsonStringLocation,
            remoteRef as OciArtifactReference,
            sourceFile);
    }

    // Fallback check for failed references with no parsed ArtifactReference, distinguishing remote syntax from local paths.
    public static bool IsRemoteArtifactReferenceText(string rawReference)
        => ArtifactAddress.Parse(rawReference) switch
        {
            ArtifactAddress.AliasQualified => true,
            ArtifactAddress.SchemeQualified { Scheme: var scheme } => ArtifactSchemes.IsRegistryScheme(scheme),
            ArtifactAddress.SchemeAndAliasQualified { Scheme: var scheme } => ArtifactSchemes.IsRegistryScheme(scheme),
            _ => false,
        };

    public static string GetOciCanonicalName(OciArtifactReference ociReference)
        => $"br:{ociReference.Registry}/{ociReference.Repository}";

    // Extracts the canonical dependency name (br:... or ts:...) and pinned tag/version from a parsed reference.
    private static (string Name, string? Version)? GetReferenceIdentity(ArtifactReference? reference)
        => reference switch
        {
            OciArtifactReference oci => (GetOciCanonicalName(oci), oci.Tag),
            TemplateSpecArtifactReference ts => ($"ts:{ts.SubscriptionId}/{ts.ResourceGroupName}/{ts.TemplateSpecName}", ts.Version),
            _ => null,
        };

    // Best-effort split of an unparsed failed reference into (name, version) for Error occurrence reporting.
    private static (string Name, string? Version) ExtractFailedReferenceIdentity(string rawReference)
    {
        var atIndex = rawReference.IndexOf('@');
        if (atIndex > 0)
        {
            return (rawReference[..atIndex], null);
        }

        var firstColon = rawReference.IndexOf(':');
        var lastColon = rawReference.LastIndexOf(':');
        var lastSlash = rawReference.LastIndexOf('/');
        if (firstColon >= 0 && lastColon > firstColon && lastColon > lastSlash && lastColon < rawReference.Length - 1)
        {
            return (rawReference[..lastColon], rawReference[(lastColon + 1)..]);
        }

        return (rawReference, null);
    }
}
