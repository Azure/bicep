// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests;

[TestClass]
public class BicepVersionInfoTests
{
    [TestMethod]
    public void ToString_WithCommitRef_IncludesVersionAndCommitRef()
    {
        var versionInfo = new BicepVersionInfo("0.49.2", "0.49.2.1234", "abc1234");

        versionInfo.ToString().Should().Be("0.49.2 (abc1234)");
    }

    [TestMethod]
    public void ToString_WithoutCommitRef_ReturnsVersionOnly()
    {
        var versionInfo = new BicepVersionInfo("0.49.2", "0.49.2.1234", null);

        versionInfo.ToString().Should().Be("0.49.2");
    }

    [TestMethod]
    public void Current_Always_PopulatesVersionAndAssemblyFileVersion()
    {
        BicepVersionInfo.Current.Version.Should().NotBeNullOrWhiteSpace();
        BicepVersionInfo.Current.AssemblyFileVersion.Should().NotBeNullOrWhiteSpace();
    }
}
