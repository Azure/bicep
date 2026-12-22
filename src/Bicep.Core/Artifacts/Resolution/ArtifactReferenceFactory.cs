// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Diagnostics;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Features;
using Bicep.Core.SourceGraph;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

/// <remarks>
/// A reference is created in this order:
/// <list type="number">
///   <item>parse the text into an <see cref="ArtifactAddress"/>;</item>
///   <item>resolve local spellings (relative paths, <c>file:</c> and file aliases) through <see cref="LocalPathResolver"/>;</item>
///   <item>expand scheme-qualified aliases through <c>moduleAliases</c>, and artifact aliases through <c>artifacts.aliases</c>
///   and the predefined aliases. The two never fall back to each other;</item>
///   <item>parse the fully qualified body with the parser for the scheme.</item>
/// </list>
/// Redirects (including <c>moduleAliasesMock</c>) are not applied here; they only change what the compiler loads.
/// Registries do not parse references; they only operate on created references.
/// </remarks>
public sealed class ArtifactReferenceFactory : IArtifactReferenceFactory
{
    // Schemes that are only recognized when the "artifactAliasesAndRedirects" experimental feature is enabled.
    private static readonly ImmutableHashSet<string> ExperimentalSchemes = [ArtifactSchemes.Oci, ArtifactSchemes.File];

    private readonly ImmutableArray<string> allSchemes;
    private readonly ImmutableArray<string> stableSchemes;
    private readonly IBicepConfigurationManager configurationManager;
    private readonly IFeatureProviderFactory featureProviderFactory;
    private readonly IRemoteArtifactContextFactory remoteArtifactContextFactory;
    private readonly LocalPathResolver localPathResolver;

    public ArtifactReferenceFactory(
        IEnumerable<IRemoteArtifactRegistry> registries,
        IBicepConfigurationManager configurationManager,
        IFeatureProviderFactory featureProviderFactory,
        IRemoteArtifactContextFactory remoteArtifactContextFactory,
        LocalPathResolver localPathResolver)
    {
        this.allSchemes = [.. registries.SelectMany(registry => registry.Schemes).Append(ArtifactSchemes.File).Distinct().OrderBy(scheme => scheme, StringComparer.Ordinal)];
        this.stableSchemes = [.. this.allSchemes.Where(scheme => !ExperimentalSchemes.Contains(scheme))];
        this.configurationManager = configurationManager;
        this.featureProviderFactory = featureProviderFactory;
        this.remoteArtifactContextFactory = remoteArtifactContextFactory;
        this.localPathResolver = localPathResolver;
    }

    public ResultWithDiagnosticBuilder<ArtifactReference> TryCreateModuleReference(IOUri referencingUri, string referenceText) =>
        this.TryCreateReference(referencingUri, ArtifactType.Module, referenceText);

    public ResultWithDiagnosticBuilder<ArtifactReference> TryCreateExtensionReference(IOUri referencingUri, string referenceText) =>
        this.TryCreateReference(referencingUri, ArtifactType.Extension, referenceText);

    public ResultWithDiagnosticBuilder<LocalArtifactReference> TryCreateAuxiliaryFileReference(IOUri referencingUri, string referenceText) =>
        this.localPathResolver.TryResolveAuxiliaryPath(referencingUri, referenceText)
            .Transform(path => path.TryGetFile())
            .Transform(file => new LocalArtifactReference(ArtifactType.AuxiliaryFile, file, referenceText));

