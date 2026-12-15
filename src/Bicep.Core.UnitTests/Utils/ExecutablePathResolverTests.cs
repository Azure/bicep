// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Utils;
using Bicep.Testing.IO;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Utils;

[TestClass]
public class ExecutablePathResolverTests
{
    [TestMethod]
    public void TryResolveFromPath_ExecutableOnlyInCurrentDirectory_ReturnsNull()
    {
        var fileSet = new MockFileSystemTestFileSet();
        fileSet.AddFile("/repo/tool", "planted");
        fileSet.AddFile("/repo/bin/tool", "planted");
        var environment = (TestEnvironment.Default with { CurrentDirectory = fileSet.GetUri("/repo").GetFilePath() })
            .WithVariables(("PATH", JoinPath(".", "", "bin", fileSet.GetUri("/usr/bin").GetFilePath())));

        var result = ExecutablePathResolver.TryResolveFromPath(environment, fileSet.FileExplorer, "tool");

        result.Should().BeNull();
    }

    [TestMethod]
    public void TryResolveFromPath_ExecutableInMultipleAbsoluteDirectories_ReturnsFirstMatch()
    {
        var fileSet = new MockFileSystemTestFileSet();
        fileSet.AddFile("/first/tool", "first");
        fileSet.AddFile("/second/tool", "second");
        var environment = TestEnvironment.Default.WithVariables(("PATH", JoinPath(
            fileSet.GetUri("/empty").GetFilePath(),
            fileSet.GetUri("/first").GetFilePath(),
            fileSet.GetUri("/second").GetFilePath())));

        var result = ExecutablePathResolver.TryResolveFromPath(environment, fileSet.FileExplorer, "tool");

        result.Should().Be(fileSet.GetUri("/first/tool").GetFilePath());
    }

    [TestMethod]
    public void TryResolveFromPath_InvalidEntryBeforeMatch_SkipsInvalidEntry()
    {
        var fileSet = new MockFileSystemTestFileSet();
        fileSet.AddFile("/tools/tool", "tool");
        var environment = TestEnvironment.Default.WithVariables(("PATH", JoinPath(
            "\\\\?\\invalid",
            fileSet.GetUri("/tools").GetFilePath())));

        var result = ExecutablePathResolver.TryResolveFromPath(environment, fileSet.FileExplorer, "tool");

        result.Should().Be(fileSet.GetUri("/tools/tool").GetFilePath());
    }

    [TestMethod]
    public void TryResolveFromPath_QuotedWindowsEntry_ResolvesExecutable()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Quoted PATH entries are Windows-specific.");
        }

        var fileSet = new MockFileSystemTestFileSet();
        fileSet.AddFile("/Program Files/Tools/tool.exe", "tool");
        var environment = TestEnvironment.Default.WithVariables(("PATH", $" \"{fileSet.GetUri("/Program Files/Tools").GetFilePath()}\" "));

        var result = ExecutablePathResolver.TryResolveFromPath(environment, fileSet.FileExplorer, "tool.exe");

        result.Should().Be(fileSet.GetUri("/Program Files/Tools/tool.exe").GetFilePath());
    }

    private static string JoinPath(params string[] entries) => string.Join(Path.PathSeparator, entries);
}
