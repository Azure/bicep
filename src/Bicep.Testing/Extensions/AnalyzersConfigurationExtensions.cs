// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.ResourceManager.Resources.Models;
using Bicep.Core.Analyzers.Linter;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;

namespace Bicep.Testing.Extensions
{
    public static class AnalyzersConfigurationExtensions
    {
        public static AnalyzersConfiguration WithAllAnalyzersDisabled(this AnalyzersConfiguration _) =>
            AnalyzersConfiguration.Empty;

        public static AnalyzersConfiguration WithAnalyzersDisabled(this AnalyzersConfiguration analyzersConfiguration, params string[] analyzerCodesToDisable)
        {
            var config = analyzersConfiguration;
            foreach (string code in analyzerCodesToDisable)
            {
                config = config.SetValue($"core.rules.{code}.level", "off");
            }

            return config;
        }

        public static AnalyzersConfiguration WithAllAnalyzers(this AnalyzersConfiguration analyzersConfiguration)
        {
            var config = analyzersConfiguration;
            foreach (var (code, ruleInfo) in new LinterRulesProvider().GetLinterRules())
            {
                if (ruleInfo.defaultDiagnosticLevel == DiagnosticLevel.Off)
                {
                    config = config.SetValue($"core.rules.{code}.level", "warning");
                }
            }

            return config;
        }

        public static BicepConfiguration WithAnalyzersConfiguration(this BicepConfiguration current, AnalyzersConfiguration analyzersConfiguration) =>
            current.With(analyzers: analyzersConfiguration);

        public static BicepConfiguration WithAllAnalyzersDisabled(this BicepConfiguration current) =>
            current.WithAnalyzersConfiguration(current.Analyzers.WithAllAnalyzersDisabled());

        public static BicepConfiguration WithAnalyzersDisabled(this BicepConfiguration current, params string[] analyzerCodesToDisable) =>
            current.WithAnalyzersConfiguration(current.Analyzers.WithAnalyzersDisabled(analyzerCodesToDisable));

        public static BicepConfiguration WithAllAnalyzers(this BicepConfiguration current) =>
            current.WithAnalyzersConfiguration(current.Analyzers.WithAllAnalyzers());

        public static BicepConfiguration WithCloudConfiguration(this BicepConfiguration current, CloudConfiguration cloudConfiguration) =>
            current.With(cloud: cloudConfiguration);

    }
}
