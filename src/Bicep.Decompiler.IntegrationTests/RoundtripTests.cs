// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Parsing;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Json;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.Abstraction;
using Bicep.Testing;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler.IntegrationTests;

[TestClass]
public class RoundtripTests
{
    internal static async Task VerifyRoundtrip(
        string source,
        bool symbolic = true,
        string? equivalentBecause = null,
        Action<JToken>? transformExpected = null,
        string? configuration = null,
        params (string path, string contents)[] additionalFiles)
    {
        var config = configuration ?? (symbolic ? """{"experimentalFeaturesEnabled":{"symbolicNameCodegen":true}}""" : "{}");
        var expected = CompileOriginal(source, config, additionalFiles);
        expected["resources"].Should().BeOfType(symbolic ? typeof(JObject) : typeof(JArray));

        var files = await Decompile(expected);
        transformExpected?.Invoke(expected);
        VerifyRecompilation(expected, files, config);

        if (equivalentBecause is not null)
        {
            equivalentBecause.Should().NotBeNullOrWhiteSpace();
            return;
        }

        files.Keys.Should().BeEquivalentTo(["main.bicep", .. additionalFiles.Select(x => x.path)]);
        Tokens(files["main.bicep"]).Should().Equal(Tokens(source));
        foreach (var (path, contents) in additionalFiles)
        {
            Tokens(files[path]).Should().Equal(Tokens(contents), "the source of {0} should be preserved", path);
        }
    }

    internal static IEnumerable<string> Tokens(string text)
    {
        var lexer = new Lexer(new SlidingTextWindow(text), new DiagnosticTree());
        lexer.Lex();
        return lexer.GetTokens().Where(token => token.Type != TokenType.NewLine).Select(token => token.Text);
    }

    internal static JToken CompileOriginal(string source, string config, params (string path, string contents)[] additionalFiles)
    {
        var original = CompilationHelper.Compile(new ServiceBuilder(), [("main.bicep", source), .. additionalFiles, ("bicepconfig.json", config)]);
        original.Should().GenerateATemplate();
        return original.Template!;
    }

    internal static async Task<IReadOnlyDictionary<string, string>> Decompile(JToken template)
    {
        var result = await new TestDecompiler().Decompile(IOUri.FromFilePath("/main.bicep"), template.ToString());
        return result.FilesToSave.ToDictionary(x => x.Key.Path.TrimStart('/'), x => x.Value);
    }

    internal static CompilationHelper.CompilationResult Recompile(IReadOnlyDictionary<string, string> files, string config) =>
        CompilationHelper.Compile(new ServiceBuilder(), [.. files.Select(x => (x.Key, x.Value)), ("bicepconfig.json", config)]);

    internal static void VerifyRecompilation(JToken expected, IReadOnlyDictionary<string, string> files, string config)
    {
        var recompiled = Recompile(files, config);
        recompiled.Should().GenerateATemplate();
        var actual = recompiled.Template!;
        foreach (var template in new[] { expected, actual })
        {
            RemoveGeneratorMetadata(template);
        }
        JsonAssert.AreEqual(expected, actual);
    }

