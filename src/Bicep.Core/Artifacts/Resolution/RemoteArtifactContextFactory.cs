// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.References;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Features;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

public sealed class RemoteArtifactContextFactory : IRemoteArtifactContextFactory
{
    private readonly IBicepConfigurationManager configurationManager;
    private readonly IFeatureProviderFactory featureProviderFactory;
    private readonly BicepEnvironmentSettings environmentSettings;

    public RemoteArtifactContextFactory(IBicepConfigurationManager configurationManager, IFeatureProviderFactory featureProviderFactory, BicepEnvironmentSettings environmentSettings)
    {
        this.configurationManager = configurationManager;
        this.featureProviderFactory = featureProviderFactory;
        this.environmentSettings = environmentSettings;
    }

    public ResultWithDiagnosticBuilder<OciArtifactContext> GetOciArtifactContext(IOUri referencingUri) =>
        this.environmentSettings.ArtifactCacheDirectory.WithDiagnosticBuilder().Transform(directory => OciArtifactContext.Create(
            this.configurationManager.GetEffectiveConfiguration(referencingUri),
            this.featureProviderFactory.GetFeatureProvider(referencingUri),
            directory));

    public ResultWithDiagnosticBuilder<TemplateSpecArtifactContext> GetTemplateSpecArtifactContext(IOUri referencingUri) =>
        this.environmentSettings.ArtifactCacheDirectory.WithDiagnosticBuilder().Transform(directory => TemplateSpecArtifactContext.Create(
            this.configurationManager.GetEffectiveConfiguration(referencingUri),
            directory));
}
