// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Features
{
    public class FeatureProvider : IFeatureProvider
    {
        private readonly IBicepConfiguration configuration;

        private readonly IFileExplorer fileExplorer;

        private readonly IEnvironment environment;

        private readonly BicepEnvironmentSettings environmentSettings;

        public FeatureProvider(IBicepConfiguration configuration, IFileExplorer fileExplorer)
            : this(configuration, fileExplorer, new Utils.Environment(), BicepEnvironmentSettings.Empty)
        {
        }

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

        public string AssemblyVersion => ThisAssembly.AssemblyFileVersion;

        public bool SourceMappingEnabled => this.configuration.ExperimentalFeaturesEnabled.SourceMapping;

        public bool LegacyFormatterEnabled => configuration.ExperimentalFeaturesEnabled.LegacyFormatter;

        public bool TestFrameworkEnabled => this.configuration.ExperimentalFeaturesEnabled.TestFramework;

        public bool AssertsEnabled => configuration.ExperimentalFeaturesEnabled.Assertions;

        public static readonly bool TracingEnabled = ReadBooleanEnvVar(BicepEnvironmentVariables.TracingEnabled, defaultValue: false);

        public static readonly TraceVerbosity TracingVerbosity = ReadEnumEnvVar(BicepEnvironmentVariables.TracingVerbosity, TraceVerbosity.Basic);

        public static bool HasTracingVerbosity(TraceVerbosity verbosity) => TracingVerbosity >= verbosity;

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

        public bool OrchestrationEnabled => configuration.ExperimentalFeaturesEnabled.Orchestration;

        public bool Orchestration1pEnabled => configuration.ExperimentalFeaturesEnabled.Orchestration1p;

        private static bool ReadBooleanEnvVar(string envVar, bool defaultValue)
            => bool.TryParse(System.Environment.GetEnvironmentVariable(envVar), out var value) ? value : defaultValue;

        public static string ReadEnvVar(string envVar, string defaultValue)
            => System.Environment.GetEnvironmentVariable(envVar) ?? defaultValue;

        private static T ReadEnumEnvVar<T>(string envVar, T defaultValue) where T : struct
        {
            var str = System.Environment.GetEnvironmentVariable(envVar);
            return Enum.TryParse<T>(str, true, out var value) ? value : defaultValue;
        }
    }
}
