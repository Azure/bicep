// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Decompiler.Exceptions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bicep.Decompiler.IntegrationTests.RoundtripTests;

namespace Bicep.Decompiler.IntegrationTests;

// These tests pin the current failure stage. When a limitation is fixed, move its source to VerifyRoundtrip.
[TestClass]
[TestCategory("KnownLimitation")]
public class RoundtripLimitationTests
{
    private static async Task VerifyRejection(string source, string message, params (string path, string contents)[] additionalFiles)
    {
        var template = CompileOriginal(source, "{}", additionalFiles);
        Func<Task> convert = () => Decompile(template);
        await convert.Should().ThrowAsync<ConversionFailedException>().WithMessage($"*{message}*");
    }

    private static async Task VerifyCompilationErrors(string source, string[] codes, string diagnosticText, params (string path, string contents)[] additionalFiles)
    {
        var template = CompileOriginal(source, "{}", additionalFiles);
        var files = await Decompile(template);
        var result = Recompile(files, "{}");
        result.Should().NotGenerateATemplate();
        var errors = result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error).ToArray();
        errors.Select(d => d.Code).Distinct()
            .Should().BeEquivalentTo(codes, "the decompiled entry point was:\n{0}", files["main.bicep"]);
        errors.Should().Contain(d => d.Message.Contains(diagnosticText, StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("item")]
    [DataRow("concat(item, i)")]
    public async Task Module_collections_should_retain_distinct_copy_names(string name)
    {
        await VerifyRejection($$"""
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
            """, "Unable to pick unique name for resource Microsoft.Resources/deployments", ("child.bicep", ""));
    }

    [TestMethod]
    public async Task Resource_collections_should_retain_distinct_copy_names()
    {
        await VerifyRejection("""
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
            """, "Unable to pick unique name for resource Microsoft.Network/virtualNetworks");
    }

    [TestMethod]
    public async Task Two_module_collections_with_different_scopes_should_not_share_an_identifier()
    {
        await VerifyCompilationErrors("""
            param names array

            module first 'child.bicep' = [for item in names: {
              name: item
              scope: resourceGroup('one')
            }]
            module second 'child.bicep' = [for item in names: {
              name: item
              scope: resourceGroup('two')
            }]
            """, ["BCP028"], "declared multiple times", additionalFiles: [("child.bicep", "")]);
    }

    [TestMethod]
    [DataRow("_", "__")]
    [DataRow("w38__", "w38___")]
    public async Task Variable_names_should_preserve_repeated_underscores(string first, string second)
    {
        await VerifyRejection($"""
            var {first} = 1
            var {second} = {first} + 1
            """, "Unable to pick unique name for variable");
    }

    [TestMethod]
    public async Task Tenant_module_should_preserve_management_group_scope()
    {
        await VerifyRejection("""
            targetScope = 'tenant'

            module child 'child.bicep' = {
              name: 'child'
              scope: managementGroup('group')
            }
            """, "The 'scope' property is not supported", ("child.bicep", "targetScope = 'managementGroup'"));
    }

    [TestMethod]
    public async Task Untyped_parameter_schema_should_roundtrip_as_any()
    {
        await VerifyRejection("param value any", "Parameter 'value' is missing the required 'type' property");
    }

    [TestMethod]
    public async Task Secure_module_parameter_should_preserve_the_Key_Vault_reference()
    {
        await VerifyRejection("""
            resource vault 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
              name: 'myvault'
            }

            module child 'child.bicep' = {
              name: 'child'
              params: {
                secret: vault.getSecret('secretName', 'version')
              }
            }
            """, "Failed to convert parameter \"secret\": KeyVault secret references are not currently supported",
            ("child.bicep", "@secure()\nparam secret string"));
    }

    [TestMethod]
    [DataRow("tenant")]
    [DataRow("managementGroup")]
    [DataRow("subscription")]
    public async Task Dependencies_should_use_symbols_rather_than_scoped_resource_ID_strings(string scope)
    {
        await VerifyCompilationErrors($$"""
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
            """, ["BCP034"], "provided item was of type \"string\"");
    }

    [TestMethod]
    public async Task Array_argument_should_not_be_interpolated_into_a_single_line_string()
    {
        await VerifyCompilationErrors("""
            var value = concat(
              'abc',
              any(['hello']),
              'def'
            )
            """, ["BCP087", "BCP004", "BCP007"], "Array and object literals are not allowed here");
    }

    [TestMethod]
    public async Task Description_decorator_should_remain_qualified_when_shadowed()
    {
        await VerifyCompilationErrors("""
            @sys.description('my description')
            param description string
            """, ["BCP079"], "referencing its own declaration");
    }
}
