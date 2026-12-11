// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Features;
using Bicep.Core.SourceGraph;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

/// <summary>
/// Resolves a reference that names a location on disk: a relative path, <c>file:&lt;path&gt;</c> or
/// <c>&lt;fileAlias&gt;::&lt;path&gt;</c>. It only resolves; whether the location must be a file or a directory, and whether
/// it exists, is up to the caller.
/// </summary>
/// <remarks>
/// A relative path and a <c>file:</c> path are relative to the referencing file's directory. A file alias root is relative to
/// the configuration file that declared the alias, which can be a base configuration.
/// </remarks>
public sealed class LocalPathResolver
{
    private readonly IFileExplorer fileExplorer;
    private readonly IBicepConfigurationManager configurationManager;
    private readonly IFeatureProviderFactory featureProviderFactory;

    public LocalPathResolver(IFileExplorer fileExplorer, IBicepConfigurationManager configurationManager, IFeatureProviderFactory featureProviderFactory)
    {
        this.fileExplorer = fileExplorer;
        this.configurationManager = configurationManager;
        this.featureProviderFactory = featureProviderFactory;
    }

    /// <summary>
    /// Doesn't check the experimental feature; callers decide which spellings they accept.
    /// </summary>
    /// <returns>
    /// <c>null</c> if <paramref name="address"/> isn't a local spelling: a registry reference, a scheme-qualified alias, or an
    /// alias that isn't a file alias. Otherwise the location, or an error.
    /// </returns>
    public ResultWithDiagnosticBuilder<AnchoredPath>? TryResolve(IOUri referencingUri, ArtifactAddress address) => address switch
    {
        ArtifactAddress.Path path => this.TryResolveRelativePath(referencingUri, path.Text),
        ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.File, Body: var body } => this.TryResolveRelativePath(referencingUri, body),
        ArtifactAddress.AliasQualified aliasQualified => this.TryResolveAlias(referencingUri, aliasQualified),
        _ => null,
    };

    /// <remarks>
    /// With the <c>artifactAliasesAndRedirects</c> experimental feature, <c>file:</c> paths and file aliases are accepted as
    /// well as relative paths, and registry references are rejected. Without it, or for text with an unknown scheme such as
    /// <c>C:\file.txt</c>, the text is a relative path, so its errors are the same as before the feature.
    /// </remarks>
    public ResultWithDiagnosticBuilder<AnchoredPath> TryResolveAuxiliaryPath(IOUri referencingUri, string referenceText)
    {
        // Text without a ':' is always a relative path, so the common case doesn't need configuration.
        if (!referenceText.Contains(':') || !this.featureProviderFactory.GetFeatureProvider(referencingUri).ArtifactAliasesAndRedirectsEnabled)
        {
            return this.TryResolveRelativePath(referencingUri, referenceText);
        }

        var address = ArtifactAddress.Parse(referenceText);
        switch (address)
        {
            case ArtifactAddress.SchemeAndAliasQualified { Scheme: ArtifactSchemes.File }:
                // Only "<alias>::" uses artifacts.aliases, as for modules.
                return new(x => x.SchemeQualifiedAliasNotSupported(ArtifactSchemes.File));

            case ArtifactAddress.SchemeQualified { Scheme: var scheme } when ArtifactSchemes.IsRegistryScheme(scheme):
            case ArtifactAddress.SchemeAndAliasQualified { Scheme: var aliasScheme } when ArtifactSchemes.IsRegistryScheme(aliasScheme):
                return new(x => x.ArtifactReferenceNotSupportedForAuxiliaryFile(referenceText));
        }

        if (this.TryResolve(referencingUri, address) is { } local)
        {
            return local;
        }

        return address is ArtifactAddress.AliasQualified
            // An OCI or Template Spec alias.
            ? new(x => x.ArtifactReferenceNotSupportedForAuxiliaryFile(referenceText))
            // Text with an unknown scheme reports the same error as before.
            : this.TryResolveRelativePath(referencingUri, referenceText);
    }

    /// <summary>
    /// <c>&lt;alias&gt;::</c> with no path names the alias root itself.
    /// </summary>
    public ResultWithDiagnosticBuilder<AnchoredPath> TryResolveFileAlias(FileArtifactAlias fileAlias, string body)
    {
        RelativePath? path = null;
        if (body.Length > 0)
        {
            if (!RelativePath.TryCreate(body).IsSuccess(out var relativePath, out var pathFailureBuilder))
            {
                return new(pathFailureBuilder);
            }

            path = relativePath;
        }

        return TryAnchor(() => this.fileExplorer.GetFile(fileAlias.DeclaringConfigUri).GetParent().GetDirectory(fileAlias.Path), path);
    }

    private ResultWithDiagnosticBuilder<AnchoredPath>? TryResolveAlias(IOUri referencingUri, ArtifactAddress.AliasQualified address)
    {
        if (!this.configurationManager.GetEffectiveConfiguration(referencingUri).Artifacts.TryGetAlias(address.Alias).IsSuccess(out var alias, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        return alias is FileArtifactAlias fileAlias ? this.TryResolveFileAlias(fileAlias, address.Body) : null;
    }

    public ResultWithDiagnosticBuilder<AnchoredPath> TryResolveRelativePath(IOUri referencingUri, string path) =>
        RelativePath.TryCreate(path).Transform(relativePath => TryAnchor(() => this.fileExplorer.GetFile(referencingUri).GetParent(), relativePath));

    private static ResultWithDiagnosticBuilder<AnchoredPath> TryAnchor(Func<IDirectoryHandle> getDirectory, RelativePath? path)
    {
        try
        {
            return new(new AnchoredPath(getDirectory(), path));
        }
        catch (IOException exception)
        {
            return new(x => x.ErrorOccurredReadingFile(exception.Message));
        }
    }
}