    private ResultWithDiagnosticBuilder<ArtifactReference> TryCreateReference(IOUri referencingUri, ArtifactType artifactType, string referenceText) =>
        ArtifactAddress.Parse(referenceText) switch
        {
            // Bare paths don't require a known module extension, so that existing references keep working.
            ArtifactAddress.Path path => this.TryCreateFromPath(referencingUri, artifactType, path.Text, referenceText, requireKnownModuleExtension: false),
            ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.File, Body: var body } when this.IsArtifactAliasesAndRedirectsEnabled(referencingUri) =>
                this.TryCreateFromPath(referencingUri, artifactType, body, referenceText, requireKnownModuleExtension: true),
            ArtifactAddress.SchemeQualified schemeQualified => this.TryCreateFromScheme(referencingUri, artifactType, schemeQualified.Scheme, schemeQualified.Body, aliasContext: null),
            ArtifactAddress.SchemeAndAliasQualified schemeAndAliasQualified => this.TryCreateFromSchemeAndAlias(referencingUri, artifactType, schemeAndAliasQualified),
            ArtifactAddress.AliasQualified aliasQualified when this.IsArtifactAliasesAndRedirectsEnabled(referencingUri) => this.TryCreateFromAlias(referencingUri, artifactType, aliasQualified),
            // Without the experimental feature, "<alias>::<body>" is resolved as the scheme "<alias>" followed by the body
            // ":<body>", which is never valid.
            ArtifactAddress.AliasQualified aliasQualified => this.TryCreateFromScheme(referencingUri, artifactType, aliasQualified.Alias, $":{aliasQualified.Body}", aliasContext: null),
            var address => throw new UnreachableException($"Unexpected artifact address type '{address.GetType().Name}'."),
        };

    private ResultWithDiagnosticBuilder<ArtifactReference> TryCreateFromPath(IOUri referencingUri, ArtifactType artifactType, string path, string sourceText, bool requireKnownModuleExtension)
    {
        if (!referencingUri.IsFile)
        {
            if (!RelativePath.TryCreate(path).IsSuccess(out _, out var pathFailureBuilder))
            {
                return new(pathFailureBuilder);
            }

            // Relative paths can only be resolved from files on disk, not from in-memory files such as snippets or archived sources.
            return new(x => x.ErrorOccurredReadingFile(new FileNotFoundException().Message));
        }

        return this.localPathResolver.TryResolveRelativePath(referencingUri, path).Transform(anchoredPath => this.TryCreateLocalReference(anchoredPath, artifactType, sourceText, requireKnownModuleExtension));
    }

    private ResultWithDiagnosticBuilder<ArtifactReference> TryCreateLocalReference(AnchoredPath path, ArtifactType artifactType, string sourceText, bool requireKnownModuleExtension)
    {
        if (!path.TryGetFile().IsSuccess(out var file, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        if (requireKnownModuleExtension &&
            artifactType == ArtifactType.Module &&
            !(file.Uri.HasBicepExtension() || file.Uri.HasBicepParamExtension() || file.Uri.HasArmTemplateLikeExtension()))
        {
            return new(x => x.LocalModuleFileExtensionNotSupported(sourceText));
        }

        return new(new LocalArtifactReference(artifactType, file, sourceText));
    }

    /// <summary>
    /// Expands an artifact alias (<c>&lt;alias&gt;::</c>) through <c>artifacts.aliases</c> or the predefined aliases, using the
    /// configuration of the referencing file.
    /// </summary>
    private ResultWithDiagnosticBuilder<ArtifactReference> TryCreateFromAlias(IOUri referencingUri, ArtifactType artifactType, ArtifactAddress.AliasQualified address)
    {
        if (!this.GetConfiguration(referencingUri).Artifacts.TryGetAlias(address.Alias).IsSuccess(out var alias, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        var body = address.Body;

        switch (alias)
        {
            case OciArtifactAlias ociAlias:
                string unqualifiedReference;
                if (body.Length == 0)
                {
                    return new(x => x.ArtifactAliasPathMissing(address.Text, alias.Name, versionOnly: false));
                }
                else if (body[0] is ':' or '@')
                {
                    // The "storage:::1.0.0" form: the alias names the complete repository and the body only the tag or digest.
                    if (ociAlias.RepositoryPrefix is null)
                    {
                        return new(x => x.ArtifactAliasPathMissing(address.Text, alias.Name, versionOnly: true));
                    }

                    unqualifiedReference = $"{ociAlias.Registry}/{ociAlias.RepositoryPrefix}{body}";
                }
                else
                {
                    unqualifiedReference = ociAlias.RepositoryPrefix is null
                        ? $"{ociAlias.Registry}/{body}"
                        : $"{ociAlias.Registry}/{ociAlias.RepositoryPrefix}/{body}";
                }

                return this.TryCreateFromScheme(referencingUri, artifactType, ArtifactSchemes.Oci, unqualifiedReference, aliasContext: alias.Name);

            case TemplateSpecArtifactAlias templateSpecAlias:
                if (artifactType != ArtifactType.Module)
                {
                    return new(x => x.UnsupportedArtifactType(artifactType));
                }

                if (body.Length == 0 || body[0] == ':')
                {
                    return new(x => x.ArtifactAliasPathMissing(address.Text, alias.Name, versionOnly: false));
                }

                return this.TryCreateFromScheme(referencingUri, artifactType, ArtifactSchemes.TemplateSpecs, $"{templateSpecAlias.SubscriptionId}/{templateSpecAlias.ResourceGroup}/{body}", aliasContext: alias.Name);

            case FileArtifactAlias fileAlias:
                if (body.Length == 0)
                {
                    return new(x => x.ArtifactAliasPathMissing(address.Text, alias.Name, versionOnly: false));
                }

                return this.localPathResolver.TryResolveFileAlias(fileAlias, body)
                    .Transform(path => this.TryCreateLocalReference(path, artifactType, address.Text, requireKnownModuleExtension: true));

            default:
                throw new UnreachableException($"Unexpected artifact alias type '{alias.GetType().Name}'.");
        }
    }

    private ResultWithDiagnosticBuilder<ArtifactReference> TryCreateFromSchemeAndAlias(IOUri referencingUri, ArtifactType artifactType, ArtifactAddress.SchemeAndAliasQualified address)
    {
        if (!this.GetSupportedSchemes(referencingUri).Contains(address.Scheme))
        {
            // Reported the same way as a fully qualified reference with an unsupported scheme.
            return this.TryCreateFromScheme(referencingUri, artifactType, address.Scheme, address.Body, aliasContext: null);
        }

        if (address.Scheme is not (ArtifactSchemes.Br or ArtifactSchemes.TemplateSpecs))
        {
            return new(x => x.SchemeQualifiedAliasNotSupported(address.Scheme));
        }

        // Scheme-qualified aliases only support modules.
        if (artifactType != ArtifactType.Module)
        {
            return new(x => x.UnsupportedArtifactType(artifactType));
        }

        // Expanded through moduleAliases into the fully qualified body for the scheme.
        var moduleAliases = this.GetConfiguration(referencingUri).ModuleAliases;
        var aliasResult = address.Scheme == ArtifactSchemes.Br
            ? moduleAliases.TryGetOciArtifactModuleAlias(address.Alias).Transform(alias => alias.ToString())
            : moduleAliases.TryGetTemplateSpecModuleAlias(address.Alias).Transform(alias => alias.ToString());

        if (!aliasResult.IsSuccess(out var aliasPrefix, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        return this.TryCreateFromScheme(referencingUri, artifactType, address.Scheme, $"{aliasPrefix}/{address.Body}", aliasContext: address.Alias);
    }

    private ResultWithDiagnosticBuilder<ArtifactReference> TryCreateFromScheme(IOUri referencingUri, ArtifactType artifactType, string scheme, string body, string? aliasContext)
    {
        if (scheme == OciArtifactReferenceFacts.MockedScheme)
        {
            return new(x => x.ModuleReferenceSchemeBrFsNotSupported());
        }

        var supportedSchemes = this.GetSupportedSchemes(referencingUri);
        if (!supportedSchemes.Contains(scheme))
        {
            return new(x => x.UnknownModuleReferenceScheme(scheme, supportedSchemes));
        }

        switch (scheme)
        {
            case ArtifactSchemes.Br:
            case ArtifactSchemes.Oci:
                return this.remoteArtifactContextFactory.GetOciArtifactContext(referencingUri)
                    .Transform(context => OciArtifactReference.TryParse(context, artifactType, aliasContext, scheme, body))
                    .Transform(x => (ArtifactReference)x);
            case ArtifactSchemes.TemplateSpecs:
                if (artifactType != ArtifactType.Module)
                {
                    return new(x => x.UnsupportedArtifactType(artifactType));
                }

                return this.remoteArtifactContextFactory.GetTemplateSpecArtifactContext(referencingUri)
                    .Transform(context => TemplateSpecArtifactReference.TryParse(context, aliasContext, body))
                    .Transform(x => (ArtifactReference)x);
            case ArtifactSchemes.File:
                throw new UnreachableException("file: references are resolved as local paths.");
            default:
                return new(x => x.UnknownModuleReferenceScheme(scheme, supportedSchemes));
        }
    }

    private IBicepConfiguration GetConfiguration(IOUri referencingUri) => this.configurationManager.GetEffectiveConfiguration(referencingUri);

    private ImmutableArray<string> GetSupportedSchemes(IOUri referencingUri) =>
        this.IsArtifactAliasesAndRedirectsEnabled(referencingUri) ? this.allSchemes : this.stableSchemes;

    private bool IsArtifactAliasesAndRedirectsEnabled(IOUri referencingUri) =>
        this.featureProviderFactory.GetFeatureProvider(referencingUri).ArtifactAliasesAndRedirectsEnabled;
}
