// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Features
{
    public class FeatureProvider : IFeatureProvider
    {
        private readonly IBicepConfiguration configuration;

        private readonly IFileExplorer fileExplorer;

        private readonly IEnvironment environment;

        private readonly BicepEnvironmentSettings environmentSettings;

        public FeatureProvider(IBicepConfiguration configuration, IFileExplorer fileExplorer, IEnvironment environment, BicepEnvironmentSettings environmentSettings)
        {
            this.configuration = configuration;
            this.fileExplorer = fileExplorer;
            this.environment = environment;
            this.environmentSettings = environmentSettings;
        }

        public IDirectoryHandle CacheRootDirectory => this.fileExplorer.GetDirectory(
            this.environmentSettings.ArtifactCacheDirectory.TryUnwrap() ??
            IOUri.FromFilePath(this.environment.ExpandPath(string.IsNullOrWhiteSpace(this.configuration.CacheRootDirectory)
                ? "~/.bicep"
                : this.configuration.CacheRootDirectory)));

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
