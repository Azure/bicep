// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Features;

public class FeatureProviderFactory : IFeatureProviderFactory
{
    private readonly IBicepConfigurationManager configurationManager;
    private readonly IFileExplorer fileExplorer;
    private readonly IEnvironment environment;
    private readonly BicepEnvironmentSettings environmentSettings;

    public FeatureProviderFactory(IBicepConfigurationManager configurationManager, IFileExplorer fileExplorer)
        : this(configurationManager, fileExplorer, new Utils.Environment(), BicepEnvironmentSettings.Empty)
    {
    }

    public FeatureProviderFactory(IBicepConfigurationManager configurationManager, IFileExplorer fileExplorer, IEnvironment environment, BicepEnvironmentSettings environmentSettings)
    {
        this.configurationManager = configurationManager;
        this.fileExplorer = fileExplorer;
        this.environment = environment;
        this.environmentSettings = environmentSettings;
    }

    public IFeatureProvider GetFeatureProvider(IOUri sourceFileUri) =>
        new FeatureProvider(configurationManager.GetEffectiveConfiguration(sourceFileUri), this.fileExplorer, this.environment, this.environmentSettings);
}
