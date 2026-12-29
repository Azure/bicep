// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using Bicep.McpServer.Core;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Bicep.McpServer.UnitTests;

[TestClass]
public class BicepDeploymentToolsTests
{
    [NotNull]
    public TestContext? TestContext { get; set; }

    private static IServiceProvider GetServiceProvider()
    {
        var services = new ServiceCollection();
        services
            .AddBicepMcpServer();

        return services.BuildServiceProvider();
    }

    private readonly BicepDeploymentTools tools = GetServiceProvider().GetRequiredService<BicepDeploymentTools>();
    private readonly BicepCompilerTools compilerTools = GetServiceProvider().GetRequiredService<BicepCompilerTools>();

    [TestMethod]
    public async Task GetDeploymentSnapshot_returns_a_valid_snapshot()
    {
        var outputFolder = FileHelper.SaveResultFiles(TestContext, [
            new("main.bicep", """
                @description('Storage Account type')
                param storageAccountType string = 'Standard_LRS'
                
                @description('The storage account location.')
                param location string = resourceGroup().location
                
                @description('The name of the storage account')
                param storageAccountName string = 'store${uniqueString(resourceGroup().id)}'
                
                resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = {
                  name: storageAccountName
                  location: location
                  sku: {
                    name: storageAccountType
                  }
                  kind: 'StorageV2'
                  properties: {}
                }
                """),
            new("main.bicepparam", """
                using './main.bicep'

                param location = 'eastus'
                """),
        ]);

        var response = await tools.GetDeploymentSnapshot(
            filePath: Path.Combine(outputFolder, "main.bicepparam"),
            tenantId: null,
            subscriptionId: "1ec1dd71-d88e-465d-95e2-4996c828833a",
            resourceGroup: "myRg",
            location: "antartica",
            deploymentName: null,
            cancellationToken: default);
        JsonSerializer.Serialize(response).Should().DeepEqualJson("""
        {
          "PredictedResources": [
            {
              "id": "/subscriptions/1ec1dd71-d88e-465d-95e2-4996c828833a/resourceGroups/myRg/providers/Microsoft.Storage/storageAccounts/storejztimcr36svny",
              "type": "Microsoft.Storage/storageAccounts",
              "name": "storejztimcr36svny",
              "apiVersion": "2022-09-01",
              "location": "eastus",
              "sku": {
                "name": "Standard_LRS"
              },
              "kind": "StorageV2",
              "properties": {}
            }
          ],
          "Diagnostics": [],
          "Outputs": {}
        }
        """);
    }

