// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests;

[TestClass]
public class BicepEnvironmentSettingsTests
{
    private static BicepEnvironmentSettings CreateSettings(string? artifactCacheDir) =>
        BicepEnvironmentSettings.FromEnvironment(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, artifactCacheDir)));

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
    public void ArtifactCacheDirectory_EmptySettings_ReturnsNull()
    {
        BicepEnvironmentSettings.Empty.ArtifactCacheDirectory.IsSuccess(out var directory, out _).Should().BeTrue();
        directory.Should().BeNull();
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

        diagnostic!.Code.Should().Be("BCP468");
        diagnostic.Level.Should().Be(DiagnosticLevel.Error);
        diagnostic.Message.Should().Be($"The BICEP_ARTIFACT_CACHE_DIR environment variable value \"{value}\" is not valid. Set it to an absolute path.");
    }
}
