// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions.TestingHelpers;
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
    public void PropertyLookup_WithNothingConfigured_ReturnsDefault()
    {
        var fileSet = InMemoryTestFileSet.Create(("repo/bicepconfig.json", """
            {
              "experimentalFeaturesEnabled": {}
            }
            """));

        var configManager = BicepTestConstants.CreateConfigurationManager(fileSet.FileExplorer);
        var configuration = configManager.GetEffectiveConfiguration(fileSet.GetUri("repo/main.bicep"));
        var fpm = BicepTestConstants.CreateFeatureProviderFactory(configManager, fileSet.FileExplorer);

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

        var configManager = BicepTestConstants.CreateConfigurationManager(fileSet.FileExplorer);
        var configuration = configManager.GetEffectiveConfiguration(fileSet.GetUri("repo/main.bicep"));
        var fpm = BicepTestConstants.CreateFeatureProviderFactory(configManager, fileSet.FileExplorer);

        var control = fpm.GetFeatureProvider(fileSet.GetUri("main.bicep"));
        control.SymbolicNameCodegenEnabled.Should().BeFalse();
        var mainDirFeatures = fpm.GetFeatureProvider(fileSet.GetUri("repo/main.bicep"));
        mainDirFeatures.SymbolicNameCodegenEnabled.Should().BeFalse();
        var subDirFeatures = fpm.GetFeatureProvider(fileSet.GetUri("repo/subdir/module.bicep"));
        subDirFeatures.SymbolicNameCodegenEnabled.Should().BeTrue();
    }

    [TestMethod]
    [DataRow(true, true, "env")]
    [DataRow(false, true, "default")]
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
            _ => $"{FakeHomeDirectory}/.bicep",
        };
        sut.CacheRootDirectory.Uri.Should().Be(GetDirectoryUri(expectedPath));
    }

    [TestMethod]
    public void CacheRootDirectory_InvalidEnvironmentVariable_UsesDefault()
    {
        var configPath = Path.Combine(Path.GetTempPath(), "config-cache");
        var configuration = BicepTestConstants.BuiltInConfiguration.With(cacheRootDirectory: configPath);

        var sut = CreateFeatureProvider(configuration, "relative/cache");

        sut.CacheRootDirectory.Uri.Should().Be(GetDirectoryUri($"{FakeHomeDirectory}/.bicep"));
    }

    [TestMethod]
    public void CacheRootDirectory_WorkspaceConfigDoesNotOverrideDefault()
    {
        var files = InMemoryTestFileSet.Create(("repo/bicepconfig.json", """{ "cacheRootDirectory": "~/config-cache" }"""));
        var configuration = BicepTestConstants.CreateConfigurationManager(files.FileExplorer)
            .GetEffectiveConfiguration(files.GetUri("repo/main.bicep"));

        var sut = CreateFeatureProvider(configuration, artifactCacheDir: null);

        sut.CacheRootDirectory.Uri.Should().Be(GetDirectoryUri($"{FakeHomeDirectory}/.bicep"));
    }

    private static readonly string FakeHomeDirectory = Path.Combine(Path.GetTempPath(), "fake-home");

    private static FeatureProvider CreateFeatureProvider(IBicepConfiguration configuration, string? artifactCacheDir)
    {
        var environment = (FakeEnvironment.Default with { HomeDirectory = FakeHomeDirectory })
            .WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, artifactCacheDir));

        return new FeatureProvider(configuration, BicepTestConstants.FileExplorer, environment, new BicepEnvironmentSettings(environment));
    }

    private static IOUri GetDirectoryUri(string path) => BicepTestConstants.FileExplorer.GetDirectory(IOUri.FromFilePath(path)).Uri;
}
