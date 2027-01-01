// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Decompiler.Exceptions;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler.IntegrationTests;

[TestClass]
public class BicepDecompilerTests : TestBase
{
    [TestMethod]
    [DataRow("", true)]
    [DataRow("\"condition\":\"[parameters('enabled')]\",", false)]
    public async Task Resource_ids_only_follow_unconditional_dependencies(string condition, bool simplify)
    {
        var files = await RoundtripTests.Decompile(JObject.Parse($$"""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "parameters": { "enabled": { "type": "bool" } },
              "resources": [
                {
                  "type":"Microsoft.ManagedIdentity/userAssignedIdentities", "apiVersion":"2023-01-31", "name":"consumer",
                  "location":"eastus", "dependsOn":["middle"],
                  "tags": { "targetId":"[resourceId('Microsoft.ManagedIdentity/userAssignedIdentities', 'target')]" }
                },
                {
                  {{condition}}
                  "type":"Microsoft.ManagedIdentity/userAssignedIdentities", "apiVersion":"2023-01-31", "name":"middle",
                  "location":"eastus", "dependsOn":["target"]
                },
                {
                  "type":"Microsoft.ManagedIdentity/userAssignedIdentities", "apiVersion":"2023-01-31", "name":"target",
                  "location":"eastus"
                }
              ]
            }
            """));
        files["main.bicep"].Should().Contain(simplify ? "targetId: target.id" : "targetId: resourceId(");
        RoundtripTests.Recompile(files, "{}").Should().GenerateATemplate();
    }

    [TestMethod]
    public async Task Generated_map_and_json_calls_avoid_shadowing()
    {
        var files = await RoundtripTests.Decompile(JObject.Parse("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "languageVersion": "2.0",
              "parameters": { "map": { "type": "string" }, "json": { "type": "string" } },
              "resources": {
                "stores": {
                  "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2023-05-01",
                  "name": "[format('store{0}',copyIndex())]", "copy": {"name":"stores","count":2},
                  "location": "eastus", "kind": "StorageV2", "sku": { "name": "Standard_LRS" }
                }
              },
              "outputs": {
                "properties": { "type": "array", "value": "[references('stores')]" },
                "fraction": { "type": "object", "value": { "x": 1.25 } }
              }
            }
            """));
        files["main.bicep"].Should().Contain("sys.map(stores,").And.Contain("sys.json('1.25')");
        RoundtripTests.Recompile(files, """{"experimentalFeaturesEnabled":{"symbolicNameCodegen":true}}""").Should().GenerateATemplate();
    }

    [TestMethod]
    public async Task Local_resource_expressions_should_not_bind_to_a_remote_declaration()
    {
        var files = await RoundtripTests.Decompile(JObject.Parse("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "languageVersion": "2.0",
              "resources": {
                "remote": { "type": "Microsoft.KeyVault/vaults", "apiVersion": "2022-07-01", "name": "shared", "resourceGroup": "other", "existing": true },
                "local": { "type": "Microsoft.KeyVault/vaults", "apiVersion": "2022-07-01", "name": "shared", "existing": true }
              },
              "outputs": {
                "bare": { "type": "string", "value": "[reference('shared').vaultUri]" },
                "relative": { "type": "string", "value": "[reference('Microsoft.KeyVault/vaults/shared').vaultUri]" },
                "vaultId": { "type": "string", "value": "[resourceId('Microsoft.KeyVault/vaults', 'shared')]" },
                "vaultProperties": { "type": "object", "value": "[reference(resourceId('Microsoft.KeyVault/vaults', 'shared'))]" }
              }
            }
            """));

