// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Features;
using Bicep.Core.SourceGraph;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Redirects;

public sealed class ArtifactRedirectMatcher
{
    private readonly IBicepConfigurationManager configurationManager;
    private readonly IFeatureProviderFactory featureProviderFactory;
    private readonly IFileExplorer fileExplorer;

    public ArtifactRedirectMatcher(IBicepConfigurationManager configurationManager, IFeatureProviderFactory featureProviderFactory, IFileExplorer fileExplorer)
    {
        this.configurationManager = configurationManager;
        this.featureProviderFactory = featureProviderFactory;
        this.fileExplorer = fileExplorer;
    }

    // A key is never a relative path, so the common case of a relative path never needs the configuration.
    public ResultWithDiagnosticBuilder<ArtifactRedirect>? TryMatch(IOUri referencingUri, string referenceText) =>
        ArtifactAddress.Parse(referenceText) switch
        {
            ArtifactAddress.Path => null,
            ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.TemplateSpecs } => this.TryMatchKeys(referencingUri, referenceText, referenceText.ToLowerInvariant()),
            _ => this.TryMatchKeys(referencingUri, referenceText, referenceText),
        };

    public ResultWithDiagnosticBuilder<ArtifactRedirect>? TryMatchCanonical(IOUri referencingUri, string referenceText, RemoteArtifactReference resolvedReference) =>
        this.TryMatchKeys(referencingUri, referenceText, GetCanonicalIdentity(resolvedReference));

    private static string GetCanonicalIdentity(RemoteArtifactReference reference) => reference switch
    {
        OciArtifactReference oci => oci.Digest is { } digest
            ? $"{ArtifactSchemes.Oci}:{oci.Registry.ToLowerInvariant()}/{oci.Repository}@{digest}"
            : $"{ArtifactSchemes.Oci}:{oci.Registry.ToLowerInvariant()}/{oci.Repository}:{oci.Tag}",
        // Template Spec identifiers are case-insensitive.
        TemplateSpecArtifactReference templateSpec => $"{ArtifactSchemes.TemplateSpecs}:{templateSpec.UnqualifiedReference}".ToLowerInvariant(),
        _ => throw new InvalidOperationException($"Unexpected remote artifact reference type '{reference.GetType().Name}'."),
    };

    // Keys are matched against matchText, and diagnostics show referenceText, as written.
    private ResultWithDiagnosticBuilder<ArtifactRedirect>? TryMatchKeys(IOUri referencingUri, string referenceText, string matchText)
    {
        if (!this.featureProviderFactory.GetFeatureProvider(referencingUri).ArtifactAliasesAndRedirectsEnabled)
        {
            return null;
        }

        // Errors in the table are reported once per file by the semantic model, not here.
        switch (this.configurationManager.GetEffectiveConfiguration(referencingUri).Artifacts.GetRedirects().Match(matchText))
        {
            case ArtifactRedirectLookup.None:
                return null;

            case ArtifactRedirectLookup.Ambiguous ambiguous:
                return new(x => x.AmbiguousArtifactRedirect(referenceText, ambiguous.Entries.Select(entry => entry.Key.Text)));

            case ArtifactRedirectLookup.Selected(var entry, var captures):
                if (!entry.Target.IsSuccess(out var target, out var targetError))
                {
                    return new(entry.Invalid(targetError));
                }

                if (!target.TrySubstitute(captures).IsSuccess(out var path, out var substitutionError))
                {
                    return new(entry.Invalid(substitutionError));
                }

                return this.TryGetTargetFile(referenceText, entry, path).Transform(targetUri => new ArtifactRedirect(referenceText, entry.Key.Text, entry.DeclaringConfigUri, targetUri));

            default:
                throw new InvalidOperationException("Unexpected redirect lookup result.");
        }
    }

    private ResultWithDiagnosticBuilder<IOUri> TryGetTargetFile(string referenceText, ArtifactRedirectEntry entry, RelativePath path)
    {
        try
        {
            var configDirectory = this.fileExplorer.GetFile(entry.DeclaringConfigUri).GetParent();
            if (configDirectory.GetDirectory(path) is { } directory && directory.Exists())
            {
                return new(x => x.ArtifactRedirectTargetNotFound(referenceText, entry.Key.Text, directory.Uri, isDirectory: true));
            }

            var file = configDirectory.GetFile(path);
            return file.Exists()
                ? new(file.Uri)
                : new(x => x.ArtifactRedirectTargetNotFound(referenceText, entry.Key.Text, file.Uri, isDirectory: false));
        }
        catch (IOException exception)
        {
            return new(x => x.ErrorOccurredReadingFile(exception.Message));
        }
    }
}
