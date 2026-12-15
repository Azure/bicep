// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Utils;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Utils;

[TestClass]
public class IEnvironmentExtensionsTests
{
    private static readonly IEnvironment EnvironmentWithFakeHome = FakeEnvironment.Default with { HomeDirectory = "/home/test" };

    [TestMethod]
    [DataRow("~", "/home/test")]
    [DataRow("~/", "/home/test/")]
    [DataRow("~\\", "/home/test\\")]
    [DataRow("~/foo/bar", "/home/test/foo/bar")]
    [DataRow("~\\foo\\bar", "/home/test\\foo\\bar")]
    public void ExpandPath_LeadingTilde_ExpandsToHomeDirectory(string path, string expected)
    {
        EnvironmentWithFakeHome.ExpandPath(path).Should().Be(expected);
    }

    [TestMethod]
    [DataRow("~foo")]
    [DataRow("foo/~")]
    [DataRow("%USERPROFILE%/cache")]
    [DataRow("$HOME/cache")]
    [DataRow("")]
    public void ExpandPath_NoLeadingTilde_ReturnsPathUnchanged(string path)
    {
        EnvironmentWithFakeHome.ExpandPath(path).Should().Be(path);
    }
}
