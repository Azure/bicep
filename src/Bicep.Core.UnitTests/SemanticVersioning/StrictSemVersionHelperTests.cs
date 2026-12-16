// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.SemanticVersioning;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.SemanticVersioning;

[TestClass]
public class StrictSemVersionHelperTests
{
    [TestMethod]
    [DataRow("0.6.0")]
    [DataRow("0.33.1")]
    [DataRow("1.0.0")]
    [DataRow("0.1.8-preview")]
    [DataRow("1.2.3-rc.1+build.42")]
    public void TryParse_ValidStrictSemVer_ReturnsTrue(string value)
    {
        StrictSemVersionHelper.TryParse(value, out var parsed).Should().BeTrue();
        parsed.Should().NotBeNull();
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("latest")]
    [DataRow("v1.0.0")]
    [DataRow("1.0")]
    [DataRow("01.0.0")]
    [DataRow("2025-01-01")]
    public void TryParse_NonStrictSemVer_ReturnsFalse(string? value)
    {
        StrictSemVersionHelper.TryParse(value, out var parsed).Should().BeFalse();
        parsed.Should().BeNull();
    }

    [TestMethod]
    public void GetLatestNewerVersion_IgnoresNonSemVerTags_AndReturnsHighest()
    {
        var result = StrictSemVersionHelper.GetLatestNewerVersion(
            ["latest", "0.5.0", "0.6.0", "0.6.1", "0.6.10", "v0.9.0", "0.10.0-preview", "0.10.0", "1.0.0+first", "1.0.0+second", "not-a-version"],
            "0.6.0");

        result.Should().Be("1.0.0+first");
    }

    [TestMethod]
    public void GetLatestNewerVersion_EmptyOrUpToDate_ReturnsNull()
    {
        StrictSemVersionHelper.GetLatestNewerVersion([], "0.6.0").Should().BeNull();
        StrictSemVersionHelper.GetLatestNewerVersion(["0.4.0", "0.5.9", "0.6.0", "0.6.0+build.2"], "0.6.0+build.1").Should().BeNull();
    }

    [TestMethod]
    public void GetLatestNewerVersion_PrereleaseCurrent_ConsidersNewerPrereleasesAndStable()
    {
        StrictSemVersionHelper.GetLatestNewerVersion(
            ["0.9.9", "0.10.0-alpha.1", "0.10.0-alpha.2", "0.10.0-alpha.10", "0.10.0-beta.1"],
            "0.10.0-alpha.1").Should().Be("0.10.0-beta.1");

        StrictSemVersionHelper.GetLatestNewerVersion(
            ["0.9.9", "0.10.0-alpha.1", "0.10.0-beta.1", "0.10.0"],
            "0.10.0-alpha.1").Should().Be("0.10.0");
    }

    [TestMethod]
    public void GetLatestNewerVersion_NonSemVerCurrent_ReturnsNull()
    {
        StrictSemVersionHelper.GetLatestNewerVersion(["1.0.0", "2.0.0"], "latest").Should().BeNull();
    }

    [TestMethod]
    public void ParseAndSortAscending_IgnoresNonSemVerTags_AndOrdersAscending()
    {
        var result = StrictSemVersionHelper.ParseAndSortAscending(
            ["1.0.0", "latest", "0.1.8-preview", "0.2.0-preview", "v2.0.0", "0.1.9-preview"]);

        result.Select(x => x.Version).Should().Equal("0.1.8-preview", "0.1.9-preview", "0.2.0-preview", "1.0.0");
    }
}
