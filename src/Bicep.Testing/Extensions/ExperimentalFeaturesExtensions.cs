// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;

namespace Bicep.Testing.Extensions
{
    public static class ExperimentalFeaturesExtensions
    {
        public static BicepConfiguration WithExperimentalFeaturesConfiguration(this BicepConfiguration current, ExperimentalFeaturesEnabled featuresEnabled) =>
            current.With(experimentalFeaturesEnabled: featuresEnabled);

        public static BicepConfiguration WithExperimentalFeaturesEnabled(this BicepConfiguration current, ExperimentalFeaturesEnabled configuration) =>
            current.WithExperimentalFeaturesConfiguration(configuration);
    }
}
