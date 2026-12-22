// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Features;

public class FeatureProviderFactory : IFeatureProviderFactory
{
    private readonly IBicepConfigurationManager configurationManager;

    public FeatureProviderFactory(IBicepConfigurationManager configurationManager)
    {
        this.configurationManager = configurationManager;
    }

    public IFeatureProvider GetFeatureProvider(IOUri sourceFileUri) =>
        new FeatureProvider(configurationManager.GetEffectiveConfiguration(sourceFileUri));
}
