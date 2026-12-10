// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Artifacts.LegacyModuleAliasMocks;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

/// <summary>
/// Resolves what a file depends on: redirect rules are applied first, then the reference the text names is created. Only
/// the compiler uses this; publish targets and stored references are never redirected.
/// </summary>
public sealed class ArtifactDependencyResolver
{
    private readonly IArtifactReferenceFactory referenceFactory;
    private readonly ImmutableArray<ArtifactRedirectRule> rules;

    public ArtifactDependencyResolver(IArtifactReferenceFactory referenceFactory, IEnumerable<ArtifactRedirectRule> rules)
    {
        this.referenceFactory = referenceFactory;
        this.rules = [.. rules];
    }

    public static ArtifactDependencyResolver Create(
        IArtifactReferenceFactory referenceFactory,
        IFileExplorer fileExplorer,
        IBicepConfigurationManager configurationManager) =>
        new(referenceFactory, [new ModuleAliasMockRule(fileExplorer, configurationManager)]);

    public ResultWithDiagnosticBuilder<ArtifactReference> TryResolveModule(IOUri referencingUri, string referenceText) =>
        this.TryRedirect(referencingUri, ArtifactType.Module, referenceText) ?? this.referenceFactory.TryCreateModuleReference(referencingUri, referenceText);

    public ResultWithDiagnosticBuilder<ArtifactReference> TryResolveExtension(IOUri referencingUri, string referenceText) =>
        this.TryRedirect(referencingUri, ArtifactType.Extension, referenceText) ?? this.referenceFactory.TryCreateExtensionReference(referencingUri, referenceText);

    public ResultWithDiagnosticBuilder<LocalArtifactReference> TryResolveAuxiliaryFile(IOUri referencingUri, string referenceText) =>
        this.referenceFactory.TryCreateAuxiliaryFileReference(referencingUri, referenceText);

    private ResultWithDiagnosticBuilder<ArtifactReference>? TryRedirect(IOUri referencingUri, ArtifactType artifactType, string referenceText)
    {
        var address = ArtifactAddress.Parse(referenceText);
        foreach (var rule in this.rules)
        {
            if (rule.TryRedirect(referencingUri, artifactType, address) is { } result)
            {
                return result;
            }
        }

        return null;
    }
}
