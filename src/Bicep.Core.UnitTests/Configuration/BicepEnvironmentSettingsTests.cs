// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Tracing;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.UnitTests.Configuration;

[TestClass]
public class BicepEnvironmentSettingsTests
{
    private static BicepEnvironmentSettings CreateSettings(string? artifactCacheDir) =>
        new(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, artifactCacheDir)), new InMemoryFileExplorer());

    [TestMethod]
    [DataRow(null, new string[0])]
    [DataRow("", new string[0])]
    [DataRow("   ", new string[0])]
    [DataRow("contoso.example.com", new[] { "contoso.example.com" })]
    [DataRow("a.example.com, b.example.com ; *.c.io", new[] { "a.example.com", "b.example.com", "*.c.io" })]
    public void TrustedRegistries_DelimitedList_TrimsAndSplitsEntries(string? value, string[] expected)
    {
        var settings = new BicepEnvironmentSettings(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.TrustedRegistries, value)), new InMemoryFileExplorer());

        settings.TrustedRegistries.Should().Equal(expected);
    }

    [TestMethod]
    [DataRow(null, null, false, TraceVerbosity.Basic)]
    [DataRow("invalid", "invalid", false, TraceVerbosity.Basic)]
    [DataRow("TRUE", "full", true, TraceVerbosity.Full)]
    [DataRow("false", "Full", false, TraceVerbosity.Full)]
    public void Tracing_MixedValues_ParsesEachSettingIndependently(string? enabled, string? verbosity, bool expectedEnabled, TraceVerbosity expectedVerbosity)
    {
        var settings = new BicepEnvironmentSettings(FakeEnvironment.Default.WithVariables(
            (BicepEnvironmentVariables.TracingEnabled, enabled),
            (BicepEnvironmentVariables.TracingVerbosity, verbosity)), new InMemoryFileExplorer());

        settings.TracingEnabled.Should().Be(expectedEnabled);
        settings.TracingVerbosity.Should().Be(expectedVerbosity);
    }

    [TestMethod]
    public void ParameterOverrides_DateAndNull_PreservesJsonTypes()
    {
        var settings = new BicepEnvironmentSettings(FakeEnvironment.Default.WithVariables(
            (BicepEnvironmentVariables.ParametersOverrides, """{"date":"2026-01-01T00:00:00Z","value":null}""")), new InMemoryFileExplorer());

        var overrides = settings.ParameterOverrides.Unwrap();
        overrides["date"].Type.Should().Be(JTokenType.String);
        overrides["value"].Type.Should().Be(JTokenType.Null);
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("[]")]
    [DataRow("{} {}")]
    public void ParameterOverrides_InvalidJsonObject_ReportsVariableName(string value)
    {
        var settings = new BicepEnvironmentSettings(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.ParametersOverrides, value)), new InMemoryFileExplorer());

        settings.ParameterOverrides.IsSuccess(out _, out var error).Should().BeFalse();
        error.Should().Contain(BicepEnvironmentVariables.ParametersOverrides);
    }

    [TestMethod]
    public void ArtifactCacheDirectory_AbsolutePath_ReturnsDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "bicep-cache");

        var directory = CreateSettings(path).ArtifactCacheDirectory.Unwrap();
        directory.Uri.Should().Be(new InMemoryFileExplorer().GetDirectory(IOUri.FromFilePath(path)).Uri);
        directory.Exists().Should().BeFalse();
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    public void ArtifactCacheDirectory_NotSet_ReturnsDirectoryUnderUserProfile(string? value)
    {
        var homeDirectory = Path.Combine(Path.GetTempPath(), "fake-home");
        var environment = (FakeEnvironment.Default with { HomeDirectory = homeDirectory })
            .WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, value));
        var fileExplorer = new InMemoryFileExplorer();
        var settings = new BicepEnvironmentSettings(environment, fileExplorer);

        settings.ArtifactCacheDirectory.IsSuccess(out var directory).Should().BeTrue();
        directory!.Uri.Should().Be(fileExplorer.GetDirectory(IOUri.FromFilePath(homeDirectory)).GetDirectory(".bicep").Uri);
        directory.Exists().Should().BeFalse();
    }

    [TestMethod]
    [DataRow("", null)]
    [DataRow("", "")]
    [DataRow("", "  ")]
    [DataRow("relative/home", null)]
    public void ArtifactCacheDirectory_UnresolvableHomeWithoutOverride_ReturnsDiagnostic(string homeDirectory, string? value)
    {
        var environment = (FakeEnvironment.Default with { HomeDirectory = homeDirectory })
            .WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, value));
        var settings = new BicepEnvironmentSettings(environment, new InMemoryFileExplorer());

        settings.ArtifactCacheDirectory.IsSuccess(out var directory, out var diagnostic).Should().BeFalse();
        directory.Should().BeNull();
        diagnostic!.Code.Should().Be("BCP477");
        diagnostic.Level.Should().Be(DiagnosticLevel.Error);
        diagnostic.Message.Should().Be("Unable to determine the default artifact cache directory because the user profile directory could not be resolved. Set the BICEP_ARTIFACT_CACHE_DIR environment variable to an absolute path.");
    }

    [TestMethod]
    public void ArtifactCacheDirectory_EmptyHomeWithAbsoluteOverride_ReturnsOverride()
    {
        var path = Path.Combine(Path.GetTempPath(), "bicep-cache");
        var environment = (FakeEnvironment.Default with { HomeDirectory = "" })
            .WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, path));
        var fileExplorer = new InMemoryFileExplorer();
        var settings = new BicepEnvironmentSettings(environment, fileExplorer);

        var directory = settings.ArtifactCacheDirectory.Unwrap();
        directory.Uri.Should().Be(fileExplorer.GetDirectory(IOUri.FromFilePath(path)).Uri);
        directory.Exists().Should().BeFalse();
    }

    [TestMethod]
    public void Constructor_EnvironmentChangesBeforeFirstAccess_UsesOriginalValues()
    {
        var environment = new Mock<IEnvironment>(MockBehavior.Strict);
        var values = new Dictionary<string, string>
        {
            [BicepEnvironmentVariables.TrustedClouds] = "[]",
            [BicepEnvironmentVariables.ParametersOverrides] = """{"count":42}""",
            [BicepEnvironmentVariables.ArtifactCacheDir] = Path.GetTempPath(),
        };
        environment.Setup(x => x.GetVariable(It.IsAny<string>())).Returns((string name) => values.GetValueOrDefault(name));

        var fileExplorer = new InMemoryFileExplorer();
        var settings = new BicepEnvironmentSettings(environment.Object, fileExplorer);
        values.Clear();
        values[BicepEnvironmentVariables.TrustedClouds] = "invalid";

        settings.TrustedClouds.Unwrap().Should().BeEmpty();
        settings.ParameterOverrides.Unwrap()["count"].Value<int>().Should().Be(42);
        settings.ArtifactCacheDirectory.Unwrap().Uri.Should().Be(fileExplorer.GetDirectory(IOUri.FromFilePath(Path.GetTempPath())).Uri);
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
        CreateSettings(value).ArtifactCacheDirectory.IsSuccess(out var directory, out var diagnostic).Should().BeFalse();

        directory.Should().BeNull();
        diagnostic!.Code.Should().Be("BCP469");
        diagnostic.Level.Should().Be(DiagnosticLevel.Error);
        diagnostic.Message.Should().Be($"The BICEP_ARTIFACT_CACHE_DIR environment variable value \"{value}\" is not valid. Set it to an absolute path.");
    }
}