        files["main.bicep"].Should().Contain("= local.id").And.Contain("= local.properties");
        var result = RoundtripTests.Recompile(files, """{"experimentalFeaturesEnabled":{"symbolicNameCodegen":true}}""");
        result.Should().GenerateATemplate();
        var outputs = result.Template!["outputs"]!;
        outputs["vaultId"]!["value"]!.Value<string>().Should().Be("[resourceId('Microsoft.KeyVault/vaults', 'shared')]");
        outputs["vaultProperties"]!["value"]!.Value<string>().Should().NotContain("extensionResourceId");
        files["main.bicep"].Should().Contain("output bare string = local.properties.vaultUri").And.Contain("output relative string = local.properties.vaultUri");
        outputs["bare"]!["value"]!.Value<string>().Should().NotContain("extensionResourceId");
    }

    [TestMethod]
    public async Task Unmatched_expressions_should_keep_their_original_target()
    {
        var template = JObject.Parse("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "languageVersion": "2.0",
              "resources": {
                "remote": { "type": "Microsoft.KeyVault/vaults", "apiVersion": "2022-07-01", "name": "shared", "resourceGroup": "other", "existing": true },
                "local": { "type": "Microsoft.KeyVault/vaults", "apiVersion": "2022-07-01", "name": "[toLower(replace('ABC', 'A', 'D'))]", "existing": true }
              },
              "outputs": {
                "relative": { "type": "string", "value": "[reference('Microsoft.KeyVault/vaults/shared').vaultUri]" },
                "different": { "type": "string", "value": "[resourceId('Microsoft.KeyVault/vaults', toLower(replace('ABC', 'a', 'D')))]" }
              }
            }
            """);
        var files = await RoundtripTests.Decompile(template);
        var result = RoundtripTests.Recompile(files, """{"experimentalFeaturesEnabled":{"symbolicNameCodegen":true}}""");
        result.Should().GenerateATemplate();
        JToken.DeepEquals(result.Template!["outputs"], template["outputs"]).Should().BeTrue();
    }

    [TestMethod]
    public async Task Inherited_copy_should_not_steal_the_parent_loop_dependency()
    {
        var files = await RoundtripTests.Decompile(JObject.Parse("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "resources": [
                {
                  "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2023-01-01",
                  "name": "[format('account{0}', copyIndex())]", "location": "eastus",
                  "copy": { "name": "accounts", "count": 2 },
                  "kind": "StorageV2", "sku": { "name": "Standard_LRS" },
                  "resources": [{ "type": "blobServices", "apiVersion": "2023-01-01", "name": "default", "properties": {} }]
                },
                {
                  "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2023-01-01",
                  "name": "dependent", "location": "eastus", "dependsOn": ["accounts"],
                  "kind": "StorageV2", "sku": { "name": "Standard_LRS" }
                }
              ]
            }
            """));

        var result = RoundtripTests.Recompile(files, "{}");
        result.Should().GenerateATemplate();
        var resources = result.Template!["resources"]!;
        resources[2]!["dependsOn"]![0]!.Should().BeEquivalentTo(resources[0]!["copy"]!["name"]);
        resources[1]!["copy"]!["count"]!.Value<string>().Should().Be("[length(range(0, 2))]");
    }

    [TestMethod]
    public async Task Batch_size_decorator_should_be_qualified_when_shadowed()
    {
        var result = await DecompileAsync("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "parameters": { "batchSize": { "type": "int" } },
              "resources": [{
                "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2023-01-01",
                "name": "[format('account{0}', copyIndex())]", "location": "eastus",
                "copy": { "name": "accounts", "count": 2, "mode": "serial" },
                "kind": "StorageV2", "sku": { "name": "Standard_LRS" }
              }]
            }
            """);
        result.FilesToSave[result.EntrypointUri].Should().Contain("@sys.batchSize(1)");
    }

    [TestMethod]
    public async Task BicepDecompiler_can_be_constructed()
    {
        var fileExplorer = new InMemoryFileExplorer();
        var bicepUri = IOUri.FromFilePath("/main.bicep");

        var decompiler = BicepDecompiler.Create(s => s.AddSingleton<IFileExplorer>(fileExplorer));

        var result = await decompiler.Decompile(bicepUri, """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "foo": {
              "type": "string"
            }
          },
          "resources": [],
          "outputs": {
            "foo": {
              "type": "string",
              "value": "[parameters('foo')]"
            }
          }
        }
        """);

        result.FilesToSave[result.EntrypointUri].Should().Contain("param foo string");
    }

    [TestMethod]
    public async Task Decompiler_emits_warning_comment_for_parameter_names_with_periods()
    {
        var fileExplorer = new InMemoryFileExplorer();
        var bicepUri = IOUri.FromFilePath("/main.bicep");

        var decompiler = BicepDecompiler.Create(s => s.AddSingleton<IFileExplorer>(fileExplorer));

        var result = await decompiler.Decompile(bicepUri, """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "Security.Authentication.AAD.Tenant": {
              "type": "string"
            },
            "normalParam": {
              "type": "string"
            }
          },
          "resources": []
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];

        // The dotted parameter name should be renamed to use underscores
        bicepOutput.Should().Contain("param Security_Authentication_AAD_Tenant string");

        // A warning comment should appear before the renamed parameter
        bicepOutput.Should().Contain(
            "// WARNING: This parameter was renamed during decompilation because its original name could not be used as a Bicep identifier.");

        // The warning should appear before the renamed param declaration
        var warningIndex = bicepOutput.IndexOf("// WARNING:");
        var paramIndex = bicepOutput.IndexOf("param Security_Authentication_AAD_Tenant");
        warningIndex.Should().BeLessThan(paramIndex);

        // Parameters with valid names should not have a warning
        var normalParamIndex = bicepOutput.IndexOf("param normalParam");
        var warningBeforeNormal = bicepOutput.LastIndexOf("// WARNING:", normalParamIndex);
        warningBeforeNormal.Should().BeLessThan(paramIndex,
            because: "the warning comment should only appear before the renamed parameter, not before normalParam");
    }

    [TestMethod]
    public async Task Decompiler_does_not_emit_warning_for_valid_parameter_names()
    {
        var fileExplorer = new InMemoryFileExplorer();
        var bicepUri = IOUri.FromFilePath("/main.bicep");

        var decompiler = BicepDecompiler.Create(s => s.AddSingleton<IFileExplorer>(fileExplorer));

        var result = await decompiler.Decompile(bicepUri, """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "validParamName": {
              "type": "string"
            }
          },
          "resources": []
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("param validParamName string");
        bicepOutput.Should().NotContain("// WARNING:");
    }

    [TestMethod]
    public void IsBicepGeneratedTemplate_returns_true_for_bicep_generated_template()
    {
        var template = """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "metadata": {
            "_generator": {
              "name": "bicep",
              "version": "0.99.0.0",
              "templateHash": "12345678901234567"
            }
          },
          "resources": []
        }
        """;

        TemplateHelpers.IsBicepGeneratedTemplate(JObject.Parse(template)).Should().BeTrue();
    }

    [TestMethod]
    public void IsBicepGeneratedTemplate_returns_false_for_plain_arm_template()
    {
        var template = """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "resources": []
        }
        """;

        TemplateHelpers.IsBicepGeneratedTemplate(JObject.Parse(template)).Should().BeFalse();
    }

    [TestMethod]
    public void IsBicepGeneratedTemplate_returns_false_for_non_bicep_generator()
    {
        var template = """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "metadata": {
            "_generator": {
              "name": "arm-ttk",
              "version": "1.0.0"
            }
          },
          "resources": []
        }
        """;

        TemplateHelpers.IsBicepGeneratedTemplate(JObject.Parse(template)).Should().BeFalse();
    }

    private static Task<DecompileResult> DecompileAsync(string templateJson)
    {
        var fileExplorer = new InMemoryFileExplorer();
        var bicepUri = IOUri.FromFilePath("/main.bicep");
        var decompiler = BicepDecompiler.Create(s => s.AddSingleton<IFileExplorer>(fileExplorer));

        return decompiler.Decompile(bicepUri, templateJson);
    }

    [TestMethod]
    public async Task Indexed_scope_preserves_explicit_dependency_on_another_item()
    {
        var result = await DecompileAsync("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "languageVersion": "2.0",
              "resources": {
                "stores": {
                  "type": "Microsoft.Storage/storageAccounts",
                  "apiVersion": "2022-09-01",
                  "name": "[format('store{0}', copyIndex())]",
                  "copy": { "name": "stores", "count": 4 }
                },
                "lock": {
                  "type": "Microsoft.Authorization/locks",
                  "apiVersion": "2016-09-01",
                  "name": "lock",
                  "scope": "[resourceId('Microsoft.Storage/storageAccounts', format('store{0}', 1))]",
                  "dependsOn": ["stores[1]", "stores[3]"]
                }
              }
            }
            """);
        var output = result.FilesToSave[result.EntrypointUri];
        output.Should().Contain("scope: stores[1]").And.Contain("stores[3]");
        output.Should().Contain("stores[1]", Exactly.Once());
    }

    [TestMethod]
    public async Task Azure_extension_configuration_with_explicit_resource_alias()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.1-experimental",
          "extensions": {
            "cloud": {
              "name": "AzureResourceManager",
              "config": { "providers": { "defaultValue": ["Microsoft.Storage"] } }
            }
          },
          "resources": {
            "storage": {
              "extension": "cloud",
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2023-01-01",
              "name": "storage"
            }
          }
        }
        """);

        result.FilesToSave[result.EntrypointUri].Should().Contain("extension az with")
            .And.Contain("'Microsoft.Storage'").And.Contain("as cloud")
            .And.Contain("resource storage 'cloud:Microsoft.Storage/storageAccounts@2023-01-01'");
    }

    [TestMethod]
    public async Task Decompiler_handles_empty_symbolic_resources_object()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "foo": {
              "type": "string"
            }
          },
          "resources": {},
          "outputs": {
            "foo": {
              "type": "string",
              "value": "[parameters('foo')]"
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("param foo string");
        bicepOutput.Should().Contain("output foo string = foo");
    }

    [TestMethod]
    public async Task Decompiler_handles_symbolic_name_clashes_and_escaping()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "sa": {
              "type": "string"
            }
          },
          "resources": {
            "sa": {
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "[parameters('sa')]",
              "location": "westus",
              "sku": {
                "name": "Standard_LRS"
              },
              "kind": "StorageV2"
            },
            "a::b": {
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "storageab1",
              "location": "westus",
              "sku": {
                "name": "Standard_LRS"
              },
              "kind": "StorageV2"
            },
            "a_b": {
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "storageab2",
              "location": "westus",
              "sku": {
                "name": "Standard_LRS"
              },
              "kind": "StorageV2",
              "dependsOn": [
                "sa",
                "a::b"
              ]
            }
          },
          "outputs": {
            "saKind": {
              "type": "string",
              "value": "[reference('sa', 'full').kind]"
            },
            "saKey": {
              "type": "securestring",
              "value": "[listKeys('sa').keys[0].value]"
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("resource sa_resource 'Microsoft.Storage/storageAccounts@2022-09-01' = {");
        bicepOutput.Should().Contain("resource a_b 'Microsoft.Storage/storageAccounts@2022-09-01' = {");
        bicepOutput.Should().Contain("resource Microsoft_Storage_storageAccounts_a_b 'Microsoft.Storage/storageAccounts@2022-09-01' = {");
        bicepOutput.Should().Contain("output saKind string = sa_resource.kind");
        bicepOutput.Should().Contain("output saKey string = sa_resource.listKeys().keys[0].value");
    }

    [TestMethod]
    public async Task Decompiler_throws_for_invalid_existing_property_on_symbolic_resource()
    {
        Func<Task> act = () => DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "resources": {
            "sa": {
              "existing": "yes",
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "mystorage"
            }
          }
        }
        """);

        await act.Should().ThrowAsync<ConversionFailedException>()
            .WithMessage("*Expected the value of the \"existing\" property to be a boolean.*");
    }

    [TestMethod]
    public async Task Decompiler_throws_for_invalid_resources_type()
    {
        Func<Task> act = () => DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "resources": "invalid"
        }
        """);

        await act.Should().ThrowAsync<ConversionFailedException>()
            .WithMessage("*Expected \"resources\" to be an array or object*");
    }

    [TestMethod]
    public async Task Decompiler_handles_references_options_patch_and_nullable_in_symbolic_templates()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "legacyNullableUnion": {
              "type": "string",
              "allowedValues": ["a", "b", null],
              "nullable": true
            }
          },
          "parameters": {
            "names": {
              "type": "array",
              "defaultValue": ["a", "b"]
            },
            "existingName": {
              "type": "string",
              "nullable": true
            },
            "existingId": {
              "type": "string",
              "defaultValue": "[resourceId('Microsoft.Storage/storageAccounts', parameters('existingName'))]"
            }
          },
          "resources": {
            "existingSa": {
              "existing": true,
              "@options": {
                "nullIfNotFound": []
              },
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "[parameters('existingName')]"
            },
            "sa1": {
              "@options": {
                "onlyIfNotExists": [],
                "retryOn": [["Conflict", "TooManyRequests"]]
              },
              "method": "PATCH",
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "mysa1",
              "location": "westus",
              "sku": { "name": "Standard_LRS" },
              "kind": "StorageV2"
            },
            "sas": {
              "copy": {
                "name": "sas",
                "count": "[length(parameters('names'))]"
              },
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "[parameters('names')[copyIndex()]]",
              "location": "westus",
              "sku": { "name": "Standard_LRS" },
              "kind": "StorageV2"
            }
          },
          "outputs": {
            "allKinds": {
              "type": "array",
              "value": "[map(references('sas', 'full'), lambda('s', lambdaVariables('s').kind))]"
            },
            "allProps": {
              "type": "array",
              "value": "[references('sas')]"
            },
            "existingSaId": {
              "type": "string",
              "nullable": true,
              "value": "[resourceId('Microsoft.Storage/storageAccounts', parameters('existingName'))]"
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("type legacyNullableUnion = ('a' | 'b')?");
        bicepOutput.Should().Contain("param existingName string?");
        bicepOutput.Should().Contain("param existingId string = resourceId('Microsoft.Storage/storageAccounts', existingName)");
        bicepOutput.Should().Contain("@nullIfNotFound()");
        bicepOutput.Should().Contain("@onlyIfNotExists()");
        bicepOutput.Should().Contain("@retryOn([\n  'Conflict'\n  'TooManyRequests'\n])");
        bicepOutput.Should().Contain("@patch()");
        bicepOutput.Should().Contain("output allKinds array = map(sas, s => s.kind)");
        bicepOutput.Should().Contain("output allProps array = map(sas, item => item.properties)");
        bicepOutput.Should().Contain("output existingSaId string? = existingSa.id");
    }

    [TestMethod]
    public async Task Decompiler_does_not_add_parent_property_when_child_has_explicit_scope()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "resources": {
            "p4_res1": {
              "existing": true,
              "type": "Microsoft.Rp1/resource1",
              "apiVersion": "2020-06-01",
              "scope": "/",
              "name": "p4res1"
            },
            "p4_child1": {
              "type": "Microsoft.Rp1/resource1/child1",
              "apiVersion": "2020-06-01",
              "scope": "/",
              "name": "[format('{0}/{1}', 'p4res1', 'child1')]"
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("scope: tenant()");
        bicepOutput.Should().NotContain("parent: p4_res1");
    }

    [TestMethod]
    public async Task Decompiler_handles_nested_template_with_parameters_and_omitted_eval_options_and_param_copy()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "items": {
              "type": "array",
              "defaultValue": ["a", "b"]
            }
          },
          "resources": {
            "myDeploy": {
              "type": "Microsoft.Resources/deployments",
              "apiVersion": "2021-04-01",
              "name": "nestedDeploy",
              "properties": {
                "mode": "Incremental",
                "parameters": {
                  "mappedItems": {
                    "copy": [
                      {
                        "name": "value",
                        "count": "[length(parameters('items'))]",
                        "input": "[concat('prefix-', parameters('items')[copyIndex('value')])]"
                      }
                    ]
                  }
                },
                "template": {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "parameters": {
                    "mappedItems": {
                      "type": "array"
                    }
                  },
                  "resources": []
                }
              }
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("module myDeploy './nested_myDeploy.bicep' = {");
        bicepOutput.Should().Contain("mappedItems: [for item in items: 'prefix-${item}']");
    }

    [TestMethod]
    public async Task Decompiler_preserves_integer_output_copy_count()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "resources": [],
          "outputs": {
            "indices": {
              "type": "array",
              "copy": { "count": 2, "input": "[copyIndex()]" }
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("output indices array = [for i in range(0, 2): i]");
        CompilationHelper.Compile(bicepOutput).Should().NotHaveAnyCompilationBlockingDiagnostics();
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("true")]
    public async Task Decompiler_preserves_type_of_literal_copy_input(string input)
    {
        var result = await DecompileAsync($$"""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "variables": {
            "copy": [{ "name": "fromVariable", "count": 2, "input": {{input}} }]
          },
          "resources": [],
          "outputs": {
            "fromOutput": {
              "type": "array",
              "copy": { "count": 2, "input": {{input}} }
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain($"var fromVariable = [for i in range(0, 2): {input}]");
        bicepOutput.Should().Contain($"output fromOutput array = [for i in range(0, 2): {input}]");
        CompilationHelper.Compile(bicepOutput).Should().NotHaveAnyCompilationBlockingDiagnostics();
    }

    [TestMethod] // https://github.com/Azure/bicep/issues/18414
    public async Task Decompiler_converts_property_copy_to_map_where_for_expressions_are_not_supported()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "variables": {
            "simple": {
              "copy": [{ "name": "disks", "count": 5, "input": { "name": "[concat('disk', copyIndex('disks', 1))]", "index": "[copyIndex('disks')]" } }]
            },
            "nested": {
              "copy": [{ "name": "a", "count": 2, "input": {
                "copy": [{ "name": "b", "count": 3, "input": "[concat(copyIndex('a'), '-', copyIndex('b'))]" }]
              } }]
            },
            "copy": [{ "name": "loop", "count": 2, "input": {
              "copy": [{ "name": "c", "count": 3, "input": "[concat(copyIndex('loop'), '-', copyIndex('c'))]" }]
            } }]
          },
          "resources": [
            {
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "teststorage",
              "location": "westus",
              "kind": "StorageV2",
              "sku": { "name": "Standard_LRS" },
              "tags": {
                "copy": [{ "name": "x", "count": 2, "input": {
                  "copy": [{ "name": "y", "count": 3, "input": "[concat(copyIndex('x'), '-', copyIndex('y'))]" }]
                } }]
              }
            }
          ],
          "outputs": {
            "result": { "type": "array", "value": ["[variables('simple')]", "[variables('nested')]", "[variables('loop')]"] }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain("disks: map(range(0, 5), j => {");
        bicepOutput.Should().Contain("a: map(range(0, 2), j => {");
        bicepOutput.Should().Contain("b: map(range(0, 3), j2 => '${j}-${j2}')");
        bicepOutput.Should().Contain("c: map(range(0, 3), j => '${i}-${j}')");
        bicepOutput.Should().Contain("for j in range(0, 2): {");
        bicepOutput.Should().Contain("y: map(range(0, 3), j2 => '${j}-${j2}')");
        CompilationHelper.Compile(bicepOutput).Should().NotHaveAnyCompilationBlockingDiagnostics();
    }

    [TestMethod]
    [DataRow("other", "[map(range(10, 2), lambda('j', add(copyIndex('items'), lambdaVariables('j'))))]", "map(range(0, 2), j2 => map(range(10, 2), j => (j2 + j)))")]
    [DataRow("map", "[copyIndex('items')]", "sys.map(range(0, 2), j => j)")]
    [DataRow("range", "[copyIndex('items')]", "map(sys.range(0, 2), j => j)")]
    public async Task Decompiler_avoids_name_clashes_when_converting_property_copy_to_map(string parameterName, string input, string expected)
    {
        var result = await DecompileAsync($$"""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "{{parameterName}}": { "type": "string" }
          },
          "variables": {
            "test": {
              "copy": [{ "name": "items", "count": 2, "input": "{{input}}" }]
            }
          },
          "resources": [],
          "outputs": {
            "result": { "type": "object", "value": "[variables('test')]" }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain($"items: {expected}");
        CompilationHelper.Compile(bicepOutput).Should().NotHaveAnyCompilationBlockingDiagnostics();
    }

    [TestMethod]
    public async Task Decompiler_only_imports_parent_referenced_symbols_and_avoids_extracted_path_collisions()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "_1.innerHelper": {
              "type": "string",
              "metadata": {
                "__bicep_imported_from!": { "sourceTemplate": "../a/shared.bicep" }
              }
            },
            "_1.outerType": {
              "type": "array",
              "items": { "$ref": "#/definitions/_1.innerHelper" },
              "metadata": {
                "__bicep_imported_from!": { "sourceTemplate": "../a/shared.bicep" }
              }
            },
            "_2.otherType": {
              "type": "int",
              "metadata": {
                "__bicep_imported_from!": { "sourceTemplate": "../b/shared.bicep" }
              }
            }
          },
          "parameters": {
            "p1": { "$ref": "#/definitions/_1.outerType" },
            "p2": { "$ref": "#/definitions/_2.otherType" }
          },
          "resources": {}
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().Contain("import * as imported_shared from './imported_shared.bicep'");
        mainBicep.Should().Contain("param p1 imported_shared.outerType");
        mainBicep.Should().NotContain("innerHelper");
        // Second colliding ../b/shared.bicep falls back to inline instead of overwriting imported_shared.bicep
        mainBicep.Should().Contain("type _2_otherType = int");

        var sharedUri = result.EntrypointUri.Resolve("./imported_shared.bicep");
        var sharedBicep = result.FilesToSave[sharedUri];
        sharedBicep.Should().Contain("@export()\ntype outerType = innerHelper[]");
        sharedBicep.Should().NotContain("@export()\ntype innerHelper");
    }

    [TestMethod]
    [DataRow(
        "extensible resource unknown property",
        """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "imports": { "k8s": { "provider": "Kubernetes", "version": "1.0.0" } },
          "resources": {
            "svc": {
              "import": "k8s",
              "type": "core/Service@v1",
              "unknownProp": true,
              "properties": {}
            }
          }
        }
        """,
        "*Unrecognized top-level resource property 'unknownProp'*")]
    [DataRow(
        "decorators on array item type",
        """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "secrets": {
              "type": "array",
              "items": { "type": "securestring" }
            }
          },
          "resources": {}
        }
        """,
        "*Type decorators are not supported on array item types*")]
    [DataRow(
        "unrecognized type schema property",
        """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "custom": {
              "type": "string",
              "pattern": "^[a-z]+$"
            }
          },
          "resources": {}
        }
        """,
        "*Unrecognized type schema property 'pattern'*")]
    [DataRow(
        "empty union allowedValues",
        """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "empty": {
              "type": "string",
              "allowedValues": []
            }
          },
          "resources": {}
        }
        """,
        "*Expected at least one union type member*")]
    [DataRow(
        "scope combined with resourceGroup",
        """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "resources": {
            "lock": {
              "type": "Microsoft.Authorization/locks",
              "apiVersion": "2020-05-01",
              "name": "myLock",
              "scope": "/",
              "resourceGroup": "otherRg",
              "properties": { "level": "CanNotDelete" }
            }
          }
        }
        """,
        "*Cannot specify \"scope\" together with \"subscriptionId\" or \"resourceGroup\"*")]
    [DataRow(
        "extension config schema missing defaultValue",
        """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "extensions": {
            "k8s": {
              "name": "Kubernetes",
              "version": "1.0.0",
              "config": {
                "kubeConfig": { "type": "securestring" }
              }
            }
          },
          "resources": {}
        }
        """,
        "*Extension config property 'kubeConfig' on 'k8s' is missing a 'defaultValue'*")]
    public async Task Decompiler_fails_explicitly_instead_of_silently_dropping_unsupported_constructs(string _, string templateJson, string expectedErrorPattern)
    {
        Func<Task> act = () => DecompileAsync(templateJson);
        await act.Should().ThrowAsync<ConversionFailedException>().WithMessage(expectedErrorPattern);
    }

    [TestMethod]
    public async Task Decompiler_emits_todo_for_non_builtin_extension_and_preserves_mismatched_module_guard_condition()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "extensions": {
            "graph": {
              "name": "MicrosoftGraph",
              "version": "1.0.0"
            }
          },
          "parameters": {
            "deployMod": { "type": "bool" },
            "otherCond": { "type": "bool" }
          },
          "resources": {
            "m": {
              "condition": "[parameters('deployMod')]",
              "type": "Microsoft.Resources/deployments",
              "apiVersion": "2022-09-01",
              "name": "m",
              "properties": {
                "expressionEvaluationOptions": { "scope": "inner" },
                "mode": "Incremental",
                "template": {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "languageVersion": "2.0",
                  "contentVersion": "1.0.0.0",
                  "resources": {},
                  "outputs": { "val": { "type": "string", "value": "hi" } }
                }
              }
            }
          },
          "outputs": {
            "matching": {
              "type": "string",
              "nullable": true,
              "value": "[tryGet(tryGet(tryGet(if(parameters('deployMod'), reference('m'), null()), 'outputs'), 'val'), 'value')]"
            },
            "mismatched": {
              "type": "string",
              "nullable": true,
              "value": "[tryGet(tryGet(tryGet(if(parameters('otherCond'), reference('m'), null()), 'outputs'), 'val'), 'value')]"
            }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().Contain("// TODO: Configure extension 'MicrosoftGraph@1.0.0'");
        mainBicep.Should().Contain("output matching string? = m.?outputs.?val");
        mainBicep.Should().Contain("output mismatched string? = (otherCond ? reference('m') : null).?outputs.?val.?value");
    }

    [TestMethod]
    public async Task Decompiler_handles_ternary_module_params_coalesce_property_access_and_nested_module_name_collisions()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "useDefault": { "type": "bool" },
            "a": { "type": "object", "nullable": true },
            "b": { "type": "object" }
          },
          "resources": {
            "child": {
              "type": "Microsoft.Resources/deployments",
              "apiVersion": "2022-09-01",
              "name": "outerChild",
              "properties": {
                "expressionEvaluationOptions": { "scope": "inner" },
                "mode": "Incremental",
                "parameters": {
                  "val": "[if(parameters('useDefault'), createObject('value', 'default'), createObject('value', coalesce(parameters('a'), parameters('b')).name))]"
                },
                "template": {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "languageVersion": "2.0",
                  "contentVersion": "1.0.0.0",
                  "parameters": { "val": { "type": "string" } },
                  "resources": {
                    "child": {
                      "type": "Microsoft.Resources/deployments",
                      "apiVersion": "2022-09-01",
                      "name": "innerChild",
                      "properties": {
                        "expressionEvaluationOptions": { "scope": "inner" },
                        "mode": "Incremental",
                        "template": {
                          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                          "languageVersion": "2.0",
                          "contentVersion": "1.0.0.0",
                          "resources": {}
                        }
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().Contain("module child './nested_child.bicep'");
        mainBicep.Should().Contain("val: useDefault ? 'default' : (a ?? b).name");

        var outerChildUri = result.EntrypointUri.Resolve("./nested_child.bicep");
        var innerChildUri = result.EntrypointUri.Resolve("./nested_child_1.bicep");
        result.FilesToSave.Should().ContainKey(outerChildUri);
        result.FilesToSave.Should().ContainKey(innerChildUri);
        result.FilesToSave[outerChildUri].Should().Contain("module child './nested_child_1.bicep'");
    }

    [TestMethod]
    public async Task Decompiler_qualifies_primitive_types_shadowed_by_params_and_collapses_resource_derived_discriminators()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "taggedUnion": {
              "type": "object",
              "discriminator": {
                "propertyName": "computeType",
                "mapping": {
                  "DataFactory": {
                    "type": "object",
                    "metadata": {
                      "__bicep_resource_derived_type!": {
                        "source": "Microsoft.MachineLearningServices/workspaces/computes@2020-04-01#properties/properties/discriminator/mapping/DataFactory"
                      }
                    }
                  },
                  "Databricks": {
                    "type": "object",
                    "metadata": {
                      "__bicep_resource_derived_type!": {
                        "source": "Microsoft.MachineLearningServices/workspaces/computes@2020-04-01#properties/properties/discriminator/mapping/Databricks"
                      }
                    }
                  },
                  "foo": {
                    "type": "object",
                    "properties": {
                      "computeType": { "type": "string", "allowedValues": ["foo"] },
                      "bar": { "type": "string" }
                    }
                  }
                }
              }
            }
          },
          "parameters": {
            "string": { "type": "string", "defaultValue": "hello" }
          },
          "resources": {},
          "outputs": {
            "message": { "type": "string", "value": "[parameters('string')]" }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().Contain("param string sys.string = 'hello'");
        mainBicep.Should().Contain("output message sys.string = string");
        mainBicep.Should().Contain("| resourceInput<'Microsoft.MachineLearningServices/workspaces/computes@2020-04-01'>.properties");
        mainBicep.Should().Contain("computeType: 'foo'");
        mainBicep.Should().Contain("bar: sys.string");
    }

    [TestMethod]
    public async Task Decompiler_does_not_overwrite_reserved_outer_file_from_nested_compile_time_import()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "resources": {
            "child": {
              "type": "Microsoft.Resources/deployments",
              "apiVersion": "2022-09-01",
              "name": "child",
              "properties": {
                "expressionEvaluationOptions": { "scope": "inner" },
                "mode": "Incremental",
                "template": {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "languageVersion": "2.0",
                  "contentVersion": "1.0.0.0",
                  "definitions": {
                    "sharedType": {
                      "type": "string",
                      "metadata": {
                        "__bicep_imported_from!": {
                          "sourceTemplate": "main.bicep"
                        }
                      }
                    }
                  },
                  "parameters": {
                    "p": { "$ref": "#/definitions/sharedType" }
                  },
                  "resources": {}
                },
                "parameters": {
                  "p": { "value": "hello" }
                }
              }
            }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        var nestedUri = result.EntrypointUri.Resolve("./nested_child.bicep");
        mainBicep.Should().Contain("module child './nested_child.bicep'");
        result.FilesToSave.Should().ContainKey(nestedUri);
        result.FilesToSave[nestedUri].Should().Contain("type sharedType = string");
        result.FilesToSave[nestedUri].Should().NotContain("import {");
    }

    [TestMethod]
    public async Task Decompiler_renames_function_declaration_on_symbol_collision()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "greet": { "type": "string" }
          },
          "functions": [
            {
              "namespace": "__bicep",
              "members": {
                "greet": {
                  "parameters": [
                    { "name": "name", "type": "string" }
                  ],
                  "output": {
                    "type": "string",
                    "value": "[format('Hello {0}', parameters('name'))]"
                  }
                }
              }
            }
          ],
          "resources": {},
          "outputs": {
            "result": {
              "type": "string",
              "value": "[__bicep.greet(parameters('greet'))]"
            }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().Contain("param greet string");
        mainBicep.Should().Contain("func greet_FUNCTION(name string) string => 'Hello ${name}'");
        mainBicep.Should().Contain("output result string = greet_FUNCTION(greet)");
    }

    [TestMethod]
    public async Task Decompiler_disambiguates_extension_alias_collisions_and_shadowed_primitives()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "extensions": {
            "kubernetes": {
              "name": "Kubernetes",
              "version": "1.0.0"
            },
            "string": {
              "name": "CustomExt",
              "version": "1.0.0"
            }
          },
          "parameters": {
            "kubernetes": { "type": "string", "defaultValue": "k" }
          },
          "resources": {},
          "outputs": {
            "msg": { "type": "string", "value": "[parameters('kubernetes')]" }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().MatchRegex(@"extension kubernetes\s+as kubernetes_extension");
        mainBicep.Should().Contain("extension string");
        mainBicep.Should().Contain("param kubernetes sys.string = 'k'");
        mainBicep.Should().Contain("output msg sys.string = kubernetes");
    }

    [TestMethod]
    public async Task Decompiler_handles_single_collapsed_discriminator_min_int64_literal_and_explicit_non_nullable_primitives()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "nullableStr": {
              "type": "string",
              "nullable": true
            },
            "onlyDerivedDiscriminator": {
              "type": "object",
              "discriminator": {
                "propertyName": "computeType",
                "mapping": {
                  "DataFactory": {
                    "type": "object",
                    "metadata": {
                      "__bicep_resource_derived_type!": {
                        "source": "Microsoft.MachineLearningServices/workspaces/computes@2020-04-01#properties/properties/discriminator/mapping/DataFactory"
                      }
                    }
                  },
                  "Databricks": {
                    "type": "object",
                    "metadata": {
                      "__bicep_resource_derived_type!": {
                        "source": "Microsoft.MachineLearningServices/workspaces/computes@2020-04-01#properties/properties/discriminator/mapping/Databricks"
                      }
                    }
                  }
                }
              }
            },
            "extremeInt": {
              "type": "int",
              "allowedValues": [-9223372036854775808, 0]
            }
          },
          "parameters": {
            "plainNonNullable": {
              "type": "string",
              "nullable": false
            },
            "refNonNullable": {
              "$ref": "#/definitions/nullableStr",
              "nullable": false
            }
          },
          "resources": {}
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().NotContain("@discriminator");
        mainBicep.Should().Contain("type onlyDerivedDiscriminator = resourceInput<'Microsoft.MachineLearningServices/workspaces/computes@2020-04-01'>.properties");
        mainBicep.Should().Contain("type extremeInt = -9223372036854775808 | 0");
        mainBicep.Should().Contain("param plainNonNullable string");
        mainBicep.Should().NotContain("param plainNonNullable string!");
        mainBicep.Should().Contain("param refNonNullable nullableStr!");
    }

    private static JToken RecompileWithSymbolicNames(string bicepContent)
    {
        var bicepConfig = """
        {
          "experimentalFeaturesEnabled": {
            "symbolicNameCodegen": true,
            "resourceTypedParamsAndOutputs": true
          }
        }
        """;
        var compileResult = CompilationHelper.Compile(
            new ServiceBuilder(),
            ("main.bicep", bicepContent),
            ("bicepconfig.json", bicepConfig));
        compileResult.Template.Should().NotBeNull("decompiled Bicep should compile cleanly");
        return compileResult.Template!;
    }

    [TestMethod]
    public async Task Decompiler_preserves_secure_decorator_on_complex_and_resource_derived_types_across_roundtrip()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "dictSecret": {
              "type": "secureObject",
              "additionalProperties": { "type": "string" }
            },
            "objSecret": {
              "type": "secureObject",
              "properties": {
                "token": { "type": "string" }
              }
            },
            "unionSecret": {
              "type": "secureString",
              "allowedValues": ["a", "b"]
            },
            "derivedSecret": {
              "type": "secureString",
              "metadata": {
                "__bicep_resource_derived_type!": {
                  "source": "Microsoft.Storage/storageAccounts@2022-09-01#properties/location"
                }
              }
            }
          },
          "resources": {}
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        var recompiled = RecompileWithSymbolicNames(mainBicep);

        recompiled["parameters"]!["dictSecret"]!["type"]!.ToString().Should().BeEquivalentTo("secureObject");
        recompiled["parameters"]!["objSecret"]!["type"]!.ToString().Should().BeEquivalentTo("secureObject");
        recompiled["parameters"]!["unionSecret"]!["type"]!.ToString().Should().BeEquivalentTo("secureString");
        recompiled["parameters"]!["derivedSecret"]!["type"]!.ToString().Should().BeEquivalentTo("secureString");
    }

    [TestMethod]
    public async Task Decompiler_preserves_scope_and_child_full_name_semantics_across_roundtrip()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "resources": {
            "scopedVnet": {
              "existing": true,
              "type": "Microsoft.Network/virtualNetworks",
              "apiVersion": "2023-05-01",
              "resourceGroup": "other-rg",
              "name": "scoped-vnet"
            },
            "localSubnet": {
              "existing": true,
              "type": "Microsoft.Network/virtualNetworks/subnets",
              "apiVersion": "2023-05-01",
              "name": "scoped-vnet/default"
            },
            "vnet": {
              "type": "Microsoft.Network/virtualNetworks",
              "apiVersion": "2023-05-01",
              "name": "my-vnet",
              "location": "eastus"
            },
            "subnet": {
              "type": "Microsoft.Network/virtualNetworks/subnets",
              "apiVersion": "2023-05-01",
              "name": "my-vnet/default",
              "dependsOn": ["vnet"]
            }
          },
          "outputs": {
            "subnetFullName": {
              "type": "string",
              "value": "[resourceInfo('subnet').name]"
            }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().NotContain("parent:");

        var recompiled = RecompileWithSymbolicNames(mainBicep);
        recompiled["resources"]!["scopedVnet"]!["resourceGroup"]!.ToString().Should().Be("other-rg");
        recompiled["resources"]!["localSubnet"]!["resourceGroup"].Should().BeNull();
        recompiled["outputs"]!["subnetFullName"]!["value"]!.ToString().Should().Be("my-vnet/default");
    }

    [TestMethod]
    public async Task Decompiler_preserves_case_sensitive_condition_guard_across_roundtrip()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "environment": { "type": "string" }
          },
          "resources": {
            "sa": {
              "condition": "[equals(parameters('environment'), 'Prod')]",
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "mysa",
              "location": "eastus",
              "sku": { "name": "Standard_LRS" },
              "kind": "StorageV2"
            }
          },
          "outputs": {
            "endpoint": {
              "type": "string",
              "nullable": true,
              "value": "[tryGet(if(equals(parameters('environment'), 'prod'), reference('sa'), null()), 'primaryEndpoints', 'blob')]"
            }
          }
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().Contain("((environment == 'prod') ? sa.properties : null).?primaryEndpoints.blob");

        var recompiled = RecompileWithSymbolicNames(mainBicep);
        recompiled["outputs"]!["endpoint"]!["value"]!.ToString().Should().Contain("'prod'");
    }

    [TestMethod]
    public async Task Decompiler_preserves_condition_on_nested_and_linked_deployment_loops()
    {
        var result = await DecompileAsync("""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "deployLinked": { "type": "bool" },
            "accounts": { "type": "array" }
          },
          "resources": [
            {
              "condition": "[parameters('accounts')[copyIndex()].enabled]",
              "type": "Microsoft.Resources/deployments",
              "apiVersion": "2022-09-01",
              "name": "[format('nested-{0}', copyIndex())]",
              "copy": { "name": "nestedLoop", "count": "[length(parameters('accounts'))]" },
              "properties": {
                "expressionEvaluationOptions": { "scope": "inner" },
                "mode": "Incremental",
                "template": {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "resources": []
                }
              }
            },
            {
              "condition": "[parameters('deployLinked')]",
              "type": "Microsoft.Resources/deployments",
              "apiVersion": "2022-09-01",
              "name": "[format('linked-{0}', copyIndex())]",
              "copy": { "name": "linkedLoop", "count": 2 },
              "properties": {
                "mode": "Incremental",
                "templateLink": { "relativePath": "linked.json" }
              }
            }
          ]
        }
        """);

        var mainBicep = result.FilesToSave[result.EntrypointUri];
        mainBicep.Should().Contain("for (item, i) in accounts: if (item.enabled) {");
        mainBicep.Should().Contain("for i in range(0, 2): if (deployLinked) {");
    }

    [TestMethod]
    [DataRow("$.resources[0].condition", "[less(range(0, 2)[copyIndex()], parameters('i'))]", """
        "resources": [
          {
            "type": "Microsoft.Resources/deployments",
            "apiVersion": "2022-09-01",
            "name": "[format('nested-{0}', copyIndex())]",
            "copy": { "name": "nestedLoop", "count": 2 },
            "condition": "[less(copyIndex(), parameters('i'))]",
            "properties": {
              "expressionEvaluationOptions": { "scope": "inner" },
              "mode": "Incremental",
              "template": {
                "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                "contentVersion": "1.0.0.0",
                "resources": []
              }
            }
          }
        ]
        """)]
    [DataRow("$.resources[0].condition", "[less(range(0, 2)[copyIndex()], parameters('i'))]", """
        "resources": [
          {
            "type": "Microsoft.Resources/deployments",
            "apiVersion": "2022-09-01",
            "name": "[format('linked-{0}', copyIndex())]",
            "copy": { "name": "linkedLoop", "count": 2 },
            "condition": "[less(copyIndex(), parameters('i'))]",
            "properties": {
              "mode": "Incremental",
              "templateLink": { "relativePath": "linked.json" }
            }
          }
        ]
        """)]
    [DataRow("$.resources[0].condition", "[less(range(0, 2)[copyIndex()], parameters('i'))]", """
        "resources": [
          {
            "type": "Microsoft.Storage/storageAccounts",
            "apiVersion": "2022-09-01",
            "name": "[format('account{0}', copyIndex())]",
            "copy": { "name": "accountLoop", "count": 2 },
            "condition": "[less(copyIndex(), parameters('i'))]",
            "location": "westus",
            "kind": "StorageV2",
            "sku": { "name": "Standard_LRS" }
          }
        ]
        """)]
    [DataRow("$.variables.copy[0].input", "[less(range(0, 2)[copyIndex('flags')], parameters('i'))]", """
        "resources": [],
        "variables": {
          "copy": [{ "name": "flags", "count": 2, "input": "[less(copyIndex('flags'), parameters('i'))]" }]
        }
        """)]
    [DataRow("$.outputs.flags.copy.input", "[less(range(0, length('ab'))[copyIndex()], parameters('i'))]", """
        "resources": [],
        "outputs": {
          "flags": { "type": "array", "copy": { "count": "[length('ab')]", "input": "[less(copyIndex(), parameters('i'))]" } }
        }
        """)]
    public async Task Decompiler_avoids_name_clashes_between_loop_index_and_parameter(string path, string expected, string templateSections)
    {
        var result = await DecompileAsync($$"""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "parameters": {
            "i": { "type": "int", "defaultValue": 1 }
          },
          {{templateSections}}
        }
        """);

        var compiled = CompilationHelper.Compile(
        [
            .. result.FilesToSave.Select(x => (x.Key.Path.TrimStart('/'), x.Value)),
            ("linked.json", """
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "contentVersion": "1.0.0.0",
              "resources": []
            }
            """),
        ]);
        compiled.Should().NotHaveAnyCompilationBlockingDiagnostics();
        compiled.Template!.SelectToken(path)!.ToString().Should().Be(expected);
    }

    [TestMethod]
    [DataRow("i", "for i2 in range(0, length('ab'))")]
    [DataRow("other", "for i in range(0, length('ab'))")]
    public async Task Decompiler_avoids_name_clashes_between_loop_index_and_resource(string resourceName, string expected)
    {
        var result = await DecompileAsync($$"""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "resources": [
            {
              "type": "Microsoft.Storage/storageAccounts",
              "apiVersion": "2022-09-01",
              "name": "{{resourceName}}",
              "location": "westus",
              "kind": "StorageV2",
              "sku": { "name": "Standard_LRS" }
            }
          ],
          "outputs": {
            "i": {
              "type": "array",
              "copy": {
                "count": "[length('ab')]",
                "input": "[format('{0}-{1}', copyIndex(), reference(resourceId('Microsoft.Storage/storageAccounts', '{{resourceName}}'), '2022-09-01').primaryLocation)]"
              }
            }
          }
        }
        """);

        var bicepOutput = result.FilesToSave[result.EntrypointUri];
        bicepOutput.Should().Contain(expected);
        CompilationHelper.Compile(bicepOutput).Should().NotHaveAnyCompilationBlockingDiagnostics();
    }

    [TestMethod]
    [DataRow("""{"type":"array","prefixItems":[{"type":"string"}],"items":{"type":"int"}}""")]
    [DataRow("""{"type":"array","prefixItems":[{"type":"string"}],"items":true}""")]
    [DataRow("""{"type":"array","prefixItems":[{"type":"string"}]}""")]
    public async Task Decompiler_rejects_prefixItems_without_items_false(string schemaJson)
    {
        var template = $$"""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          "definitions": {
            "badTuple": {{schemaJson}}
          },
          "resources": {}
        }
        """;

        var act = async () => await DecompileAsync(template);
        await act.Should().ThrowAsync<ConversionFailedException>()
            .WithMessage("*prefixItems*items*false*");
    }

    [TestMethod]
    [DataRow("\"definitions\": []", "definitions")]
    [DataRow("\"functions\": {}", "functions")]
    public async Task Decompiler_rejects_unexpected_top_level_template_property_types(string sectionJson, string propertyName)
    {
        var template = $$"""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "languageVersion": "2.0",
          "contentVersion": "1.0.0.0",
          {{sectionJson}},
          "resources": {}
        }
        """;

        var act = async () => await DecompileAsync(template);
        await act.Should().ThrowAsync<ConversionFailedException>()
            .WithMessage($"*Unexpected type for template property '{propertyName}'*");
    }

    [TestMethod]
    [DataRow(""" "asserts": {"needsFlag":false} """, "Unrecognized template property 'asserts'")]
    [DataRow(""" "tests": {"example":{}} """, "Unrecognized template property 'tests'")]
    [DataRow(""" "futureSection": {"enabled":true} """, "Unrecognized template property 'futureSection'")]
    [DataRow(""" "outputs":{"x":{"type":"array","value":[],"copy":{"count":2,"input":"other"}}} """, "Output 'x' must specify exactly one of 'value' or 'copy'")]
    [DataRow(""" "outputs":{"x":{"type":"string"}} """, "Output 'x' must specify exactly one of 'value' or 'copy'")]
    [DataRow(""" "outputs":{"x":{"type":"array","copy":{"count":2,"input":"a","future":true}}} """, "Unrecognized output copy property 'future'")]
    [DataRow(""" "variables":{"copy":[{"name":"v","count":2,"input":"a","future":true}]} """, "Unrecognized variable copy property 'future'")]
    [DataRow(""" "outputs":{"x":{"type":"object","value":{"copy":[{"name":"v","count":2,"input":"a","future":true}]}}} """, "Unrecognized property copy property 'future'")]
    [DataRow(""" "resources":[{"type":"Foo/bar","apiVersion":"1"}] """, "Unable to parse \"name\" for resource")]
    [DataRow(""" "languageVersion":"2.0","resources":{"foo":{"type":"Foo/bar","apiVersion":"1","name":"first"},"FOO":{"type":"Foo/bar","apiVersion":"1","name":"second"}} """, "Unable to pick unique name for resource FOO")]
    [DataRow(""" "resources":[{"type":"Foo/bar","apiVersion":"1","name":"a","copy":{"name":"loop","count":2}},{"type":"Foo/bar","apiVersion":"1","name":"b","copy":{"name":"loop","count":2}}] """, "Ambiguous copy loop name 'loop'")]
    [DataRow(""" "resources":[{"type":"Foo/bar","apiVersion":"1","name":"a","copy":{"name":"loop","count":2}},{"type":"Foo/bar","apiVersion":"1","name":"b","dependsOn":["[resourceId('Foo/bar','a')]"]}] """, "Cannot determine which item in collection")]
    [DataRow(""" "resources":[{"type":"Foo/bar","apiVersion":"1","name":"a","condition":true},{"type":"Foo/bar","apiVersion":"1","name":"a","condition":false},{"type":"Foo/bar","apiVersion":"1","name":"b","dependsOn":["[resourceId('Foo/bar','a')]"]}] """, "Use a symbolic name or a unique resource name and scope")]
    [DataRow(""" "resources": [{"type":"Microsoft.Resources/deployments","apiVersion":"2022-09-01","name":"mod","resourceGroup":"other","properties":{"templateLink":{"relativePath":"child.json"}}},{"type":"Foo/bar","name":"test","apiVersion":"1","dependsOn":["[resourceId('Microsoft.Resources/deployments','mod')]"]}] """, "Unable to resolve dependency")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"mod","resourceGroup":"other"},{"type":"Foo/bar","apiVersion":"1","name":"mod"},{"type":"Foo/bar","name":"test","apiVersion":"1","dependsOn":["mod"]}] """, "Ambiguous resource reference")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"mod","resourceGroup":"other"},{"type":"Foo/bar","apiVersion":"1","name":"mod"},{"type":"Foo/bar","name":"test","apiVersion":"1","dependsOn":["Foo/bar/mod"]}] """, "Ambiguous resource reference")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","asserts":{"required":false}}] """, "Unrecognized top-level resource property 'asserts'")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","condition":false,"resources":[{"type":"baz","apiVersion":"1","name":"b"}]}] """, "Cannot flatten an unconditional child resource")]
    [DataRow(""" "resources": [{"type":"Microsoft.Resources/deployments","apiVersion":"2022-09-01","name":"child","properties":{"templateLink":{"relativePath":"child.json","contentVersion":"2.0.0.0"}}}] """, "Unrecognized template link property 'contentVersion'")]
    [DataRow(""" "resources": [{"type":"Microsoft.Resources/deployments","apiVersion":"2022-09-01","name":"child","properties":{"templateLink":{"uri":"[variables('module1Url')]","contentVersion":"1.0.0.0"}}}] """, "Unrecognized template link property 'contentVersion'")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"test","dependsOn":["[resourceId('Microsoft.Automation/automationAccounts/', 'missing')]"]}] """, "Unable to resolve dependency")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"test","dependsOn":["[concat('Foo.Rp/bar', variables('fooName'), 'bar')]"]}] """, "Unable to resolve dependency")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"test","scope":"[resourceId('Foo/parent', 'missing')]"}] """, "Unable to resolve resource scope")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a"},{"type":"Foo/bar","apiVersion":"1","name":"a"}] """, "Ambiguous resource reference: multiple declarations")]
    [DataRow(""" "apiProfile":"2019-03-01-hybrid" """, "Bicep does not support template API profiles")]
    [DataRow(""" "apiProfile":false """, "Expected a string")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","copy":{"name":"parents","count":2},"resources":[{"type":"baz","apiVersion":"1","name":"b","copy":{"name":"children","count":3}}]}] """, "Cannot flatten nested resource copy loops")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","scope":false}] """, "Expected a string")]
    [DataRow(""" "languageVersion":"2.0","resources":{"child":{"type":"Microsoft.Resources/deployments","apiVersion":"2022-09-01","name":"child","properties":{"templateLink":{"relativePath":"child.json"},"parameters":{"p":{"reference":{"keyVault":{"id":"[resourceId('Microsoft.KeyVault/vaults','missing')]"},"secretName":"secret"}}}}}} """, "Unable to resolve the Key Vault reference")]
    [DataRow(""" "resources": [{"type":"Microsoft.Resources/deployments","apiVersion":"2022-09-01","name":"child","location":"westus","properties":{"template":{}}}] """, "An explicit deployment location")]
    [DataRow(""" "resources": [{"type":"Microsoft.Resources/deployments","apiVersion":"2022-09-01","name":"child","properties":{"template":{"$schema":"https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#","unknown":true}}}] """, "Unrecognized template property 'unknown'")]
    [DataRow(""" "variables": {"copy":{}} """, "Expected variable copy loops to be an array")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","resources":{}}] """, "Expected child resources to be an array")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","copy":false}] """, "Expected an object")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","copy":{"name":"bars","count":1,"future":true}}] """, "Unrecognized resource copy property 'future'")]
    [DataRow(""" "resources": [{"type":"Foo/bar","apiVersion":"1","name":"a","condition":true,"resources":[{"type":"baz","apiVersion":"1","name":"b","condition":false}]}] """, "Cannot flatten a child resource with its own condition")]
    public async Task Unsupported_template_and_resource_shapes_are_not_discarded(string section, string message)
    {
        var act = () => DecompileAsync($$"""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              {{section}}
            }
            """);
        await act.Should().ThrowAsync<ConversionFailedException>().WithMessage($"*{message}*");
    }

    [TestMethod]
    [DataRow(""" "future":true, "properties":{} """, "Unrecognized top-level resource property 'future'")]
    [DataRow(""" "comments":"missing properties" """, "Missing deployment properties")]
    [DataRow(""" "properties":[] """, "Expected an object")]
    [DataRow(""" "properties":{"template":false} """, "Expected template object for Microsoft.Resources/deployments child")]
    [DataRow(""" "properties":{"template":{},"expressionEvaluationOptions":{"scope":"outer"},"parameters":{"p":{"value":"lost"}}} """, "Outer-scoped nested templates cannot accept parameters")]
    [DataRow(""" "properties":{"templateLink":false} """, "Expected an object")]
    [DataRow(""" "properties":{"templateLink":{"uri":"child.json","relativePath":"other.json"}} """, "single template source")]
    [DataRow(""" "scope":"Microsoft.Storage/storageAccounts/store", "properties":{"templateLink":{"relativePath":"child.json"}} """, "Unsupported deployment scope")]
    public async Task Invalid_deployment_shapes_are_rejected(string section, string message)
    {
        var act = () => DecompileAsync($$"""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "resources": [{
                "type": "Microsoft.Resources/deployments",
                "apiVersion": "2022-09-01",
                "name": "child",
                {{section}}
              }]
            }
            """);
        await act.Should().ThrowAsync<ConversionFailedException>().WithMessage($"*{message}*");
    }

    [TestMethod]
    [DataRow(""" "extensionConfigs": {"k8s":{"namespace":{"value":"default"}}} """, "Unrecognized deployment property 'extensionConfigs'")]
    [DataRow(""" "extensionConfigs": {"k8s":"[extensions('k8s').config]"} """, "Unrecognized deployment property 'extensionConfigs'")]
    [DataRow(""" "mode":"Complete" """, "Only incremental deployments")]
    [DataRow(""" "expressionEvaluationOptions":false """, "Expected an object")]
    [DataRow(""" "expressionEvaluationOptions":{"future":true} """, "Unrecognized expression evaluation property 'future'")]
    [DataRow(""" "parameters":[] """, "Expected an object")]
    [DataRow(""" "parameters":{"p":{"future":true}} """, "Unrecognized module argument property 'future'")]
    [DataRow(""" "parameters":{"p":{"reference":false}} """, "Expected an object")]
    [DataRow(""" "parameters":{"p":{"copy":[{"name":"other","count":2,"input":"lost"}]}} """, "exactly one entry named 'value'")]
    [DataRow(""" "parameters":{"p":{"copy":[{"name":"value","count":2,"input":"ok"},{"name":"future","count":3,"input":"lost"}]}} """, "exactly one entry named 'value'")]
    [DataRow(""" "parameters":{"p":{"copy":[{"name":"value","count":2,"input":"ok","future":true}]}} """, "Unrecognized module argument copy property 'future'")]
    [DataRow(""" "onErrorDeployment":{"type":"LastSuccessful"} """, "Unrecognized deployment property 'onErrorDeployment'")]
    [DataRow(""" "expressionEvaluationOptions":{"scope":"unknown"} """, "Expected 'inner' or 'outer'")]
    [DataRow(""" "templateLink":{"uri":"child.json"} """, "single template source")]
    [DataRow(""" "parameters":{"p":{"value":"a","reference":{}}} """, "Conflicting values")]
    [DataRow(""" "parameters":{"p":{"reference":{"keyVault":{"id":"[resourceId('Microsoft.KeyVault/vaults','v')]"},"secretName":"name","future":"value"}}} """, "Unrecognized secret reference property 'future'")]
    [DataRow(""" "parameters":{"p":"[createObject('reference',createObject('keyVault',createObject('id',resourceId('Microsoft.KeyVault/vaults','v')),'secretName','name','future','value'))]"} """, "Unrecognized secret reference property 'future'")]
    [DataRow(""" "parameters":{"p":{"reference":{"keyVault":{"id":"[extensionResourceId('/unknown', 'Microsoft.KeyVault/vaults', 'vault')]"},"secretName":"secret"}}} """, "Expected a resource group scope")]
    [DataRow(""" "parameters":{"p":{"reference":{"keyVault":false,"secretName":"secret"}}} """, "Expected an object")]
    [DataRow(""" "parameters":{"p":{"reference":{"keyVault":{"id":"[resourceId('Microsoft.KeyVault/vaults','v')]"},"secretName":42}}} """, "Expected a string")]
    [DataRow(""" "parameters":{"p":"[createObject('reference','invalid')]"} """, "Expected a Key Vault reference object")]
    [DataRow(""" "parameters":{"p":"[createObject('reference',createObject('secretName','first','SecretName','second'))]"} """, "Expected unique literal Key Vault reference keys")]
    [DataRow(""" "parameters":{"p":"[createObject('reference',createObject(parameters('key'),'secret'))]"} """, "Expected unique literal Key Vault reference keys")]
    public async Task Unsupported_deployment_properties_are_not_discarded(string section, string message)
    {
        var act = () => DecompileAsync($$"""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "resources": [{
                "type": "Microsoft.Resources/deployments",
                "apiVersion": "2022-09-01",
                "name": "child",
                "properties": {
                  "template": {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "parameters": { "p": { "type": "string" } }
                  },
                  {{section}}
                }
              }]
            }
            """);
        await act.Should().ThrowAsync<ConversionFailedException>().WithMessage($"*{message}*");
    }

    [TestMethod]
    public async Task Synthesized_vault_cannot_reuse_a_classic_collection_identity()
    {
        // Classic collections with identical name expressions are registered by their copy names.
        var act = () => DecompileAsync("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "resources": [
                {
                  "type": "Foo/bar", "apiVersion": "1", "name": "[format('item{0}', copyIndex())]",
                  "copy": { "name": "vault0", "count": 2 }, "condition": true
                },
                {
                  "type": "Foo/bar", "apiVersion": "1", "name": "[format('item{0}', copyIndex())]",
                  "copy": { "name": "other", "count": 2 }, "condition": false
                },
                {
                  "type": "Microsoft.Resources/deployments", "apiVersion": "2022-09-01", "name": "child",
                  "properties": {
                    "templateLink": { "relativePath": "child.json" },
                    "parameters": {
                      "p": {
                        "reference": {
                          "keyVault": { "id": "[resourceId('Microsoft.KeyVault/vaults', 'v')]" },
                          "secretName": "secret"
                        }
                      }
                    }
                  }
                }
              ]
            }
            """);
        await act.Should().ThrowAsync<ConversionFailedException>().WithMessage("*Unable to name the referenced Key Vault*");
    }
}
