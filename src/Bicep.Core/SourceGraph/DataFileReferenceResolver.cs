// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Features;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.SourceGraph;

/// <summary>
/// Resolves the path argument of a load function, such as <c>loadTextContent()</c> or <c>loadDirectoryFileInfo()</c>.
/// </summary>
/// <remarks>
/// Data files aren't artifacts, so this doesn't go through <see cref="IArtifactReferenceResolver"/>. With the
/// <c>artifactAliasesAndRedirects</c> experimental feature, <c>file:</c> paths and file aliases are accepted as well as
/// relative paths, and references to registry artifacts are rejected. Without it, every argument is a relative path.
/// </remarks>
public sealed class DataFileReferenceResolver
{
    private readonly IBicepConfigurationManager configurationManager;
    private readonly IFeatureProviderFactory featureProviderFactory;
    private readonly FileArtifactAliasExpander fileAliasExpander;

    public DataFileReferenceResolver(IBicepConfigurationManager configurationManager, IFeatureProviderFactory featureProviderFactory, FileArtifactAliasExpander fileAliasExpander)
    {
        this.configurationManager = configurationManager;
        this.featureProviderFactory = featureProviderFactory;
        this.fileAliasExpander = fileAliasExpander;
    }

    /// <param name="referencingFile">
    /// The file that calls the load function. Configuration is resolved from it, and relative paths and <c>file:</c> paths are
    /// relative to its directory.
    /// </param>
    /// <returns>A path that the load function resolves to a file or a directory.</returns>
    public ResultWithDiagnosticBuilder<AnchoredPath> TryResolve(IFileHandle referencingFile, string referenceText)
    {
        // Text without a ':' is always a relative path, so the common case doesn't need configuration.
        if (!referenceText.Contains(':') || !this.featureProviderFactory.GetFeatureProvider(referencingFile.Uri).ArtifactAliasesAndRedirectsEnabled)
        {
            return RelativeToReferencingFile(referencingFile, referenceText);
        }

        switch (ArtifactAddress.Parse(referenceText))
        {
            case ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.File, Body: var body }:
                return RelativeToReferencingFile(referencingFile, body);

            case ArtifactAddress.SchemeAndAliasQualified { Scheme: ArtifactSchemes.File }:
                // Only "<alias>::" uses artifacts.aliases, as for modules.
                return new(x => x.SchemeQualifiedAliasNotSupported(ArtifactSchemes.File));

            case ArtifactAddress.SchemeQualified { Scheme: var scheme } when ArtifactSchemes.IsRegistryScheme(scheme):
            case ArtifactAddress.SchemeAndAliasQualified { Scheme: var aliasScheme } when ArtifactSchemes.IsRegistryScheme(aliasScheme):
                return new(x => x.ArtifactReferenceNotSupportedForFileLoad(referenceText));

            case ArtifactAddress.AliasQualified address:
                return this.TryResolveAliasQualified(referencingFile.Uri, address);

            default:
                // Text with an unknown scheme, such as "C:\file.txt", reports the same error as before.
                return RelativeToReferencingFile(referencingFile, referenceText);
        }
    }

    private ResultWithDiagnosticBuilder<AnchoredPath> TryResolveAliasQualified(IOUri referencingUri, ArtifactAddress.AliasQualified address)
    {
        var configuration = this.configurationManager.GetEffectiveConfiguration(referencingUri);
        if (!configuration.Artifacts.TryGetAlias(address.Alias).IsSuccess(out var alias, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        if (alias is not FileArtifactAlias fileAlias)
        {
            return new(x => x.ArtifactReferenceNotSupportedForFileLoad(address.Text));
        }

        return this.fileAliasExpander.TryExpand(fileAlias, address);
    }

    private static ResultWithDiagnosticBuilder<AnchoredPath> RelativeToReferencingFile(IFileHandle referencingFile, string path) =>
        RelativePath.TryCreate(path).Transform(relativePath => new AnchoredPath(referencingFile.GetParent(), relativePath));
}