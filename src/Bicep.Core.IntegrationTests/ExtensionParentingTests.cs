// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Bicep.Types;
using Azure.Bicep.Types.Concrete;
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
public class ExtensionParentingTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task Parent_identifiers_are_projected_into_flat_properties(bool nested, bool moduleExtensionConfigs)
    {
        var source = nested ? """
            resource p 'ext:Example/parents@v1' = {
              key: 'parent'
              resource child 'children' = {
                key: 'leaf'
              }
            }
            """ : """
            resource p 'ext:Example/parents@v1' = {
              key: 'parent'
            }
            resource child 'ext:Example/parents/children@v1' = {
              parent: p
              key: 'leaf'
            }
            """;
        var result = await Compile(source, moduleExtensionConfigs: moduleExtensionConfigs);
        result.Should().NotHaveAnyDiagnostics();
        var child = Child(result.Template!);
        child["properties"].Should().DeepEqual(JObject.Parse("""{"key":"leaf","parentKey":"parent"}"""));
        child["dependsOn"].Should().DeepEqual(new JArray("p"));
        child[moduleExtensionConfigs ? "extension" : "import"]!.Value<string>().Should().Be("ext");
    }

    [TestMethod]
    public async Task Same_leaf_under_different_parents_preserves_each_identity()
    {
        var result = await Compile("""
            resource p 'ext:Example/parents@v1' = {
              key: 'one'
              resource c 'children' = {
                key: 'leaf'
              }
            }
            resource q 'ext:Example/parents@v1' = {
              key: 'two'
              resource c 'children' = {
                key: 'leaf'
              }
            }
            """);
        result.Should().NotHaveAnyDiagnostics();
        var children = ((JObject)result.Template!["resources"]!).Properties()
            .Select(p => p.Value).Where(r => r["type"]!.Value<string>()!.Contains("/children")).ToArray();
        children.Should().HaveCount(2);
        children.Select(c => c["properties"]!["key"]!.Value<string>()).Should().Equal("leaf", "leaf");
        children.Select(c => c["properties"]!["parentKey"]!.Value<string>()).Should().BeEquivalentTo("one", "two");
    }

    [TestMethod]
    public async Task Nonliteral_existing_parent_uses_declared_key_without_reference()
    {
        var result = await Compile("""
            param parentKey string
            resource p 'ext:Example/parents@v1' existing = {
              key: parentKey
            }
            resource child 'ext:Example/parents/children@v1' = {
              parent: p
              key: 'leaf'
            }
            """);
        result.Should().NotHaveAnyDiagnostics();
        Child(result.Template!)["properties"]!["parentKey"]!.Value<string>().Should().Be("[parameters('parentKey')]");
        Child(result.Template!)["dependsOn"].Should().BeNull();
    }

    [TestMethod]
    public async Task Parent_collection_projection_substitutes_item_and_index_in_child_context()
    {
        var result = await Compile("""
            param names array
            resource parents 'ext:Example/parents@v1' = [for (name, i) in names: {
              key: '${name}-${i}'
            }]
            resource children 'ext:Example/parents/children@v1' = [for j in range(0, length(names)): {
              parent: parents[j]
              key: 'leaf'
            }]
            """);
        result.Should().NotHaveAnyDiagnostics();
        var child = Child(result.Template!);
        child["properties"]!["parentKey"]!.Value<string>().Should().Be(
            "[format('{0}-{1}', parameters('names')[range(0, length(parameters('names')))[copyIndex()]], range(0, length(parameters('names')))[copyIndex()])]");
        child["dependsOn"]!.ToString().Should().Contain("parents[").And.NotContain("reference(");
    }

    [TestMethod]
    public async Task Nested_conditions_and_child_loop_are_preserved()
    {
        var result = await Compile("""
            param enabled bool
            param count int
            resource p 'ext:Example/parents@v1' = if (enabled) {
              key: 'parent'
              resource children 'children' = [for i in range(0, count): if (i > 0) {
                key: 'leaf-${i}'
              }]
            }
            """);
        result.Should().NotHaveAnyDiagnostics();
        var child = Child(result.Template!);
        child["condition"]!.Value<string>().Should().Be("[and(parameters('enabled'), greater(range(0, parameters('count'))[copyIndex()], 0))]");
        child["copy"]!["count"]!.Value<string>().Should().Be("[length(range(0, parameters('count')))]");
        child["properties"]!["parentKey"]!.Value<string>().Should().Be("parent");
        child["dependsOn"].Should().DeepEqual(new JArray("p"));
    }

    [TestMethod]
    [DataRow("legacy")]
    [DataRow("explicit")]
    [DataRow("nested")]
    public async Task Optional_parent_preserves_legacy_composite_or_projects_native_key(string mode)
    {
        var native = mode != "legacy";
        var body = native ? "parent: p\n name: 'leaf'" : "name: 'parent/leaf'";
        var parentDeclaration = native ? """
            resource p 'ext:Example/apps@v1' existing = {
              key: 'parent'
            }
            """ : "";
        var source = mode == "nested" ? """
            resource p 'ext:Example/apps@v1' existing = {
              key: 'parent'
              resource child 'credentials' = {
                name: 'leaf'
              }
            }
            """ : $$"""
            {{parentDeclaration}}
            resource child 'ext:Example/apps/credentials@v1' = {
              {{body}}
            }
            """;
        var result = await Compile(source);
        result.Should().NotHaveAnyDiagnostics();
        var child = ((JObject)result.Template!["resources"]!).Properties().Select(p => p.Value)
            .Single(r => r["type"]!.Value<string>()!.Contains("/credentials"));
        child["properties"].Should().DeepEqual(native
            ? JObject.Parse("""{"name":"leaf","key":"parent"}""")
            : JObject.Parse("""{"name":"parent/leaf"}"""));
    }

    [TestMethod]
    [DataRow("missing", "BCP035")]
    [DataRow("wrong", "BCP171")]
    [DataRow("namespace", "BCP210")]
    [DataRow("spoof", "BCP073")]
    [DataRow("nested-explicit", "BCP073")]
    [DataRow("wrong-nested-parent", "BCP171")]
    [DataRow("projection", "BCP171")]
    [DataRow("optional-source", "BCP171")]
    [DataRow("readonly", "BCP173")]
    [DataRow("any", "BCP240")]
    [DataRow("unopted-explicit", "BCP171")]
    [DataRow("nonidentifier-source", "BCP171")]
    [DataRow("untyped-source", "BCP171")]
    [DataRow("invalid-target-type", "BCP171")]
    [DataRow("reserved-target", "BCP171")]
    [DataRow("unsupported-version", "BCP209")]
    [DataRow("read-parent", "BCP077")]
    public async Task Invalid_relationships_fail_closed(string scenario, string diagnosticCode)
    {
        var source = scenario switch
        {
            "missing" => """
                resource child 'ext:Example/parents/children@v1' = { key: 'leaf' }
                """,
            "wrong" => """
                resource p 'ext:Example/apps@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' = { parent: p, key: 'leaf' }
                """,
            "namespace" => """
                extension './extension.tgz' as other
                resource p 'other:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' = { parent: p, key: 'leaf' }
                """,
            "spoof" => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' = { parent: p, key: 'leaf', parentKey: 'spoof' }
                """,
            "nested-explicit" => """
                resource p 'ext:Example/parents@v1' = {
                  key: 'parent'
                  resource child 'children' = { parent: p, key: 'leaf' }
                }
                """,
            "wrong-nested-parent" => """
                resource p 'ext:Example/parents@v1' = {
                  key: 'parent'
                  resource child 'children' = { key: 'leaf' }
                }
                """,
            "readonly" => """
                resource p 'ext:Example/parents@v1' existing = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' existing = { parent: p, key: 'leaf', value: 'write' }
                """,
            "any" => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' = { parent: any(p), key: 'leaf' }
                """,
            "unopted-explicit" => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/legacy@v1' = { parent: p, key: 'leaf' }
                """,
            "untyped-source" => """
                resource p 'ext:Example/parents@v1' = { key: any('parent') }
                resource child 'ext:Example/parents/children@v1' = { parent: p, key: 'leaf' }
                """,
            "unsupported-version" => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v0' = { parent: p, key: 'leaf' }
                """,
            "read-parent" => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' = { parent: p, key: 'leaf' }
                output relationship object = child.parent
                """,
            _ => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' = { parent: p, key: 'leaf' }
                """,
        };
        // Bicep object members use newlines, not comma separators.
        source = source.Replace(", ", "\n");
        var result = await Compile(source, scenario);
        result.Diagnostics.Should().Contain(d => d.Code == diagnosticCode && d.Level == DiagnosticLevel.Error);
        result.Template.Should().BeNull();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Configured_extension_parent_must_use_the_same_instance(bool nested)
    {
        var source = nested ? """
            extension './extension.tgz' with { tenant: 'two' } as other
            resource p 'ext:Example/parents@v1' = {
              key: 'one'
              resource child 'children' = { key: 'leaf' }
            }
            resource q 'other:Example/parents@v1' = {
              key: 'two'
              resource child 'children' = { key: 'leaf' }
            }
            """ : """
            extension './extension.tgz' with { tenant: 'two' } as other
            resource p 'other:Example/parents@v1' = { key: 'parent' }
            resource child 'ext:Example/parents/children@v1' = {
              parent: p
              key: 'leaf'
            }
            """;
        var result = await Compile(source, "configuration");
        if (nested)
        {
            result.Should().NotHaveAnyDiagnostics();
            result.Template!["resources"]!["p::child"]!["import"]!.Value<string>().Should().Be("ext");
            result.Template!["resources"]!["p::child"]!["properties"]!["parentKey"]!.Value<string>().Should().Be("one");
            result.Template!["resources"]!["q::child"]!["import"]!.Value<string>().Should().Be("other");
            result.Template!["resources"]!["q::child"]!["properties"]!["parentKey"]!.Value<string>().Should().Be("two");
        }
        else
        {
            result.Diagnostics.Should().Contain(d => d.Code == "BCP210" && d.Level == DiagnosticLevel.Error);
            result.Template.Should().BeNull();
        }
    }

    [TestMethod]
    public async Task Parent_api_version_is_not_part_of_the_relationship_contract()
    {
        var result = await Compile("""
            param parentKey string
            resource p 'ext:Example/parents@v2' existing = { key: parentKey }
            resource child 'ext:Example/parents/children@v1' = {
              parent: p
              key: 'leaf'
            }
            """);
        result.Should().NotHaveAnyDiagnostics();
        Child(result.Template!)["properties"]!["parentKey"]!.Value<string>().Should().Be("[parameters('parentKey')]");
    }

    [TestMethod]
    public async Task Existing_child_identity_and_read_access_are_preserved()
    {
        var result = await Compile("""
            resource p 'ext:Example/parents@v1' existing = { key: 'parent' }
            resource child 'ext:Example/parents/children@v1' existing = {
              parent: p
              key: 'leaf'
            }
            output leaf string = child.key
            """);
        result.Should().NotHaveAnyDiagnostics();
        Child(result.Template!)["existing"]!.Value<bool>().Should().BeTrue();
        Child(result.Template!)["properties"].Should().DeepEqual(JObject.Parse("""{"key":"leaf","parentKey":"parent"}"""));
        result.Template!["outputs"]!["leaf"]!["value"]!.Value<string>().Should().Be("[reference('child').key]");
    }

    [TestMethod]
    public async Task Nested_resources_inside_parent_loops_retain_the_existing_diagnostic()
    {
        var result = await Compile("""
            resource parents 'ext:Example/parents@v1' = [for i in range(0, 2): {
              key: 'parent-${i}'
              resource child 'children' = { key: 'leaf' }
            }]
            """);
        result.Diagnostics.Should().Contain(d => d.Code == "BCP160" && d.Level == DiagnosticLevel.Error);
        result.Template.Should().BeNull();
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("spoof")]
    [DataRow("unopted-explicit")]
    public async Task Provider_warning_policy_cannot_downgrade_parenting_errors(string scenario)
    {
        var source = scenario switch
        {
            "missing" => "resource child 'ext:Example/parents/children@v1' = { key: 'leaf' }",
            "spoof" => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/children@v1' = {
                  parent: p
                  key: 'leaf'
                  parentKey: 'spoof'
                }
                """,
            _ => """
                resource p 'ext:Example/parents@v1' = { key: 'parent' }
                resource child 'ext:Example/parents/legacy@v1' = {
                  parent: p
                  key: 'leaf'
                }
                """,
        };
        var result = await Compile(source, "warning-policy");
        result.Diagnostics.Should().Contain(d => d.Level == DiagnosticLevel.Error);
        result.Template.Should().BeNull();
    }

    [TestMethod]
    public async Task Unopted_flat_resource_is_unchanged()
    {
        var result = await Compile("""
            resource child 'ext:Example/parents/legacy@v1' = {
              key: 'parent/leaf'
            }
            """);
        result.Should().NotHaveAnyDiagnostics();
        result.Template!["resources"]!["child"]!["properties"].Should().DeepEqual(JObject.Parse("""{"key":"parent/leaf"}"""));
    }

    [TestMethod]
    public async Task Unopted_nested_resource_in_an_opted_archive_is_unchanged()
    {
        var result = await Compile("""
            resource p 'ext:Example/parents@v1' = {
              key: 'parent'
              resource child 'legacy' = {
                key: 'parent/leaf'
              }
            }
            """);
        result.Should().NotHaveAnyDiagnostics();
        result.Template!["resources"]!["p::child"]!["properties"].Should().DeepEqual(JObject.Parse("""{"key":"parent/leaf"}"""));
    }

    private static JToken Child(JToken template) => ((JObject)template["resources"]!).Properties()
        .Select(p => p.Value).Single(r => r["type"]!.Value<string>()!.Contains("/children"));

    private static async Task<CompilationHelper.CompilationResult> Compile(string source, string schemaScenario = "", bool moduleExtensionConfigs = false)
    {
        var factory = new TypeFactory([]);
        var text = factory.Create(() => new StringType());
        var resources = new Dictionary<string, CrossFileTypeReference>();
        void AddResource(string name, Dictionary<string, ObjectTypeProperty> properties, string apiVersion = "v1")
        {
            var body = factory.Create(() => new ObjectType(name, properties,
                schemaScenario is "unopted-explicit" or "warning-policy" ? factory.GetReference(factory.Create(() => new AnyType())) : null));
            var resource = factory.Create(() => new ResourceType(name + "@" + apiVersion, factory.GetReference(body), null,
                writableScopes_in: ScopeType.All, readableScopes_in: ScopeType.All));
            resources[name + "@" + apiVersion] = new("types.json", factory.GetIndex(resource));
        }
        ObjectTypeProperty StringProperty(ObjectTypePropertyFlags flags) => new(factory.GetReference(text), flags, null);
        const ObjectTypePropertyFlags identifier = ObjectTypePropertyFlags.Identifier | ObjectTypePropertyFlags.Required | ObjectTypePropertyFlags.DeployTimeConstant;
        var parent = factory.Create(() => new ResourceParentType(schemaScenario == "wrong-nested-parent" ? "Example/apps" : "Example/parents", new Dictionary<string, string>
        {
            [schemaScenario == "reserved-target" ? "parent" : "parentKey"] = schemaScenario == "projection" ? "missingKey" : "key",
        }));
        var optionalParent = factory.Create(() => new ResourceParentType("Example/apps", new Dictionary<string, string> { ["key"] = "key" }));
        var parentFlags = schemaScenario switch
        {
            "optional-source" => ObjectTypePropertyFlags.Identifier,
            "nonidentifier-source" => ObjectTypePropertyFlags.Required | ObjectTypePropertyFlags.DeployTimeConstant,
            _ => identifier,
        };
        AddResource("Example/parents", new() { ["key"] = StringProperty(parentFlags) });
        AddResource("Example/parents", new() { ["key"] = StringProperty(identifier) }, "v2");
        AddResource("Example/apps", new() { ["key"] = StringProperty(identifier) });
        var childProperties = new Dictionary<string, ObjectTypeProperty>
        {
            ["key"] = StringProperty(identifier),
            ["parent"] = new(factory.GetReference(parent), identifier | ObjectTypePropertyFlags.WriteOnly, null),
            ["value"] = StringProperty(ObjectTypePropertyFlags.None),
        };
        if (schemaScenario == "invalid-target-type")
        {
            childProperties["parentKey"] = new(factory.GetReference(factory.Create(() => new BooleanType())), ObjectTypePropertyFlags.ReadOnly, null);
        }
        AddResource("Example/parents/children", childProperties);
        AddResource("Example/apps/credentials", new()
        {
            ["name"] = StringProperty(identifier),
            ["parent"] = new(factory.GetReference(optionalParent), ObjectTypePropertyFlags.Identifier | ObjectTypePropertyFlags.WriteOnly | ObjectTypePropertyFlags.DeployTimeConstant, null),
        });
        AddResource("Example/parents/legacy", new() { ["key"] = StringProperty(identifier) });
        var configuration = schemaScenario == "configuration" ? factory.Create(() => new ObjectType("config", new Dictionary<string, ObjectTypeProperty>
        {
            ["tenant"] = StringProperty(ObjectTypePropertyFlags.Required),
        }, null)) : null;
        var index = new TypeIndex(resources, new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<CrossFileTypeReference>>>(), [],
            new TypeSettings(schemaScenario == "warning-policy" ? "MicrosoftGraph" : "ParentingTest", "1.0.0", false,
                configurationType: configuration is null ? null : new("types.json", factory.GetIndex(configuration))), null);
        var typesTgz = ExtensionResourceTypeHelper.GetTypesTgzBytesFromFiles(
            ("index.json", StreamHelper.GetString(s => TypeSerializer.SerializeIndex(s, index))),
            ("types.json", StreamHelper.GetString(s => TypeSerializer.Serialize(s, factory.GetTypes()))));
        var extension = await LocalExtensionArtifactCodec.Encode(new(typesTgz, []));
        return await CompilationHelper.RestoreAndCompile(new ServiceBuilder().WithFeatureOverrides(new(ModuleExtensionConfigsEnabled: moduleExtensionConfigs)),
            ("main.bicep", new((configuration is null ? "extension './extension.tgz' as ext\n" : "extension './extension.tgz' with { tenant: 'one' } as ext\n") + source)),
            ("extension.tgz", extension));
    }
}
