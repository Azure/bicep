// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.UnitTests.Features;

public record FeatureProviderOverrides(
    bool? RegistryEnabled = default,
    bool? OciEnabled = default,
    bool? SymbolicNameCodegenEnabled = default,
    bool? AdvancedListComprehensionEnabled = default,
    bool? ResourceTypedParamsAndOutputsEnabled = default,
    bool? SourceMappingEnabled = default,
    bool? TestFrameworkEnabled = default,
    bool? AssertsEnabled = default,
    bool? WaitUntilEnabled = default,
    bool? LocalDeployEnabled = default,
    bool? ResourceInfoCodegenEnabled = default,
    bool? ModuleExtensionConfigsEnabled = default,
    bool? UserDefinedConstraintsEnabled = default,
    bool? DeployCommandsEnabled = default,
    bool? PatchEnabled = default,
    bool? RuntimeValuesInTagsAndSkuEnabled = default,
    bool? AzExtensionConfigEnabled = default,
    bool? ArtifactAliasesAndRedirectsEnabled = default,
    bool? ConditionalFlowAnalysisEnabled = default);
