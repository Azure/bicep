// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bicep.Decompiler.IntegrationTests.RoundtripTests;

namespace Bicep.Decompiler.IntegrationTests;

[TestClass]
public class RoundtripRegressionTests
{
    [TestMethod]
    public async Task Insensitive_equality_does_not_drop_index_or_property_access()
    {
        await VerifyRoundtrip("""
            param x string
            output first bool = any(toLower(x))[0] == any(toLower('abc'))[0]
            output different bool = any(toLower(x)).test != toLower('abc')
            output whole bool = x =~ 'abc'
            """, false, "Comparison expressions are parenthesized.");
    }

    [TestMethod]
    public async Task Shadowed_range_with_parameter_count_preserves_distinct_bounds()
    {
        await VerifyRoundtrip("""
            param range int
            param other int
            output result array = [for (n, i) in sys.range(0, range): n + sys.range(0, other)[i]]
            """, false, "The loop item name is inferred.");
    }

    [TestMethod]
    public async Task Shadowed_map_and_range_in_resource_collection()
    {
        await VerifyRoundtrip("""
            param map string
            param range int
            resource st 'Microsoft.Storage/storageAccounts@2023-05-01' = [for n in sys.range(0, 2): {
              name: 'store${n}'
              location: 'eastus'
              kind: 'StorageV2'
              sku: { name: 'Standard_LRS' }
            }]
            output info array = sys.map(st, s => s.properties)
            """, true, "Loop variable names are inferred.");
    }

    [TestMethod]
    public async Task Classic_secret_references_preserve_case_sensitive_vault_ids()
    {
        await VerifyRoundtrip("""
            param prefix string
            resource first 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
              name: 'kv-${uniqueString(prefix, 'Foo')}'
            }
            resource second 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
              name: 'kv-${uniqueString(prefix, 'foo')}'
            }
            module child 'child.bicep' = {
              name: 'child'
              params: {
                a: first.getSecret('secret')
                b: second.getSecret('secret')
              }
            }
            """, false, "Classic templates erase both existing vault declarations.",
            additionalFiles: [("child.bicep", "@secure()\nparam a string\n@secure()\nparam b string")]);
    }

    [TestMethod]
    public async Task Synthesized_vault_avoids_both_parameter_names()
    {
        await VerifyRoundtrip("""
            param vaultName string
            param vault0 string
            param vault0_resource string
            resource existingVault 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
              name: vaultName
            }
            module child 'child.bicep' = {
              name: vault0
              params: {
                secret: existingVault.getSecret(vault0_resource)
              }
            }
            """, false, "The vault identifier and module path are inferred.",
            additionalFiles: [("child.bicep", "@secure()\nparam secret string")]);
    }

    [TestMethod]
    public async Task Classic_declarations_distinguish_case_sensitive_name_operands()
    {
        await VerifyRoundtrip("""
            param prefix string
            resource first 'Microsoft.Storage/storageAccounts@2023-05-01' = {
              name: uniqueString(prefix, 'Foo')
              location: 'eastus'
              kind: 'StorageV2'
              sku: { name: 'Standard_LRS' }
            }
            resource second 'Microsoft.Storage/storageAccounts@2023-05-01' = {
              name: uniqueString(prefix, 'foo')
              location: 'eastus'
              kind: 'StorageV2'
              sku: { name: 'Standard_LRS' }
            }
            """, false, "Classic resource identifiers are inferred.");
    }

    [TestMethod]
    public async Task Shadowed_built_ins_retain_their_namespace()
    {
        await VerifyRoundtrip("""
            param environment string
            param toLower string

            output cloud string = sys.toLower(az.environment().name)
            """, false);
    }

