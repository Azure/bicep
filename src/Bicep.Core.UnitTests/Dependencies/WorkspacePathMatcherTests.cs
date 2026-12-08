// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Dependencies;
using Bicep.IO.Abstraction;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Dependencies;

[TestClass]
public class WorkspacePathMatcherTests
{
    [TestMethod]
    [DataRow("/repo/", "/repo/main.bicep", "main.bicep")]
    [DataRow("/repo", "/repo/main.bicep", "main.bicep")]
    [DataRow("/repo/", "/repo/modules/net/main.bicep", "modules/net/main.bicep")]
    [DataRow("/repo", "/repo/modules/net/main.bicep", "modules/net/main.bicep")]
    [DataRow("/repo/", "/shared/common.bicep", "../shared/common.bicep")]
    public void GetNormalizedRelativePath_NormalizesRelativePathsWithOrWithoutTrailingSlash(
        string workingDirectory,
        string filePath,
        string expected)
    {
        var actual = WorkspacePathMatcher.GetNormalizedRelativePath(
            IOUri.FromFilePath(filePath),
            IOUri.FromFilePath(workingDirectory));

        actual.Should().Be(expected);
    }

    [TestMethod]
    [DataRow("tests/**", "tests/e2e/main.test.bicep", true)]
    [DataRow("tests/**", "main.bicep", false)]
    [DataRow("**/tests/**", "modules/net/tests/main.test.bicep", true)]
    [DataRow("**/tests/**", "tests/main.test.bicep", true)]
    [DataRow("./tests/**", "tests/main.test.bicep", true)]
    [DataRow("tests\\**", "tests/e2e/main.test.bicep", true)]
    [DataRow("../shared/**", "../shared/mod.bicep", true)]
    [DataRow("../shared/mod.bicep", "../shared/mod.bicep", true)]
    [DataRow("..\\..\\shared\\**", "../../shared/mod.bicep", true)]
    [DataRow("../shared/**", "../../shared/mod.bicep", false)]
    [DataRow("../shared/**", "shared/mod.bicep", false)]
    [DataRow("shared/**", "../shared/mod.bicep", false)]
    [DataRow("*.test.bicep", "main.test.bicep", true)]
    [DataRow("*.test.bicep", "tests/main.test.bicep", false)]
    [DataRow("bicepconfig.json", "bicepconfig.json", true)]
    [DataRow("**/bicepconfig.json", "app/bicepconfig.json", true)]
    public void CreateExclusionPredicate_MatchesExpectedGlobs(string pattern, string path, bool expected)
    {
        var predicate = WorkspacePathMatcher.CreateExclusionPredicate([pattern]);

        predicate(path).Should().Be(expected);
    }

    [TestMethod]
    public void CreateExclusionPredicate_EmptyOrBlankPatterns_NeverExcludes()
    {
        WorkspacePathMatcher.CreateExclusionPredicate([])("main.bicep").Should().BeFalse();
        WorkspacePathMatcher.CreateExclusionPredicate(["", "   "])("main.bicep").Should().BeFalse();
    }

    [TestMethod]
    public void CreateExclusionPredicate_CaseSensitivityMatchesPlatform()
    {
        var predicate = WorkspacePathMatcher.CreateExclusionPredicate(["Tests/**"]);

        predicate("tests/main.bicep").Should().Be(OperatingSystem.IsWindows());
    }
}
