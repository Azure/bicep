// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Dependencies;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Dependencies;

[TestClass]
public class BicepConfigJsonEditorTests
{
    [TestMethod]
    public void TryFindBicepVersion_WithCommentsTrailingCommasAndCrlf_ReportsOpeningQuotePositionAndPreservesFormatting()
    {
        var content =
            "{\r\n" +
            "  // Pin Bicep CLI — café\r\n" +
            "  \"bicep\": {\r\n" +
            "    \"version\": \"0.33.1\", // trailing comment\r\n" +
            "  },\r\n" +
            "  \"extensions\": {\r\n" +
            "    \"microsoftGraphV1\": \"br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview\",\r\n" +
            "  },\r\n" +
            "}\r\n";

        var versionLoc = BicepConfigJsonEditor.TryFindBicepVersion(content);
        versionLoc.Should().NotBeNull();
        versionLoc!.Value.Should().Be("0.33.1");
        versionLoc.Line.Should().Be(4);
        versionLoc.Column.Should().Be(16);
        content[versionLoc.Span.Position].Should().Be('"');
        content[versionLoc.Span.Position + versionLoc.Span.Length - 1].Should().Be('"');

        var updated = BicepConfigJsonEditor.ReplaceStringLiteral(content, versionLoc, "0.34.44");
        var expected = content.Replace("\"0.33.1\"", "\"0.34.44\"");
        updated.Should().Be(expected);
        updated.Should().Contain("\r\n");
    }

    [TestMethod]
    public void TryFindExtensionEntry_FindsSpecificEntryAndReplacesWithoutTouchingOthers()
    {
        var content = """
            {
              "extensions": {
                "az": "builtin:",
                "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview",
                "k8s": "br/public:extensions/kubernetes:1.0.0"
              }
            }
            """;

        var graphEntry = BicepConfigJsonEditor.TryFindExtensionEntry(content, "microsoftGraphV1");
        graphEntry.Should().NotBeNull();
        graphEntry!.Line.Should().Be(4);
        graphEntry.Column.Should().Be(25);

        var k8sEntry = BicepConfigJsonEditor.TryFindExtensionEntry(content, "k8s");
        k8sEntry.Should().NotBeNull();
        k8sEntry!.Value.Should().Be("br/public:extensions/kubernetes:1.0.0");

        var updated = BicepConfigJsonEditor.ReplaceStringLiteral(
            content,
            graphEntry,
            "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0-preview");

        updated.Should().Contain("\"az\": \"builtin:\"");
        updated.Should().Contain("\"microsoftGraphV1\": \"br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0-preview\"");
        updated.Should().Contain("\"k8s\": \"br/public:extensions/kubernetes:1.0.0\"");
    }

    [TestMethod]
    public void TryFindBicepVersion_WithDuplicateKeys_MatchesLastWinsSemantics()
    {
        var content = """
            {
              "bicep": {
                "version": "0.30.0",
                "version": "0.33.1"
              }
            }
            """;

        var versionLoc = BicepConfigJsonEditor.TryFindBicepVersion(content);
        versionLoc.Should().NotBeNull();
        versionLoc!.Value.Should().Be("0.33.1");
        versionLoc.Line.Should().Be(4);

        var updated = BicepConfigJsonEditor.ReplaceStringLiteral(content, versionLoc, "0.34.44");
        updated.Should().Contain("\"version\": \"0.30.0\"");
        updated.Should().Contain("\"version\": \"0.34.44\"");
    }

    [TestMethod]
    public void TryFindExtensionEntry_WithDuplicateKeysAndDuplicateSections_MatchesLastWinsSemantics()
    {
        var content = """
            {
              "extensions": {
                "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.7-preview",
                "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview"
              },
              "extensions": {
                "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.9-preview"
              }
            }
            """;

        var entry = BicepConfigJsonEditor.TryFindExtensionEntry(content, "microsoftGraphV1");
        entry.Should().NotBeNull();
        entry!.Value.Should().Be("br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.9-preview");
        entry.Line.Should().Be(7);
    }

