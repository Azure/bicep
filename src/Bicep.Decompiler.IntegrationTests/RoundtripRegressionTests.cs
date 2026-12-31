// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Decompiler.Exceptions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bicep.Decompiler.IntegrationTests.RoundtripTests;

namespace Bicep.Decompiler.IntegrationTests;

[TestClass]
public class RoundtripRegressionTests
{
    private static string Config(bool symbolic) => symbolic ? """{"experimentalFeaturesEnabled":{"symbolicNameCodegen":true}}""" : "{}";

    private static async Task VerifyRejection(string message, string source, bool symbolic = true, params (string path, string contents)[] additionalFiles)
    {
        var template = CompileOriginal(source, Config(symbolic), additionalFiles);
        var error = await Assert.ThrowsExactlyAsync<ConversionFailedException>(() => Decompile(template));
        error.Message.Should().Contain(message);
    }

    private static async Task VerifyErrors(string[] codes, string source, bool symbolic = true, params (string path, string contents)[] additionalFiles)
    {
        var config = Config(symbolic);
        var template = CompileOriginal(source, config, additionalFiles);
        var files = await Decompile(template);
        var result = Recompile(files, config);
        result.Template.Should().BeNull();
        result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error).Select(d => d.Code).Distinct().Should().BeEquivalentTo(codes);
    }

    [TestMethod]
    public async Task Erased_any_casts_on_literal_access_should_roundtrip()
    {
        await VerifyRejection("Expected 0 properties for function true", """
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
        await VerifyRejection("Expected to find an object, but found an expression", """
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
            """, symbolic,
            additionalFiles: [("child.bicep", "@secure()\nparam secret string")]);
    }

    [TestMethod]
    public async Task Looped_secret_uses_the_selected_vault_and_version()
    {
        await VerifyRejection("KeyVault secret references are not currently supported", """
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
            """,
            additionalFiles: [("child.bicep", "@secure()\nparam secret string")]);
    }

    [TestMethod]
    public async Task Indexed_scopes_do_not_duplicate_implicit_dependencies()
    {
        await VerifyErrors(["BCP036"], """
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
        await VerifyErrors(["BCP036"], """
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
        await VerifyErrors(["BCP028", "BCP034", "BCP053"], """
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
            """, false, additionalFiles: [("child.bicep", "")]);
    }

    [TestMethod]
    public async Task Classic_indexed_dependencies_preserve_the_index_expression()
    {
        await VerifyErrors(["BCP034"], """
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
            """, false);
    }

    [TestMethod]
    public async Task Metadata_preserves_separators_after_description_extraction()
    {
        await VerifyErrors(["BCP236"], """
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
}
