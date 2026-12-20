// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using Bicep.Core.Extensions;
using Bicep.Core.Features;
using Bicep.Core.Json;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration;

public record ExperimentalFeaturesEnabled(
    bool OciEnabled,
    bool SymbolicNameCodegen,
    bool ResourceTypedParamsAndOutputs,
    bool SourceMapping,
    bool LegacyFormatter,
    bool TestFramework,
    bool Assertions,
    bool WaitUntil,
    bool LocalDeploy,
    bool ResourceInfoCodegen,
    bool ModuleExtensionConfigs,
    bool UserDefinedConstraints,
    bool DeployCommands,
    bool Patch,
    bool RuntimeValuesInTagsAndSku,
    bool AzExtensionConfig,
    bool ArtifactAliasesAndRedirects,
    bool ConditionalFlowAnalysis)
{
    public bool Orchestration { get; init; }

    public bool Orchestration1p { get; init; }

    public static ExperimentalFeaturesEnabled Bind(JsonElement element)
    {
        var features = element.ToNonNullObject<ExperimentalFeaturesEnabled>();
        if (features.Orchestration1p && !features.Orchestration)
        {
            throw new ConfigurationException(
                "The experimental feature 'orchestration1p' requires 'orchestration' to be enabled.",
                ConfigurationPropertyPath.Create("orchestration1p"));
        }

        return features;
    }

    public void WriteTo(Utf8JsonWriter writer) => JsonElementFactory.CreateElement(this).WriteTo(writer);

    public static readonly ExperimentalFeaturesEnabled AllDisabled = new(
        OciEnabled: false,
        SymbolicNameCodegen: false,
        ResourceTypedParamsAndOutputs: false,
        SourceMapping: false,
        LegacyFormatter: false,
        TestFramework: false,
        Assertions: false,
        WaitUntil: false,
        LocalDeploy: false,
        ResourceInfoCodegen: false,
        ModuleExtensionConfigs: false,
        UserDefinedConstraints: false,
        DeployCommands: false,
        Patch: false,
        RuntimeValuesInTagsAndSku: false,
        AzExtensionConfig: false,
        ArtifactAliasesAndRedirects: false,
        ConditionalFlowAnalysis: false);
}
