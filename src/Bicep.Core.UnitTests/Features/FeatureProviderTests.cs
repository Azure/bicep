// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions.TestingHelpers;
using System.Text.Json;
using Bicep.Core.Configuration;
using Bicep.Core.Features;
using Bicep.Core.UnitTests.Assertions;
using Bicep.IO.Abstraction;
using Bicep.IO.FileSystem;
using Bicep.Testing;
using Bicep.Testing.Fakes;
using Bicep.Testing.IO;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Features;

[TestClass]
public class FeatureProviderTests
{
    [NotNull]
    public TestContext? TestContext { get; set; }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Orchestration_setting_round_trips_and_controls_feature_metadata(bool enabled, bool firstParty)
    {
        var features = ExperimentalFeaturesEnabled.AllDisabled with { Orchestration = enabled, Orchestration1p = firstParty };
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            features.WriteTo(writer);
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        var rebound = ExperimentalFeaturesEnabled.Bind(document.RootElement);
        var configuration = BicepConfiguration.BuiltIn.With(experimentalFeaturesEnabled: rebound);
        IFeatureProvider provider = CreateFeatureProvider(configuration, artifactCacheDir: null);
        IFeatureProvider recordProvider = new RecordBasedFeatureProvider(rebound);

        rebound.Orchestration.Should().Be(enabled);
        provider.OrchestrationEnabled.Should().Be(enabled);
        recordProvider.OrchestrationEnabled.Should().Be(enabled);
        provider.Orchestration1pEnabled.Should().Be(firstParty);
        recordProvider.Orchestration1pEnabled.Should().Be(firstParty);
        provider.EnabledFeatureMetadata.Should().BeEquivalentTo(recordProvider.EnabledFeatureMetadata);
        provider.EnabledFeatureMetadata.Should().HaveCount(firstParty ? 2 : enabled ? 1 : 0);
        if (enabled)
        {
            provider.EnabledFeatureMetadata.Should().Contain(("Enable orchestration", true, false));
        }
        if (firstParty)
        {
            provider.EnabledFeatureMetadata.Should().Contain(("Enable first-party orchestration validation", true, false));
        }
    }

    [TestMethod]
    public void PropertyLookup_WithNothingConfigured_ReturnsDefault()
    {
        var fileSet = InMemoryTestFileSet.Create(("repo/bicepconfig.json", """
            {
              "experimentalFeaturesEnabled": {}
            }
            """));

        var configManager = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);
        var configuration = configManager.GetEffectiveConfiguration(fileSet.GetUri("repo/main.bicep"));
        var fpm = new FeatureProviderFactory(configManager, fileSet.FileExplorer);

        var control = fpm.GetFeatureProvider(fileSet.GetUri("main.bicep"));
        var sut = fpm.GetFeatureProvider(fileSet.GetUri("repo/main.bicep"));
        sut.SymbolicNameCodegenEnabled.Should().Be(control.SymbolicNameCodegenEnabled);
    }

    [TestMethod]
    public void PropertyLookup_WithFeatureEnabledViaBicepConfig_ReturnsTrue()
    {
        var fileSet = InMemoryTestFileSet.Create(
            ("repo/bicepconfig.json", """
                {
                  "experimentalFeaturesEnabled": {}
                }
                """),
            ("repo/subdir/bicepconfig.json", """
                {
                  "experimentalFeaturesEnabled": {
                    "symbolicNameCodegen": true
                  }
                }
                """));

        var configManager = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);
        var configuration = configManager.GetEffectiveConfiguration(fileSet.GetUri("repo/main.bicep"));
        var fpm = new FeatureProviderFactory(configManager, fileSet.FileExplorer);

        var control = fpm.GetFeatureProvider(fileSet.GetUri("main.bicep"));
        control.SymbolicNameCodegenEnabled.Should().BeFalse();
        var mainDirFeatures = fpm.GetFeatureProvider(fileSet.GetUri("repo/main.bicep"));
        mainDirFeatures.SymbolicNameCodegenEnabled.Should().BeFalse();
        var subDirFeatures = fpm.GetFeatureProvider(fileSet.GetUri("repo/subdir/module.bicep"));
        subDirFeatures.SymbolicNameCodegenEnabled.Should().BeTrue();
    }

    [TestMethod]
    [DataRow(true, true, "env")]
    [DataRow(false, true, "config")]
    [DataRow(true, false, "env")]
    [DataRow(false, false, "default")]
    public void CacheRootDirectory_EnvironmentVariableAndConfigValue_UsesExpectedPrecedence(bool environmentVariableSet, bool configValueSet, string expected)
    {
        var environmentPath = Path.Combine(Path.GetTempPath(), "env-cache");
        var configPath = Path.Combine(Path.GetTempPath(), "config-cache");
        var configuration = BicepTestConstants.BuiltInConfiguration.With(cacheRootDirectory: configValueSet ? configPath : null);

        var sut = CreateFeatureProvider(configuration, environmentVariableSet ? environmentPath : null);

        var expectedPath = expected switch
        {
            "env" => environmentPath,
            "config" => configPath,
            _ => $"{FakeHomeDirectory}/.bicep",
        };
        sut.CacheRootDirectory.Uri.Should().Be(GetDirectoryUri(expectedPath));
    }

    [TestMethod]
    public void CacheRootDirectory_InvalidEnvironmentVariable_UsesConfigValue()
    {
        var configPath = Path.Combine(Path.GetTempPath(), "config-cache");
        var configuration = BicepTestConstants.BuiltInConfiguration.With(cacheRootDirectory: configPath);

        var sut = CreateFeatureProvider(configuration, "relative/cache");

        sut.CacheRootDirectory.Uri.Should().Be(GetDirectoryUri(configPath));
    }

    [TestMethod]
    public void CacheRootDirectory_ConfigValueWithLeadingTilde_ExpandsToHomeDirectory()
    {
        var configuration = BicepTestConstants.BuiltInConfiguration.With(cacheRootDirectory: "~/config-cache");

        var sut = CreateFeatureProvider(configuration, artifactCacheDir: null);

        sut.CacheRootDirectory.Uri.Should().Be(GetDirectoryUri($"{FakeHomeDirectory}/config-cache"));
    }

    private static readonly string FakeHomeDirectory = Path.Combine(Path.GetTempPath(), "fake-home");

    private static FeatureProvider CreateFeatureProvider(IBicepConfiguration configuration, string? artifactCacheDir)
    {
        var environment = (FakeEnvironment.Default with { HomeDirectory = FakeHomeDirectory })
            .WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, artifactCacheDir));

        return new FeatureProvider(configuration, BicepTestConstants.FileExplorer, environment, BicepEnvironmentSettings.FromEnvironment(environment));
    }

    private static IOUri GetDirectoryUri(string path) => BicepTestConstants.FileExplorer.GetDirectory(IOUri.FromFilePath(path)).Uri;
}
