// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.Configuration;
using Bicep.IO.InMemory;
using Bicep.Testing.Fakes;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Cli.IntegrationTests
{
    [TestClass]
    public class RootCommandTests : TestBase
    {
        [TestMethod]
        public async Task Build_WithWrongArgs_ShouldFail_WithExpectedErrorMessage()
        {
            var (output, error, result) = await Bicep("wrong", "fake", "broken");

            using (new AssertionScope())
            {
                result.Should().Be(1);

                error.Should().NotBeEmpty();
                error.Should().ContainAll("wrong", "fake", "broken");
            }
        }

        [TestMethod]
        public async Task BicepVersionShouldPrintVersionInformation()
        {
            var (output, error, result) = await Bicep("--version");

            using (new AssertionScope())
            {
                result.Should().Be(0);
                error.Should().BeEmpty();

                output.Should().NotBeEmpty();
                output.Should().StartWith("Bicep CLI version");
            }
        }

        [TestMethod]
        public async Task Version_InvalidCacheEnvironmentVariable_StillPrintsVersion()
        {
            var settings = new InvocationSettings(Environment: FakeEnvironment.Default.WithVariables(
                (BicepEnvironmentVariables.ArtifactCacheDir, "relative/cache")));

            var (output, error, result) = await Bicep(settings, "--version");

            result.Should().Be(0);
            error.Should().BeEmpty();
            output.Should().StartWith("Bicep CLI version");
        }

        [TestMethod]
        public async Task Version_UnresolvableHomeDirectory_StillPrintsVersion()
        {
            var environment = FakeEnvironment.Default with { HomeDirectory = "" };
            // Main resolves settings eagerly before running any command.
            var environmentSettings = new BicepEnvironmentSettings(environment, new InMemoryFileExplorer());
            environmentSettings.ArtifactCacheDirectory.IsSuccess().Should().BeFalse();

            var (output, error, result) = await Bicep(
                new InvocationSettings(Environment: environment),
                services => services.AddSingleton(environmentSettings),
                CancellationToken.None,
                "--version");

            result.Should().Be(0);
            error.Should().BeEmpty();
            output.Should().StartWith("Bicep CLI version");
        }

        [TestMethod]
        public async Task BicepLicenseShouldPrintLicense()
        {
            var (output, error, result) = await Bicep("--license");

            using (new AssertionScope())
            {
                result.Should().Be(0);
                error.Should().BeEmpty();

                output.Should().NotBeEmpty();
                output.Should().ContainAll(
                    "MIT License",
                    "Copyright (c) Microsoft Corporation.",
                    "Permission is hereby granted",
                    "The above copyright notice",
                    "THE SOFTWARE IS PROVIDED \"AS IS\"");
            }
        }

        [TestMethod]
        public async Task BicepThirdPartyNoticesShouldPrintNotices()
        {
            var (output, error, result) = await Bicep("--third-party-notices");

            using (new AssertionScope())
            {
                result.Should().Be(0);
                error.Should().BeEmpty();

                output.Should().NotBeEmpty();
                output.Should().ContainAll(
                    "MIT License",
                    "(c) Microsoft Corporation.",
                    "---------------------------------------------------------",
                    "(c) .NET Foundation and Contributors",
                    "THE SOFTWARE IS PROVIDED \"AS IS\"",
                    "MIT");

                // the notice file should be long
                output.Length.Should().BeGreaterThan(100000);
            }
        }

        [TestMethod]
        public async Task BicepHelpShouldAlwaysIncludePublish()
        {
            // disable registry to ensure `bicep --help` is not consulting the feature provider before
            // preparing the help text (as features can only be determined when an input file is specified)
            var settings = new InvocationSettings() { FeatureOverrides = new(RegistryEnabled: false) };

            var (output, error, result) = await Bicep(settings, "--help");

            result.Should().Be(0);
            error.Should().BeEmpty();

            output.Should().NotBeEmpty();
            output.Should().ContainAll(
                "publish",
                "Publishes",
                "registry");
        }
    }
}