    [TestMethod]
    public async Task GenerateSnapshotParameterFiles_generates_compilable_scenarios_for_complex_module_schema()
    {
        var outputFolder = FileHelper.SaveResultFiles(TestContext, [
            new("main.bicep", """
                @discriminator('kind')
                type AuthConfig = {
                  kind: 'none'
                } | {
                  kind: 'apiKey'
                  @minLength(8)
                  headerName: string
                  expiresInDays: int?
                }

                type NestedRule = {
                  name: string
                  enabled: bool
                }

                type EndpointConfig = {
                  endpointName: string
                  auth: AuthConfig
                  rules: NestedRule[]
                }

                @minLength(3)
                @maxLength(24)
                param workspaceName string

                param subscriptionId string

                param location string = 'westus2'

                @allowed([
                  'Standard'
                  'Premium'
                ])
                param tier string = 'Standard'

                param enableDiagnostics bool = false

                @minValue(1)
                @maxValue(365)
                param retentionDays int = 30

                param endpoints EndpointConfig[]

                param pair [string, int]

                resource workspace 'Microsoft.OperationalInsights/workspaces@2022-10-01' = {
                  name: workspaceName
                  location: location
                  properties: {
                    retentionInDays: retentionDays
                  }
                }

                output selectedTier string = tier
                output diagnosticsEnabled bool = enableDiagnostics
                output endpointCount int = length(endpoints)
                output pairSummary string = '${pair[0]}-${pair[1]}'
                output subId string = subscriptionId
                """),
        ]);

        var mainPath = Path.Combine(outputFolder, "main.bicep");
        var response = await tools.GenerateSnapshotParameterFiles(mainPath);

        response.Warnings.Should().BeEmpty();
        response.Files.Select(f => f.FileName).Should().BeEquivalentTo([
            "minimal.bicepparam",
            "full.bicepparam",
            "endpoints-0-auth-none.bicepparam",
            "enable-diagnostics-true.bicepparam",
            "tier-premium.bicepparam",
            "endpoints-0-rules-0-enabled-true.bicepparam",
        ]);

        var minimal = response.Files.Single(f => f.FileName == "minimal.bicepparam");
        minimal.Content.Should().Contain("using './main.bicep'");
        minimal.Content.Should().Contain("param workspaceName = 'workspace01'");
        minimal.Content.Should().Contain("param subscriptionId = '00000000-0000-0000-0000-000000000000'");
        minimal.Content.Should().Contain("param endpoints = []");
        minimal.Content.Should().NotContain("param location =");
        minimal.Content.Should().NotContain("param tier =");

        var full = response.Files.Single(f => f.FileName == "full.bicepparam");
        full.Content.Should().Contain("param location = 'westus2'");
        full.Content.Should().Contain("param tier = 'Standard'");
        full.Content.Should().Contain("param enableDiagnostics = false");
        full.Content.Should().Contain("param retentionDays = 30");
        full.Content.Should().Contain("kind: 'apiKey'");
        full.Content.Should().Contain("rules: [");

        var noneBranch = response.Files.Single(f => f.FileName == "endpoints-0-auth-none.bicepparam");
        noneBranch.Content.Should().Contain("kind: 'none'");
        noneBranch.Content.Should().NotContain("headerName:");

        var diagTrue = response.Files.Single(f => f.FileName == "enable-diagnostics-true.bicepparam");
        diagTrue.Content.Should().Contain("param enableDiagnostics = true");

        var tierPremium = response.Files.Single(f => f.FileName == "tier-premium.bicepparam");
        tierPremium.Content.Should().Contain("param tier = 'Premium'");

        var nestedRuleEnabled = response.Files.Single(f => f.FileName == "endpoints-0-rules-0-enabled-true.bicepparam");
        nestedRuleEnabled.Content.Should().Contain("enabled: true");

        foreach (var file in response.Files)
        {
            var paramPath = Path.Combine(outputFolder, file.FileName);
            File.WriteAllText(paramPath, file.Content);

            var buildResult = await compilerTools.BuildBicepparam(paramPath);
            buildResult.Success.Should().BeTrue($"generated file '{file.FileName}' should compile cleanly:\n{file.Content}");
            buildResult.Diagnostics.Should().NotContain(d => d.Level == "Error");

            var snapshot = await tools.GetDeploymentSnapshot(
                filePath: paramPath,
                subscriptionId: "00000000-0000-0000-0000-000000000000",
                resourceGroup: "rg-test-01",
                location: "eastus");
            snapshot.Diagnostics.Should().BeEmpty($"snapshot for '{file.FileName}' should have no diagnostics");
            snapshot.PredictedResources.Should().ContainSingle();
        }
    }

