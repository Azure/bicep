// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace Bicep.Core.UnitTests.Configuration;

[TestClass]
public class BicepEnvironmentSettingsTests
{
    private static BicepEnvironmentSettings CreateSettings(string? artifactCacheDir) =>
        new(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, artifactCacheDir)));

    [TestMethod]
    [DataRow(null, new string[0])]
    [DataRow("", new string[0])]
    [DataRow("   ", new string[0])]
    [DataRow("contoso.example.com", new[] { "contoso.example.com" })]
    [DataRow("a.example.com, b.example.com ; *.c.io", new[] { "a.example.com", "b.example.com", "*.c.io" })]
    public void TrustedRegistries_DelimitedList_TrimsAndSplitsEntries(string? value, string[] expected)
    {
        var settings = new BicepEnvironmentSettings(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.TrustedRegistries, value)));

        settings.TrustedRegistries.Should().Equal(expected);
    }

    [TestMethod]
    public void ArtifactCacheDirectory_AbsolutePath_ReturnsDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "bicep-cache");

        CreateSettings(path).ArtifactCacheDirectory.Unwrap().Should().Be(IOUri.FromFilePath(path));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    public void ArtifactCacheDirectory_NotSet_ReturnsNull(string? value)
    {
        CreateSettings(value).ArtifactCacheDirectory.IsSuccess(out var directory, out _).Should().BeTrue();
        directory.Should().BeNull();
    }

    [TestMethod]
    public void Constructor_EnvironmentChangesBeforeFirstAccess_UsesOriginalValues()
    {
        var environment = new Mock<IEnvironment>(MockBehavior.Strict);
        var values = new Dictionary<string, string>
        {
            [BicepEnvironmentVariables.TrustedClouds] = "[]",
            [BicepEnvironmentVariables.ArtifactCacheDir] = Path.GetTempPath(),
        };
        environment.Setup(x => x.GetVariable(It.IsAny<string>())).Returns((string name) => values.GetValueOrDefault(name));

        var settings = new BicepEnvironmentSettings(environment.Object);
        values.Clear();
        values[BicepEnvironmentVariables.TrustedClouds] = "invalid";

        settings.TrustedClouds.Unwrap().Should().BeEmpty();
        settings.ArtifactCacheDirectory.Unwrap().Should().Be(IOUri.FromFilePath(Path.GetTempPath()));
    }

    [TestMethod]
    [DataRow("cache")]
    [DataRow("./cache")]
    [DataRow("~cache")]
    [DataRow("~")]
    [DataRow("~/cache")]
    [DataRow("$HOME/cache")]
    public void ArtifactCacheDirectory_NonAbsolutePath_FailsWithError(string value)
    {
        CreateSettings(value).ArtifactCacheDirectory.IsSuccess(out _, out var diagnostic).Should().BeFalse();

        diagnostic!.Code.Should().Be("BCP469");
        diagnostic.Level.Should().Be(DiagnosticLevel.Error);
        diagnostic.Message.Should().Be($"The BICEP_ARTIFACT_CACHE_DIR environment variable value \"{value}\" is not valid. Set it to an absolute path.");
    }
}
