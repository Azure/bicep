// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;

namespace Bicep.Core.Features
{
    public class FeatureProvider : IFeatureProvider
    {
        private readonly IBicepConfiguration configuration;

        public FeatureProvider(IBicepConfiguration configuration)
        {
            this.configuration = configuration;
        }

        public bool OciEnabled => this.configuration.ExperimentalFeaturesEnabled.OciEnabled;

        public bool SymbolicNameCodegenEnabled => this.configuration.ExperimentalFeaturesEnabled.SymbolicNameCodegen;

        public bool ResourceTypedParamsAndOutputsEnabled => this.configuration.ExperimentalFeaturesEnabled.ResourceTypedParamsAndOutputs;

        public bool SourceMappingEnabled => this.configuration.ExperimentalFeaturesEnabled.SourceMapping;

        public bool TestFrameworkEnabled => this.configuration.ExperimentalFeaturesEnabled.TestFramework;

        public bool AssertsEnabled => configuration.ExperimentalFeaturesEnabled.Assertions;

        public bool WaitUntilEnabled => configuration.ExperimentalFeaturesEnabled.WaitUntil;

        public bool LocalDeployEnabled => configuration.ExperimentalFeaturesEnabled.LocalDeploy;

        public bool ResourceInfoCodegenEnabled => this.configuration.ExperimentalFeaturesEnabled.ResourceInfoCodegen;

        public bool ModuleExtensionConfigsEnabled => configuration.ExperimentalFeaturesEnabled.ModuleExtensionConfigs;

        public bool UserDefinedConstraintsEnabled => configuration.ExperimentalFeaturesEnabled.UserDefinedConstraints;

        public bool DeployCommandsEnabled => configuration.ExperimentalFeaturesEnabled.DeployCommands;

        public bool PatchEnabled => configuration.ExperimentalFeaturesEnabled.Patch;

        public bool RuntimeValuesInTagsAndSkuEnabled => configuration.ExperimentalFeaturesEnabled.RuntimeValuesInTagsAndSku;

        public bool AzExtensionConfigEnabled => configuration.ExperimentalFeaturesEnabled.AzExtensionConfig;

        public bool ArtifactAliasesAndRedirectsEnabled => configuration.ExperimentalFeaturesEnabled.ArtifactAliasesAndRedirects;

        public bool ConditionalFlowAnalysisEnabled => configuration.ExperimentalFeaturesEnabled.ConditionalFlowAnalysis;
    }
}