    [TestMethod]
    public async Task GenerateSnapshotParameterFiles_handles_constraints_using_path_and_max_scenarios()
    {
        var outputFolder = FileHelper.SaveResultFiles(TestContext, [
            new("main.bicep", """
                @minLength(10)
                @maxLength(12)
                param shortCode string

                @minValue(5)
                @maxValue(10)
                param count int

                @minLength(2)
                param tags string[]

                @discriminator('mode')
                type Mode = {
                  mode: 'a'
                } | {
                  mode: 'b'
                } | {
                  mode: 'c'
                }

                param modeConfig Mode
                param flag bool = true
                """),
            new("bicepconfig.json", """
                {
                  "formatting": {
                    "indentSize": 4
                  }
                }
                """),
        ]);

        var mainPath = Path.Combine(outputFolder, "main.bicep");
        var response = await tools.GenerateSnapshotParameterFiles(mainPath, usingPath: "../../main.bicep", maxScenarios: 3);

        response.Warnings.Should().BeEmpty();
        response.Files.Should().HaveCount(3);
        response.Files.Select(f => f.FileName).Should().Equal([
            "minimal.bicepparam",
            "full.bicepparam",
            "mode-config-b.bicepparam",
        ]);

        var minimal = response.Files[0].Content;
        minimal.Should().Contain("using '../../main.bicep'");
        minimal.Should().Contain("param shortCode = 'exampleaaa'");
        minimal.Should().Contain("param count = 5");
        minimal.Should().Contain("    'example'");
        minimal.Should().Contain("    mode: 'a'");
    }

    [TestMethod]
    public async Task GenerateSnapshotParameterFiles_handles_zero_parameters_without_duplicates()
    {
        var bicepPath = FileHelper.SaveResultFile(TestContext, "main.bicep", """
            output greeting string = 'hello'
            """);

        var response = await tools.GenerateSnapshotParameterFiles(bicepPath);

        response.Warnings.Should().BeEmpty();
        var file = response.Files.Should().ContainSingle().Subject;
        file.FileName.Should().Be("minimal.bicepparam");
        file.Content.Should().Contain("using './main.bicep'");
    }

    [TestMethod]
    public async Task GenerateSnapshotParameterFiles_handles_nullable_and_recursive_types_safely()
    {
        var outputFolder = FileHelper.SaveResultFiles(TestContext, [
            new("main.bicep", """
                type Node = {
                  label: string
                  child: Node?
                }

                type Tree = {
                  label: string
                  children: Tree[]?
                }

                param root Node
                param tree Tree
                param optionalText string?
                param optionalConfig {
                  tag: string
                }?

                output summary object = {
                  root: root
                  tree: tree
                  optionalText: optionalText
                  optionalConfig: optionalConfig
                }
                """),
        ]);

        var mainPath = Path.Combine(outputFolder, "main.bicep");
        var response = await tools.GenerateSnapshotParameterFiles(mainPath);

        response.Files.Should().HaveCount(2);
        response.Warnings.Should().Contain(w => w.Contains("recursive type cycle"));

        var minimal = response.Files.Single(f => f.FileName == "minimal.bicepparam");
        minimal.Content.Should().Contain("param root = {");
        minimal.Content.Should().Contain("param tree = {");
        minimal.Content.Should().NotContain("optionalText");
        minimal.Content.Should().NotContain("optionalConfig");
        minimal.Content.Should().NotContain("child:");
        minimal.Content.Should().NotContain("children:");

        var full = response.Files.Single(f => f.FileName == "full.bicepparam");
        full.Content.Should().Contain("child: {");
        full.Content.Should().Contain("children: [");
        full.Content.Should().Contain("optionalText = 'example'");
        full.Content.Should().Contain("param optionalConfig = {");
        full.Content.Should().Contain("tag: 'example'");

        foreach (var file in response.Files)
        {
            var paramPath = Path.Combine(outputFolder, file.FileName);
            File.WriteAllText(paramPath, file.Content);

            var buildResult = await compilerTools.BuildBicepparam(paramPath);
            buildResult.Success.Should().BeTrue($"generated file '{file.FileName}' should compile cleanly:\n{file.Content}");
            buildResult.Diagnostics.Should().NotContain(d => d.Level == "Error");
            buildResult.Diagnostics.Should().NotContain(d => d.Level == "Warning");
        }
    }