    [TestMethod]
    public async Task Erased_any_casts_on_literal_access_should_roundtrip()
    {
        await VerifyRoundtrip("""
            var resourceGroup = 'shadowed'
            var dynamicIndex = any(true)[any(false)]
            var emptyObject = any({})[az.resourceGroup().location]
            """, false);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Conditional_secret_uses_the_correct_scope_for_same_named_vaults(bool symbolic)
    {
        await VerifyRoundtrip("""
            param enabled bool
            param subscriptionId string
            resource local 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
              name: 'vault'
            }
            resource remote 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
              name: 'vault'
              scope: resourceGroup(subscriptionId, 'other')
            }
            module child 'child.bicep' = {
              name: 'child'
              params: {
                secret: enabled ? remote.getSecret('secret', 'v1') : local.getSecret('secret')
              }
            }
            """, symbolic, "The child path and classic vault identifiers are inferred.",
            additionalFiles: [("child.bicep", "@secure()\nparam secret string")]);
    }

    [TestMethod]
    public async Task Looped_secret_uses_the_selected_vault_and_version()
    {
        await VerifyRoundtrip("""
            param vaults array
            resource remote 'Microsoft.KeyVault/vaults@2022-07-01' existing = [for item in vaults: {
              name: item.name
              scope: resourceGroup(item.subscriptionId, item.group)
            }]
            module children 'child.bicep' = [for (item, i) in vaults: {
              name: 'child-${i}'
              params: {
                secret: remote[i].getSecret(item.secret, item.version)
              }
            }]
            """, equivalentBecause: "The generated module has an inferred path.",
            additionalFiles: [("child.bicep", "@secure()\nparam secret string")]);
    }

    [TestMethod]
    public async Task Indexed_scopes_do_not_duplicate_implicit_dependencies()
    {
        await VerifyRoundtrip("""
            param names array
            param index int
            resource stores 'Microsoft.Storage/storageAccounts@2022-09-01' = [for item in names: {
              name: item
              location: 'westus'
              kind: 'StorageV2'
              sku: {
                name: 'Standard_LRS'
              }
            }]
            resource lock 'Microsoft.Authorization/locks@2016-09-01' = {
              scope: stores[(index % 2)]
              name: 'lock'
              properties: {
                level: 'ReadOnly'
              }
            }
            """);
    }

    [TestMethod]
    public async Task Cascading_extension_scopes_use_the_parent_resource()
    {
        await VerifyRoundtrip("""
            resource store 'Microsoft.Storage/storageAccounts@2022-09-01' = {
              name: 'store'
              location: 'westus'
              kind: 'StorageV2'
              sku: {
                name: 'Standard_LRS'
              }
            }
            resource lock 'Microsoft.Authorization/locks@2016-09-01' = {
              scope: store
              name: 'lock'
              properties: {
                level: 'ReadOnly'
              }
            }
            resource cascade 'Microsoft.Authorization/locks@2016-09-01' = {
              scope: lock
              name: 'cascade'
              properties: {
                level: 'CanNotDelete'
              }
            }
            """);
    }

    [TestMethod]
    public async Task Classic_same_name_modules_resolve_dependencies_by_resource_group()
    {
        await VerifyRoundtrip("""
            module first 'child.bicep' = {
              name: 'shared'
              scope: resourceGroup('one')
            }
            module second 'child.bicep' = {
              name: 'shared'
              scope: resourceGroup('two')
              dependsOn: [
                first
              ]
            }
            output deploymentId string = resourceId('Microsoft.Resources/deployments', 'shared')
            """, false, "Classic deployments omit source identifiers and paths.", additionalFiles: [("child.bicep", "")]);
    }

    [TestMethod]
    public async Task Classic_indexed_dependencies_preserve_the_index_expression()
    {
        await VerifyRoundtrip("""
            param names array
            param index int
            resource names_resource 'Microsoft.Network/virtualNetworks@2020-06-01' = [for item in names: {
              name: item
              location: 'westus'
            }]
            resource other 'Microsoft.Network/virtualNetworks@2020-06-01' = {
              name: 'other'
              location: 'westus'
              dependsOn: [
                names_resource[index + 1]
              ]
            }
            """, false, "Classic declarations are named from their name expressions.");
    }

    [TestMethod]
    public async Task Metadata_preserves_separators_after_description_extraction()
    {
        await VerifyRoundtrip("""
            @description('about')
            @metadata({
              first: 1
              second: {
                nested: true
              }
            })
            param value string
            @metadata({})
            param empty string
            """, false);
    }

    [TestMethod]
    [DataRow("item")]
    [DataRow("concat(item, i)")]
    public async Task Module_collections_should_retain_distinct_copy_names(string name)
    {
        await VerifyRoundtrip($$"""
            param names array

            module first 'child.bicep' = [for (item, i) in names: {
              name: {{name}}
              scope: resourceGroup('one')
            }]
            module second 'child.bicep' = [for (item, i) in names: {
              name: {{name}}
              scope: resourceGroup('two')
            }]
            module third 'child.bicep' = [for (item, i) in names: {
              name: {{name}}
              scope: resourceGroup('three')
            }]
            """, false, "Each deployment gets a separate generated module file.", additionalFiles: [("child.bicep", "")]);
    }

    [TestMethod]
    public async Task Resource_collections_should_retain_distinct_copy_names()
    {
        await VerifyRoundtrip("""
            resource first 'Microsoft.Network/virtualNetworks@2020-06-01' = [for i in range(0, 3): if (i == 0) {
              name: 'vnet-${i}'
              location: 'westus'
            }]
            resource second 'Microsoft.Network/virtualNetworks@2020-06-01' = [for i in range(0, 3): if (i == 1) {
              name: 'vnet-${i}'
              location: 'westus'
            }]
            resource third 'Microsoft.Network/virtualNetworks@2020-06-01' = [for i in range(0, 3): if (i == 2) {
              name: 'vnet-${i}'
              location: 'westus'
            }]
            """, false, "The decompiler generates a range loop over the ARM copy count.");
    }

    [TestMethod]
    public async Task Two_module_collections_with_different_scopes_should_not_share_an_identifier()
    {
        await VerifyRoundtrip("""
            param names array

            module first 'child.bicep' = [for item in names: {
              name: item
              scope: resourceGroup('one')
            }]
            module second 'child.bicep' = [for item in names: {
              name: item
              scope: resourceGroup('two')
            }]
            """, false, "Each deployment gets a separate generated module file.", additionalFiles: [("child.bicep", "")]);
    }

    [TestMethod]
    [DataRow("_", "__")]
    [DataRow("w38__", "w38___")]
    public async Task Variable_names_should_preserve_repeated_underscores(string first, string second)
    {
        await VerifyRoundtrip($"""
            var {first} = 1
            var {second} = ({first} + 1)
            """, false);
    }

    [TestMethod]
    public async Task Tenant_module_should_preserve_management_group_scope()
    {
        await VerifyRoundtrip("""
            targetScope = 'tenant'

            module child 'child.bicep' = {
              name: 'child'
              scope: managementGroup('group')
            }
            """, false, "The child module gets a generated path.", additionalFiles: [("child.bicep", "targetScope = 'managementGroup'")]);
    }

    [TestMethod]
    public async Task Untyped_parameter_schema_should_roundtrip_as_any()
    {
        await VerifyRoundtrip("param value any", false);
    }

    [TestMethod]
    [DataRow(false, "'secretName'")]
    [DataRow(false, "'secretName', 'version'")]
    [DataRow(true, "'secretName', 'version'")]
    public async Task Secure_module_parameter_should_preserve_the_Key_Vault_reference(bool symbolic, string arguments)
    {
        await VerifyRoundtrip($$"""
            resource vault 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
              name: 'myvault'
            }

            module child 'child.bicep' = {
              name: 'child'
              params: {
                secret: vault.getSecret({{arguments}})
                other: vault.getSecret('other')
              }
            }
            """, symbolic, "The child module path and classic existing vault identifier are not emitted.",
            additionalFiles: [("child.bicep", "@secure()\nparam secret string\n@secure()\nparam other string")]);
    }

    [TestMethod]
    public async Task Matching_range_is_simplified_without_rewriting_other_ranges()
    {
        await VerifyRoundtrip("""
            output values array = [for (item, i) in range(1, 3): {
              current: item
              other: range(2, 3)[i]
            }]
            """, false);
    }

    [TestMethod]
    [DataRow("tenant")]
    [DataRow("managementGroup")]
    [DataRow("subscription")]
    public async Task Dependencies_should_use_symbols_rather_than_scoped_resource_ID_strings(string scope)
    {
        await VerifyRoundtrip($$"""
            targetScope = '{{scope}}'

            resource first 'Microsoft.Authorization/roleAssignments@2020-04-01-preview' = {
              name: guid('first')
              properties: {
                principalId: guid('principal')
                roleDefinitionId: guid('role')
              }
            }
            resource second 'Microsoft.Authorization/roleAssignments@2020-04-01-preview' = {
              name: guid('second')
              properties: {
                principalId: guid('other')
                roleDefinitionId: guid('role')
              }
              dependsOn: [
                first
              ]
            }
            """, false, "Classic resource identifiers are inferred from the name expressions.");
    }

    [TestMethod]
    public async Task Array_argument_should_not_be_interpolated_into_a_single_line_string()
    {
        await VerifyRoundtrip("""
            var value = concat(
              'abc',
              any(['hello']),
              'def'
            )
            """, false);
    }

    [TestMethod]
    public async Task Description_decorator_should_remain_qualified_when_shadowed()
    {
        await VerifyRoundtrip("""
            @sys.description('my description')
            param description string
            """, false);
    }
}