    internal static void RemoveGeneratorMetadata(JToken template)
    {
        template["metadata"]?["_generator"]?.Parent?.Remove();
        var resources = template["resources"] is JObject symbols ? symbols.Properties().Select(p => p.Value) : template["resources"]!.Children();
        foreach (var resource in resources)
        {
            if (resource["type"]?.Value<string>() == "Microsoft.Resources/deployments" && resource["properties"]?["template"] is JObject nested)
            {
                RemoveGeneratorMetadata(nested);
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Variable_and_output_loops_preserve_item_and_index(bool symbolic)
    {
        await VerifyRoundtrip("""
            param names array

            var labels = [for item in names: 'label-${item}']

            output results array = [for (item, i) in labels: '${i}-${item}']
            """, symbolic);
    }

    public static IEnumerable<(bool symbolic, string condition, bool batched)> CollectionCases =>
        from symbolic in new[] { false, true }
        from condition in new[] { "", "if (enabled) ", "if (item.enabled) " }
        from batched in new[] { false, true }
        select (symbolic, condition, batched);

    [TestMethod]
    [DynamicData(nameof(CollectionCases))]
    public async Task Resource_collection(bool symbolic, string condition, bool batched)
    {
        await VerifyRoundtrip($$"""
            param accounts array
            param enabled bool

            {{(batched ? "@batchSize(2)\n" : "")}}resource stores 'Microsoft.Storage/storageAccounts@2022-09-01' = [
              for (item, i) in accounts: {{condition}}{
                name: '${item.name}-${i}'
                location: 'westus'
                kind: 'StorageV2'
                sku: {
                  name: 'Standard_LRS'
                }
              }
            ]
            """, symbolic, symbolic ? null : "Classic ARM infers the resource identifier from its name.",
            symbolic ? null : ExpectInferredCollectionName);
    }

    [TestMethod]
    [DynamicData(nameof(CollectionCases))]
    public async Task Module_collection_with_parameter_loop(bool symbolic, string condition, bool batched)
    {
        await VerifyRoundtrip($$"""
            param accounts array
            param enabled bool
            param names array

            {{(batched ? "@batchSize(2)\n" : "")}}module stores './child.bicep' = [
              for (item, i) in accounts: {{condition}}{
                name: '${item.name}-${i}'
                params: {
                  names: [for n in names: '${item.name}-${n}']
                }
              }
            ]
            """, symbolic, "Nested deployments are extracted to generated module paths.",
            symbolic ? null : ExpectInferredCollectionName,
            additionalFiles: [("child.bicep", "param names array\noutput result string = names[0]")]);
    }

    private static void ExpectInferredCollectionName(JToken template)
    {
        var copy = template["resources"]![0]!["copy"]!;
        copy["name"]!.Value<string>().Should().Be("stores");
        copy["name"] = "accounts_name";
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Module_and_parameter_loops_with_the_same_copy_name(bool symbolic)
    {
        await VerifyRoundtrip("""
            module value 'child.bicep' = [for n in range(0, 2): {
              name: 'value${n}'
              params: {
                p: [for j in range(0, 3): n * 10 + j]
              }
            }]
            """, symbolic, "Module paths and loop variables are inferred.",
            symbolic ? null : template => template["resources"]![0]!["copy"]!["name"] = "value_0_2",
            additionalFiles: [("child.bicep", "param p array")]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Resource_and_property_loops_with_the_same_copy_name(bool symbolic)
    {
        await VerifyRoundtrip("""
            resource subnets 'Microsoft.Network/virtualNetworks@2022-09-01' = [for n in range(0, 2): {
              name: 'subnets${n}'
              location: 'westus'
              properties: {
                subnets: [for j in range(0, 3): {
                  name: '${n}-${j}'
                }]
              }
            }]
            """, symbolic, "Loop variables are inferred.",
            symbolic ? null : template => template["resources"]![0]!["copy"]!["name"] = "subnets_0_2");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Simplified_loop_does_not_capture_an_unused_lambda_parameter(bool symbolic)
    {
        await VerifyRoundtrip("""
            param ns array
            output result array = [for n in ns: map(['x'], item => n)]
            """, symbolic, "The inferred item name must not collide with the lambda parameter.");
    }

    [TestMethod]
    public async Task Generated_range_does_not_bind_to_a_parameter()
    {
        var files = await Decompile(CompileOriginal("""
            param range int
            param names array
            output result array = [for (n, i) in names: i + range]
            """, "{}"));
        files["main.bicep"].Should().Contain("for i in sys.range(0, length(names))");
        Recompile(files, "{}").Should().GenerateATemplate();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Explicit_ids_do_not_introduce_self_or_cross_resource_dependencies(bool symbolic)
    {
        await VerifyRoundtrip("""
            var firstId = resourceId('Microsoft.Storage/storageAccounts', 'first')
            resource first 'Microsoft.Storage/storageAccounts@2023-05-01' = {
              name: 'first'
              location: 'eastus'
              kind: 'StorageV2'
              sku: { name: 'Standard_LRS' }
              tags: {
                self: resourceId('Microsoft.Storage/storageAccounts', 'first')
                other: resourceId('Microsoft.Storage/storageAccounts', 'second')
              }
            }
            resource second 'Microsoft.Storage/storageAccounts@2023-05-01' = {
              name: 'second'
              location: 'eastus'
              kind: 'StorageV2'
              sku: { name: 'Standard_LRS' }
              tags: { other: firstId }
            }
            """, symbolic);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Explicit_id_passed_to_module_does_not_add_a_dependency(bool symbolic)
    {
        await VerifyRoundtrip("""
            resource first 'Microsoft.Storage/storageAccounts@2023-05-01' = {
              name: 'first'
              location: 'eastus'
              kind: 'StorageV2'
              sku: { name: 'Standard_LRS' }
            }
            module child 'child.bicep' = {
              name: 'child'
              params: {
                id: resourceId('Microsoft.Storage/storageAccounts', 'first')
              }
            }
            """, symbolic, "The module path is inferred.", additionalFiles: [("child.bicep", "param id string")]);
    }

    [TestMethod]
    public async Task Classic_module_outputs_recover_the_reference_and_implicit_dependency()
    {
        var template = CompileOriginal("""
            module producer 'producer.bicep' = {
              name: 'producer'
            }
            module consumer 'consumer.bicep' = {
              name: 'consumer'
              params: {
                id: producer.outputs.info.id
              }
            }
            output result string = consumer.outputs.result
            """, "{}", ("producer.bicep", "output info object = { id: 'abc' }"),
            ("consumer.bicep", "param id string\noutput result string = id"));

        var files = await Decompile(template);
        files["main.bicep"].Should().Contain("id: producer.outputs.info.id")
            .And.Contain("output result string = consumer.outputs.result")
            .And.NotContain("dependsOn:");
        VerifyRecompilation(template, files, "{}");
    }

    [TestMethod]
    public async Task Classic_module_references_keep_unmatched_versions_and_independent_calls()
    {
        await VerifyRoundtrip($$"""
            module producer 'producer.bicep' = {
              name: 'producer'
            }
            module consumer 'consumer.bicep' = {
              name: 'consumer'
              params: {
                id: reference(resourceId('Microsoft.Resources/deployments', 'producer'), '{{EmitConstants.NestedDeploymentResourceApiVersion}}').outputs.id.value
              }
            }
            output result string = reference(resourceId('Microsoft.Resources/deployments', 'producer'), '2022-09-01').outputs.id.value
            """, false, "Module paths are inferred.",
            additionalFiles: [("producer.bicep", "output id string = 'abc'"), ("consumer.bicep", "param id string")]);
    }

    [TestMethod]
    public async Task Symbolic_references_preserve_explicit_api_versions()
    {
        await VerifyRoundtrip("""
            resource st 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
              name: 'store'
            }
            output props object = reference('st', '2021-04-01')
            output full object = reference('st', '2021-04-01', 'Full')
            output location string = reference('st', '2021-04-01', 'full').location
            """);
    }

    [TestMethod]
    public async Task Conditional_collection_with_indexed_safe_access()
    {
        await VerifyRoundtrip("""
            param accounts array

            @batchSize(2)
            resource stores 'Microsoft.Storage/storageAccounts@2022-09-01' = [
              for (item, i) in accounts: if (item.enabled) {
                name: '${item.name}-${i}'
                location: 'westus'
                kind: 'StorageV2'
                sku: {
                  name: 'Standard_LRS'
                }
              }
            ]

            output first string? = stores[0].?properties.?primaryEndpoints.?blob
            output results array = [for (item, i) in accounts: stores[i].?kind]
            """, equivalentBecause: "Indexed guards become explicit ternaries.");
    }

    [TestMethod]
    public async Task Conditional_module_collection_with_secure_and_regular_outputs()
    {
        await VerifyRoundtrip("""
            param accounts array
            param enabled bool

            @batchSize(2)
            module stores './child.bicep' = [
              for (item, i) in accounts: if (enabled) {
                name: '${item.name}-${i}'
                params: {
                  name: item.name
                }
              }
            ]

            output first string? = stores[0].?outputs.?result
            @secure()
            output secret string? = stores[0].?outputs.?secret
            """, equivalentBecause: "Nested deployments acquire generated module paths.",
            additionalFiles: [("child.bicep", """
                param name string
                output result string = name
                @secure()
                output secret string = name
                """)]);
    }

    [TestMethod]
    public async Task Scoped_existing_collection_with_indexed_dependency()
    {
        await VerifyRoundtrip("""
            param names array

            resource groups 'Microsoft.Resources/resourceGroups@2022-09-01' existing = [
              for item in names: {
                scope: subscription(subscription().subscriptionId)
                name: item
              }
            ]

            resource vaults 'Microsoft.KeyVault/vaults@2022-07-01' existing = [
              for (item, i) in names: {
                scope: resourceGroup(item)
                name: 'kv-${item}'
                dependsOn: [
                  groups[i]
                ]
              }
            ]

            output uri string = vaults[0].properties.vaultUri
            """);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Interpolation_in_indexed_lambda(bool symbolic)
    {
        await VerifyRoundtrip("""
            param names array

            output labels array = map(names, (x, i) => '${i}-${x}')
            """, symbolic);
    }

    [TestMethod]
    public async Task Nullable_derived_type_and_safe_access()
    {
        await VerifyRoundtrip("""
            param name resourceOutput<'Microsoft.Storage/storageAccounts@2022-09-01'>.name
            param obj object?

            output result string = (obj.?name ?? name)
            """);
    }

    [TestMethod]
    public async Task Nullable_union_in_typed_array()
    {
        await VerifyRoundtrip("""
            type environment = 'dev' | 'prod'

            param values environment[]?

            output result environment[]? = values
            """);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Spread_with_property_override(bool symbolic)
    {
        await VerifyRoundtrip("""
            param obj object

            output result object = {
              ...obj
              name: 'override'
            }
            """, symbolic, "Object spread is emitted as shallowMerge().");
    }

    [TestMethod]
    [DataRow("tenant")]
    [DataRow("managementGroup")]
    [DataRow("subscription")]
    public async Task Target_scope_and_deployment_metadata(string scope)
    {
        await VerifyRoundtrip($$"""
            targetScope = '{{scope}}'

            metadata purpose = 'regression'

            output deploymentName string = deployment().name
            """, symbolic: false);
    }

    [TestMethod]
    public async Task Imported_type_and_function_in_module_parameter()
    {
        await VerifyRoundtrip("""
            import { person, greet } from './shared.bicep'

            param user person

            module child './child.bicep' = {
              name: 'child'
              params: {
                message: greet(user)
              }
            }

            output result string = child.outputs.messageOut
            """, equivalentBecause: "The child module is extracted to a generated path.",
            additionalFiles: [
                ("shared.bicep", """
                    @export()
                    type person = {
                      name: string
                    }

                    @export()
                    func greet(user person) string => 'Hello ${user.name}'
                    """),
                ("child.bicep", "param message string\noutput messageOut string = message")
            ]);
    }

    [TestMethod]
    public async Task Azure_provider_configuration_roundtrips_with_symbolic_resources()
    {
        await VerifyRoundtrip("""
            extension az with {
              providers: [
                'Microsoft.Storage'
                'Microsoft.Compute'
              ]
            }

            resource storage 'Microsoft.Storage/storageAccounts@2023-01-01' existing = {
              name: 'storage'
            }
            """, configuration: """{"experimentalFeaturesEnabled":{"azExtensionConfig":true,"symbolicNameCodegen":true}}""");
    }

    [TestMethod]
    public async Task Conditional_extension_resource_collection()
    {
        await VerifyRoundtrip("""
            extension kubernetes with {
              kubeConfig: kubeConfig
              namespace: 'default'
            }

            @secure()
            param kubeConfig string
            param services array

            resource svc 'core/Service@v1' = [
              for item in services: if (item.enabled) {
                metadata: {
                  name: item.name
                }
                spec: {
                  ports: [
                    {
                      port: 80
                    }
                  ]
                }
              }
            ]
            """);
    }

    [TestMethod]
    public async Task Conditional_resource_with_deployment_options()
    {
        await VerifyRoundtrip("""
            param enabled bool

            @onlyIfNotExists()
            @retryOn([
              'Conflict'
              'TooManyRequests'
            ])
            resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = if (enabled) {
              name: 'store'
              location: 'westus'
              kind: 'StorageV2'
              sku: {
                name: 'Standard_LRS'
              }
            }
            """);
    }

    [TestMethod]
    public async Task Indexed_parent_and_conditional_child()
    {
        await VerifyRoundtrip("""
            param accounts array

            resource stores 'Microsoft.Storage/storageAccounts@2022-09-01' = [
              for item in accounts: {
                name: item.name
                location: 'westus'
                kind: 'StorageV2'
                sku: {
                  name: 'Standard_LRS'
                }
              }
            ]

            resource blobs 'Microsoft.Storage/storageAccounts/blobServices@2022-09-01' = [
              for (item, i) in accounts: if (item.enabled) {
                parent: stores[i]
                name: 'default'
              }
            ]
            """, equivalentBecause: "An indexed parent becomes a full name and an indexed dependency.",
            transformExpected: template =>
            {
                var name = template["resources"]!["blobs"]!["name"]!;
                name.Value<string>().Should().Be("[format('{0}/{1}', parameters('accounts')[copyIndex()].name, 'default')]");
                name.Replace("[format('{0}/default', parameters('accounts')[copyIndex()].name)]");
            });
    }

    [TestMethod]
    public async Task Conditional_module_with_dynamic_scope_and_indexed_dependency()
    {
        await VerifyRoundtrip("""
            targetScope = 'subscription'

            param groups array

            resource rgs 'Microsoft.Resources/resourceGroups@2022-09-01' = [
              for item in groups: {
                name: item.name
                location: 'westus'
              }
            ]

            module deployments './nested_deployments.bicep' = [
              for (item, i) in groups: if (item.enabled) {
                name: 'deploy-${i}'
                scope: resourceGroup(item.name)
                params: {}
                dependsOn: [
                  rgs[i]
                ]
              }
            ]
            """, additionalFiles: [("nested_deployments.bicep", "output result string = resourceGroup().name")]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Nested_lambda_with_interpolation_and_format_specifier(bool symbolic)
    {
        await VerifyRoundtrip("""
            param rows array

            output result array = map(rows, row => map(row.values, n => '${row.name}-${format('{0:D3}', n)}'))
            """, symbolic);
    }

    [TestMethod]
    public async Task Discriminated_union_with_nullable_properties_in_array()
    {
        await VerifyRoundtrip("""
            @discriminator('kind')
            type shape =
              | {
                kind: 'circle'
                radius: int?
              }
              | {
                kind: 'square'
                side: int
              }

            param shapes shape[]

            output result shape[] = shapes
            """);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Property_loop_captures_outer_item_and_shadowed_index(bool symbolic)
    {
        await VerifyRoundtrip("""
            param i int
            param networks array
            param prefixes array

            resource networks_name 'Microsoft.Network/virtualNetworks@2022-09-01' = [
              for (network, index) in networks: if (index < i) {
                name: '${network.name}-${index}'
                location: 'westus'
                properties: {
                  subnets: [
                    for (prefix, j) in prefixes: {
                      name: '${network.name}-${j}'
                      properties: {
                        addressPrefix: prefix
                      }
                    }
                  ]
                }
              }
            ]
            """, symbolic, "The original loop variable names are not recorded in ARM.");
    }

    [TestMethod]
    public async Task Wildcard_import_with_exported_default_in_function_call()
    {
        await VerifyRoundtrip("""
            import * as shared from './shared.bicep'

            param env shared.environment = 'dev'

            output result string = shared.label(env, shared.prefix)
            """, additionalFiles: [("shared.bicep", """
                @export()
                type environment = 'dev' | 'prod'

                @export()
                func label(env environment, prefix string) string => '${prefix}-${env}'

                @export()
                var prefix = 'app'
                """)]);
    }
}