    [TestMethod]
    public void TryFindBicepVersion_MatchesConfigurationMergerNullAndSectionOverrideSemantics()
    {
        // Null duplicate value is ignored (earlier string survives).
        var nullOverride = """
            {
              "bicep": {
                "version": "0.33.1",
                "version": null
              }
            }
            """;
        BicepConfigJsonEditor.TryFindBicepVersion(nullOverride)?.Value.Should().Be("0.33.1");

        // Non-null non-string duplicate value replaces earlier string.
        var intOverride = """
            {
              "bicep": {
                "version": "0.33.1",
                "version": 42
              }
            }
            """;
        BicepConfigJsonEditor.TryFindBicepVersion(intOverride).Should().BeNull();

        // Duplicate null section is ignored; non-null non-object section clears earlier match.
        var nullSection = """
            {
              "bicep": { "version": "0.33.1" },
              "bicep": null
            }
            """;
        BicepConfigJsonEditor.TryFindBicepVersion(nullSection)?.Value.Should().Be("0.33.1");

        var arraySection = """
            {
              "bicep": { "version": "0.33.1" },
              "bicep": []
            }
            """;
        BicepConfigJsonEditor.TryFindBicepVersion(arraySection).Should().BeNull();
    }

    [TestMethod]
    public void TryFindBicepVersion_RejectsTrailingGarbageAndMalformedUnicodeEscapes_AndSupportsBom()
    {
        BicepConfigJsonEditor.TryFindBicepVersion("""{"bicep":{"version":"0.33.1"}} garbage""").Should().BeNull();
        BicepConfigJsonEditor.TryFindBicepVersion("""{"bicep":{"version":"\uD800"}}""").Should().BeNull();

        var withBom = "\uFEFF{\"bicep\":{\"version\":\"0.33.1\"}}";
        var loc = BicepConfigJsonEditor.TryFindBicepVersion(withBom);
        loc.Should().NotBeNull();
        loc!.Value.Should().Be("0.33.1");
        BicepConfigJsonEditor.ReplaceStringLiteral(withBom, loc, "0.34.44")
            .Should().Be("\uFEFF{\"bicep\":{\"version\":\"0.34.44\"}}");
    }

    [TestMethod]
    public void ReplaceStringLiterals_AppliesDisjointEditsAndRejectsOverlaps()
    {
        var content = """
            {
              "bicep": { "version": "0.33.1" },
              "extensions": { "k8s": "br/public:extensions/kubernetes:1.0.0" }
            }
            """;

        var versionLoc = BicepConfigJsonEditor.TryFindBicepVersion(content)!;
        var k8sLoc = BicepConfigJsonEditor.TryFindExtensionEntry(content, "k8s")!;

        var updated = BicepConfigJsonEditor.ReplaceStringLiterals(
            content,
            [
                (versionLoc, "0.34.44-preview+build.1"),
                (k8sLoc, "br/public:extensions/kubernetes:2.0.0"),
            ]);

        updated.Should().Be(
            content
                .Replace("\"0.33.1\"", "\"0.34.44-preview+build.1\"")
                .Replace("\"br/public:extensions/kubernetes:1.0.0\"", "\"br/public:extensions/kubernetes:2.0.0\""));

        Action duplicate = () => BicepConfigJsonEditor.ReplaceStringLiterals(
            content,
            [(versionLoc, "0.34.1"), (versionLoc, "0.34.2")]);
        duplicate.Should().Throw<ArgumentException>();
    }

    [TestMethod]
    public void VerifyStringLiteral_RequiresExactSpanAndHandlesMalformedEscapes()
    {
        var original = """{"extensions":{"k8s":"br\u002Fpublic:extensions/kubernetes:1.0.0"}}""";
        var loc = BicepConfigJsonEditor.TryFindExtensionEntry(original, "k8s")!;

        BicepConfigJsonEditor.VerifyStringLiteral(original, loc).Should().BeTrue();

        // Replacing \u002F with / keeps the decoded value identical but shortens the literal by 5 chars.
        var shortened = """{"extensions":{"k8s":"br/public:extensions/kubernetes:1.0.0"}}     """;
        BicepConfigJsonEditor.VerifyStringLiteral(shortened, loc).Should().BeFalse();

        // Malformed Unicode surrogate escape should return false rather than throwing InvalidOperationException.
        var malformed = """{"extensions":{"k8s":"\uD800                                   "}}""";
        BicepConfigJsonEditor.VerifyStringLiteral(malformed, loc).Should().BeFalse();
    }
}
