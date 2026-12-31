// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.LegacyModuleAliasMocks;
using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

/// <summary>
/// Resolves what a file depends on: the reference the text names, or a redirect target. Only the compiler uses this;
/// publish targets and stored references are never redirected.
/// </summary>
/// <remarks>
/// For modules and extensions, the first that applies wins:
/// <list type="number">
///   <item>an <c>artifacts.redirects</c> key that matches the reference as written;</item>
///   <item>a <c>moduleAliasesMock</c> entry for a <c>br/&lt;alias&gt;:</c> reference;</item>
///   <item>an <c>artifacts.redirects</c> key that matches the canonical identity of the created reference;</item>
///   <item>the created reference.</item>
/// </list>
/// Auxiliary files only use the first, and only once the reference is valid: they're always local, so they have no
/// canonical identity, and a registry reference is an error (BCP466) even if a key matches it.
/// </remarks>
public sealed class ArtifactReferenceResolver
{
    private readonly IArtifactReferenceFactory referenceFactory;
    private readonly ArtifactRedirectMatcher redirectMatcher;
    private readonly ModuleAliasMockRule moduleAliasMockRule;
    private readonly IFileExplorer fileExplorer;

    public ArtifactReferenceResolver(IArtifactReferenceFactory referenceFactory, ArtifactRedirectMatcher redirectMatcher, ModuleAliasMockRule moduleAliasMockRule, IFileExplorer fileExplorer)
    {
        this.referenceFactory = referenceFactory;
        this.redirectMatcher = redirectMatcher;
        this.moduleAliasMockRule = moduleAliasMockRule;
        this.fileExplorer = fileExplorer;
    }

    public static ArtifactReferenceResolver Create(
        IArtifactReferenceFactory referenceFactory,
        ArtifactRedirectMatcher redirectMatcher,
        IFileExplorer fileExplorer,
        IBicepConfigurationManager configurationManager) =>
        new(referenceFactory, redirectMatcher, new ModuleAliasMockRule(fileExplorer, configurationManager), fileExplorer);

    public ResultWithDiagnosticBuilder<ArtifactResolution<ArtifactReference>> TryResolveModule(IOUri referencingUri, ArtifactReferenceText referenceText) =>
        this.TryResolveArtifact(referencingUri, ArtifactType.Module, referenceText, this.referenceFactory.TryCreateModuleReference);

    public ResultWithDiagnosticBuilder<ArtifactResolution<ArtifactReference>> TryResolveExtension(IOUri referencingUri, ArtifactReferenceText referenceText) =>
        this.TryResolveArtifact(referencingUri, ArtifactType.Extension, referenceText, this.referenceFactory.TryCreateExtensionReference);

    public ResultWithDiagnosticBuilder<ArtifactResolution<LocalArtifactReference>> TryResolveAuxiliaryFile(IOUri referencingUri, string referenceText)
    {
        // Creating the reference doesn't read the file, and rejects a registry reference (BCP466) before any key can match it.
        if (!this.referenceFactory.TryCreateAuxiliaryFileReference(referencingUri, referenceText).IsSuccess(out var reference, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        if (this.redirectMatcher.TryMatch(referencingUri, referenceText) is { } match)
        {
            return match.Transform(redirect => new ArtifactResolution<LocalArtifactReference>(
                new LocalArtifactReference(ArtifactType.AuxiliaryFile, this.fileExplorer.GetFile(redirect.TargetUri), referenceText),
                redirect));
        }

        return new(new ArtifactResolution<LocalArtifactReference>(reference, null));
    }

    /// <summary>
    /// Returns true if an <c>artifacts.redirects</c> key matches <paramref name="referenceText"/> as written, whether or not
    /// the redirect could be applied.
    /// </summary>
    public bool MatchesRedirect(IOUri referencingUri, string referenceText) => this.redirectMatcher.TryMatch(referencingUri, referenceText) is not null;

    private ResultWithDiagnosticBuilder<ArtifactResolution<ArtifactReference>> TryResolveArtifact(
        IOUri referencingUri,
        ArtifactType artifactType,
        ArtifactReferenceText text,
        Func<IOUri, string, ResultWithDiagnosticBuilder<ArtifactReference>> createReference)
    {
        var referenceText = text.AsWritten;
        if (this.redirectMatcher.TryMatch(referencingUri, referenceText) is { } match)
        {
            return this.Redirect(match, artifactType, referenceText);
        }

        if (this.moduleAliasMockRule.TryRedirect(referencingUri, artifactType, ArtifactAddress.Parse(referenceText)) is { } mockResult)
        {
            return mockResult.Transform(reference => new ArtifactResolution<ArtifactReference>(reference, null));
        }

        if (!createReference(referencingUri, text.GetTextForResolution(referencingUri)).IsSuccess(out var reference, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        if (reference is RemoteArtifactReference remoteReference &&
            this.redirectMatcher.TryMatchCanonical(referencingUri, referenceText, remoteReference) is { } canonicalMatch)
        {
            return this.Redirect(canonicalMatch, artifactType, referenceText);
        }

        return new(new ArtifactResolution<ArtifactReference>(reference, null));
    }

    private ResultWithDiagnosticBuilder<ArtifactResolution<ArtifactReference>> Redirect(ResultWithDiagnosticBuilder<ArtifactRedirect> matchResult, ArtifactType artifactType, string referenceText)
    {
        if (!matchResult.IsSuccess(out var redirect, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        var targetUri = redirect.TargetUri;
        if (artifactType == ArtifactType.Module &&
            !(targetUri.HasBicepExtension() || targetUri.HasBicepParamExtension() || targetUri.HasArmTemplateLikeExtension()))
        {
            return new(x => x.LocalModuleFileExtensionNotSupported(referenceText));
        }

        return new(new ArtifactResolution<ArtifactReference>(new LocalArtifactReference(artifactType, this.fileExplorer.GetFile(targetUri), referenceText), redirect));
    }
}
