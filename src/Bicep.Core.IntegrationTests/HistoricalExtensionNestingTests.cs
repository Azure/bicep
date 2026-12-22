// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Bicep.Types;
using Azure.Bicep.Types.Index;
using Azure.Bicep.Types.Serialization;
using Bicep.Core.Artifacts.Codecs;
using Bicep.Core.Diagnostics;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.IntegrationTests;

[TestClass]
public class HistoricalExtensionNestingTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Archive_without_parent_kind_preserves_legacy_nested_properties(bool existing, bool interpolated)
    {
        var existingKeyword = existing ? "existing" : "";
        var key = interpolated ? "'${p.key}/leaf'" : "'parent/leaf'";
        var result = await Compile($$"""
            resource p 'ext:Example/parents@v1' {{existingKeyword}} = {
              key: 'parent'
              resource child 'children' {{existingKeyword}} = {
                key: {{key}}
              }
            }
            output childKey string = p::child.key
            """);

        result.Should().NotHaveAnyDiagnostics();
        var resources = (JObject)result.Template!["resources"]!;
        resources.Properties().Should().HaveCount(2);
        resources["p"]!["properties"].Should().DeepEqual(JObject.Parse("""{"key":"parent"}"""));
        resources["p::child"]!["properties"].Should().DeepEqual(new JObject
        {
            ["key"] = interpolated ? "[format('{0}/leaf', reference('p').key)]" : "parent/leaf",
        });
        if (existing)
        {
            resources["p::child"]!["existing"].Should().DeepEqual(new JValue(true));
        }
        else
        {
            resources["p::child"]!["existing"].Should().BeNull();
        }
    }

    [TestMethod]
    public async Task Archive_without_parent_kind_preserves_legacy_namespace_ambiguity()
    {
        var result = await Compile("""
            extension './historical.tgz' as other
            resource p 'ext:Example/parents@v1' = {
              key: 'parent'
              resource child 'children' = {
                key: 'parent/leaf'
              }
            }
            """);

        result.Diagnostics.Should().Contain(d => d.Code == "BCP264" && d.Level == DiagnosticLevel.Error);
        result.Template.Should().BeNull();
    }

    [TestMethod]
    public async Task Archive_without_parent_kind_preserves_nested_fallback_resolution()
    {
        var result = await Compile("""
            resource p 'ext:Example/parents@v1' = {
              key: 'parent'
              resource child 'unknown' = {
                key: 'parent/leaf'
              }
            }
            """, fallback: true);

        result.Should().HaveDiagnostics(new[]
        {
            ("BCP081", DiagnosticLevel.Warning, "Resource type \"Example/parents/unknown@v1\" does not have types available. Bicep is unable to validate resource properties prior to deployment, but this will not block the resource from being deployed."),
        });
        result.Template!["resources"]!["p::child"]!["properties"].Should().DeepEqual(JObject.Parse("""{"key":"parent/leaf"}"""));
    }

    private static async Task<CompilationHelper.CompilationResult> Compile(string source, bool fallback = false)
    {
        // Historical serialized format deliberately contains no ResourceParentType.
        // In particular, scopeType:0 is the old Unknown sentinel, not modern None.
        const string types = """
            [
              { "$type": "BuiltInType", "kind": 5 },
              {
                "$type": "ObjectType", "name": "LegacyBody",
                "properties": { "key": { "type": { "$ref": "#/0" }, "flags": 25 } }
              },
              {
                "$type": "ResourceType", "name": "Example/parents@v1",
                "body": { "$ref": "#/1" }, "scopeType": 0, "flags": 0
              },
              {
                "$type": "ResourceType", "name": "Example/parents/children@v1",
                "body": { "$ref": "#/1" }, "scopeType": 0, "flags": 0
              }
            ]
            """;
        var index = new TypeIndex(
            new Dictionary<string, CrossFileTypeReference>
            {
                ["Example/parents@v1"] = new("types.json", 2),
                ["Example/parents/children@v1"] = new("types.json", 3),
            },
            new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<CrossFileTypeReference>>>(),
            [],
            new TypeSettings("HistoricalTest", "1.0.0", false),
            fallback ? new("types.json", 3) : null);
        var typesTgz = ExtensionResourceTypeHelper.GetTypesTgzBytesFromFiles(
            ("index.json", StreamHelper.GetString(stream => TypeSerializer.SerializeIndex(stream, index))),
            ("types.json", types));
        var extension = await LocalExtensionArtifactCodec.Encode(new(typesTgz, []));
        return await CompilationHelper.RestoreAndCompile(new ServiceBuilder(),
            ("main.bicep", new("extension './historical.tgz' as ext\n" + source)),
            ("historical.tgz", extension));
    }
}