    [TestMethod]
    public async Task GenerateSnapshotParameterFiles_supports_resource_derived_types_unions_dictionaries_and_bicepparam_input()
    {
        var outputFolder = FileHelper.SaveResultFiles(TestContext, [
            new("main.bicep", """
                param subnetProps resourceInput<'Microsoft.Network/virtualNetworks/subnets@2023-05-01'>.properties

                @secure()
                param adminPassword string

                param endpointUri string

                param subnetMap {
                  *: {
                    addressPrefix: string
                    privateEndpoints: bool
                  }
                }

                @secure()
                output echoedPassword string = adminPassword
                output echoedUri string = endpointUri
                output addressPrefix string = subnetProps.?addressPrefix ?? ''
                output hasMapEntry bool = !empty(subnetMap)
                """),
            new("seed.bicepparam", """
                using './main.bicep'
                """),
        ]);

        var seedPath = Path.Combine(outputFolder, "seed.bicepparam");
        var response = await tools.GenerateSnapshotParameterFiles(seedPath);

        response.Warnings.Should().NotContain(w => w.StartsWith("Module diagnostic"));
        response.Files.Select(f => f.FileName).Should().Contain([
            "minimal.bicepparam",
            "full.bicepparam",
            "subnet-map-item1-private-endpoints-true.bicepparam",
            "subnet-props-private-endpoint-network-policies-enabled.bicepparam",
            "subnet-props-private-endpoint-network-policies-custom-string.bicepparam",
        ]);

        var minimal = response.Files.Single(f => f.FileName == "minimal.bicepparam");
        minimal.Content.Should().Contain("using './main.bicep'");
        minimal.Content.Should().Contain("param adminPassword = 'test-only-placeholder'");
        minimal.Content.Should().Contain("param endpointUri = 'https://example.com'");

        var full = response.Files.Single(f => f.FileName == "full.bicepparam");
        full.Content.Should().Contain("item1: {");
        full.Content.Should().Contain("addressPrefix: '10.0.0.0/24'");

        foreach (var file in response.Files)
        {
            var paramPath = Path.Combine(outputFolder, file.FileName);
            File.WriteAllText(paramPath, file.Content);

            var buildResult = await compilerTools.BuildBicepparam(paramPath);
            buildResult.Success.Should().BeTrue($"generated file '{file.FileName}' should compile cleanly:\n{file.Content}");
            buildResult.Diagnostics.Should().NotContain(d => d.Level == "Error");
            buildResult.Diagnostics.Should().NotContain(d => d.Code == "BCP037");
        }
    }

    [TestMethod]
    public async Task GenerateSnapshotParameterFiles_handles_module_errors_and_invalid_arguments()
    {
        var outputFolder = FileHelper.SaveResultFiles(TestContext, [
            new("broken.bicep", """
                var x string = 123
                param name string
                """),
            new("none.bicepparam", """
                using none
                """),
            new("readme.txt", "hello"),
        ]);

        var brokenResult = await tools.GenerateSnapshotParameterFiles(Path.Combine(outputFolder, "broken.bicep"));
        brokenResult.Warnings.Should().Contain(w => w.Contains("BCP033"));
        brokenResult.Files.Should().NotBeEmpty();

        var wrongExtAction = () => tools.GenerateSnapshotParameterFiles(Path.Combine(outputFolder, "readme.txt"));
        await wrongExtAction.Should().ThrowAsync<ArgumentException>();

        var usingNoneAction = () => tools.GenerateSnapshotParameterFiles(Path.Combine(outputFolder, "none.bicepparam"));
        await usingNoneAction.Should().ThrowAsync<InvalidOperationException>();

        var badMaxAction = () => tools.GenerateSnapshotParameterFiles(Path.Combine(outputFolder, "broken.bicep"), maxScenarios: 0);
        await badMaxAction.Should().ThrowAsync<ArgumentOutOfRangeException>();

        var tooHighMaxAction = () => tools.GenerateSnapshotParameterFiles(Path.Combine(outputFolder, "broken.bicep"), maxScenarios: 65);
        await tooHighMaxAction.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }
}
