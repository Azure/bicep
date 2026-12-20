// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.IO.Abstraction;

namespace Bicep.Core.Features;

public interface IFeatureProvider
{
    string AssemblyVersion { get; }

    IDirectoryHandle CacheRootDirectory { get; }

    bool OciEnabled { get; }

    bool SymbolicNameCodegenEnabled { get; }

    bool ResourceTypedParamsAndOutputsEnabled { get; }

    bool SourceMappingEnabled { get; }

    bool LegacyFormatterEnabled { get; }

    bool TestFrameworkEnabled { get; }

    bool AssertsEnabled { get; }

    bool WaitUntilEnabled { get; }

    bool LocalDeployEnabled { get; }

    bool ResourceInfoCodegenEnabled { get; }

    bool ModuleExtensionConfigsEnabled { get; }

    bool UserDefinedConstraintsEnabled { get; }

    bool DeployCommandsEnabled { get; }

    bool PatchEnabled { get; }

    bool RuntimeValuesInTagsAndSkuEnabled { get; }

    bool AzExtensionConfigEnabled { get; }

    bool ArtifactAliasesAndRedirectsEnabled { get; }

    bool ConditionalFlowAnalysisEnabled { get; }

    bool OrchestrationEnabled => false;

    bool Orchestration1pEnabled => false;

    IEnumerable<(string name, bool impactsCompilation, bool usesExperimentalArmEngineFeature)> EnabledFeatureMetadata
    {
        get
        {
            // `impactsCompilation` means that the CLI will emit a warning if this feature is enabled
            // `usesExperimentalArmEngineFeature` means that the compiled JSON template will use an experimental language version and include a warning in the template metadata
            foreach (var (enabled, name, impactsCompilation, usesExperimentalArmEngineFeature) in new[]
            {
                (OciEnabled, CoreResources.ExperimentalFeatureNames_OciEnabled, true, false),
                (SymbolicNameCodegenEnabled, CoreResources.ExperimentalFeatureNames_SymbolicNameCodegen, false, false), // Symbolic name codegen is listed as not impacting compilation because it is GA
                (ResourceInfoCodegenEnabled, CoreResources.ExperimentalFeatureNames_ResourceInfoCodegen, true, true),
                (ResourceTypedParamsAndOutputsEnabled, CoreResources.ExperimentalFeatureNames_ResourceTypedParamsAndOutputs, true, false),
                (SourceMappingEnabled, CoreResources.ExperimentalFeatureNames_SourceMapping, true, false),
                (TestFrameworkEnabled, CoreResources.ExperimentalFeatureNames_TestFramework, false, false),
                (AssertsEnabled, CoreResources.ExperimentalFeatureNames_Asserts, true, true),
                (WaitUntilEnabled, CoreResources.ExperimentalFeatureNames_WaitUntil, true, true),
                (LocalDeployEnabled, "Enable local deploy", true, true),
                (ModuleExtensionConfigsEnabled, "Enable defining extension configs for modules", true, true),
                (UserDefinedConstraintsEnabled, "Enable @validate() decorator", true, true),
                (DeployCommandsEnabled, "Enable deploy commands", true, true),
                (RuntimeValuesInTagsAndSkuEnabled, "Enable runtime values in tags and SKU", true, true),
                (AzExtensionConfigEnabled, "Enable configuration for the built-in 'az' extension", true, true),
                (ArtifactAliasesAndRedirectsEnabled, "Enable artifact aliases and redirects", true, false),
                (ConditionalFlowAnalysisEnabled, "Enable conditional flow analysis", true, false),
                (OrchestrationEnabled, "Enable orchestration", true, false),
                (Orchestration1pEnabled, "Enable first-party orchestration validation", true, false),
            })
            {
                if (enabled)
                {
                    yield return (name, impactsCompilation, usesExperimentalArmEngineFeature);
                }
            }
        }
    }
}
