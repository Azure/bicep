// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.IntegrationTests.Decorators;

[TestClass]
public class TimeoutDecoratorTests
{
    [TestMethod]
    [DataRow("'PT30M'", "PT30M")]
    [DataRow("duration", "[parameters('duration')]")]
    public void Timeout_EmitsLiteralAndParameterDurations(string argument, string expected)
    {
        var result = CompilationHelper.Compile(
            new ServiceBuilder(),
            ("bicepconfig.json", """{"experimentalFeaturesEnabled":{"timeout":true}}"""),
            ("main.bicep", $$"""
                param duration string = 'PT30M'

                @timeout({{argument}})
                @retryOn(['Conflict'], 2)
                resource account 'Microsoft.Storage/storageAccounts@2023-01-01' = {
                  name: 'teststorage'
                  location: 'eastus'
                  kind: 'StorageV2'
                  sku: {
                    name: 'Standard_LRS'
                  }
                }
                """));

        result.Diagnostics.ExcludingLinterDiagnostics().Should().BeEmpty();
        result.Template.Should().NotBeNull()
            .And.HaveValueAtPath("$.languageVersion", "2.1-experimental")
            .And.HaveValueAtPath("$.resources.account.@options.timeout", new JArray(expected))
            .And.HaveValueAtPath("$.resources.account.@options.retryOn", new JArray(new JArray("Conflict"), 2));
    }

    [TestMethod]
    [DataRow("resourceGroup")]
    [DataRow("subscription")]
    public void Timeout_OnModuleLoopSurvivesLowering(string scope)
    {
        var result = CompilationHelper.Compile(
            new ServiceBuilder(),
            ("bicepconfig.json", """{"experimentalFeaturesEnabled":{"timeout":true}}"""),
            ("main.bicep", $$"""
                targetScope = '{{scope}}'

                param duration string = 'PT30M'
                param enabled bool = true

                @timeout(duration)
                @batchSize(1)
                module children 'child.bicep' = [for i in range(0, 2): if (enabled) {
                  name: 'child-${i}'
                }]
                """),
            ("child.bicep", $"targetScope = '{scope}'"));

        result.Diagnostics.ExcludingLinterDiagnostics().Should().BeEmpty();
        result.Template.Should().NotBeNull()
            .And.HaveValueAtPath("$.resources.children.type", "Microsoft.Resources/deployments")
            .And.HaveValueAtPath("$.resources.children.@options.timeout", new JArray("[parameters('duration')]"))
            .And.HaveValueAtPath("$.resources.children.copy.batchSize", 1)
            .And.HaveValueAtPath("$.resources.children.condition", "[parameters('enabled')]");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("not-a-duration")]
    [DataRow("PT0S")]
    [DataRow("-PT1S")]
    [DataRow("P999999999999999999D")]
    public void Timeout_RejectsInvalidLiteralDurations(string duration)
    {
        var result = CompilationHelper.Compile(
            new ServiceBuilder(),
            ("bicepconfig.json", """{"experimentalFeaturesEnabled":{"timeout":true}}"""),
            ("main.bicep", $$"""
                @timeout('{{duration}}')
                resource group 'Microsoft.Resources/resourceGroups@2024-03-01' = {
                  name: 'test'
                  location: 'eastus'
                }
                targetScope = 'subscription'
                """));

        result.Template.Should().BeNull();
        result.Diagnostics.Should().Contain(x => x.Code == "BCP474" && x.Level == DiagnosticLevel.Error);
    }

    [TestMethod]
    public void Timeout_RejectsExistingResources()
    {
        var result = CompilationHelper.Compile(
            new ServiceBuilder(),
            ("bicepconfig.json", """{"experimentalFeaturesEnabled":{"timeout":true}}"""),
            ("main.bicep", """
                @timeout('PT30M')
                resource account 'Microsoft.Storage/storageAccounts@2023-01-01' existing = {
                  name: 'teststorage'
                }
                """));

        result.Template.Should().BeNull();
        result.Diagnostics.Should().Contain(x => x.Code == "BCP475" && x.Level == DiagnosticLevel.Error);
    }

    [TestMethod]
    public void Timeout_RejectsLocalModules()
    {
        var result = CompilationHelper.Compile(
            new ServiceBuilder(),
            ("bicepconfig.json", """{"experimentalFeaturesEnabled":{"timeout":true,"localDeploy":true}}"""),
            ("main.bicep", """
                targetScope = 'local'

                @timeout('PT30M')
                module child 'child.bicep' = {}
                """),
            ("child.bicep", "targetScope = 'local'"));

        result.Template.Should().BeNull();
        result.Diagnostics.Should().Contain(x => x.Code == "BCP475" && x.Level == DiagnosticLevel.Error);
    }

    [TestMethod]
    public void Timeout_RejectsResourceDependentDurations()
    {
        var result = CompilationHelper.Compile(
            new ServiceBuilder(),
            ("bicepconfig.json", """{"experimentalFeaturesEnabled":{"timeout":true}}"""),
            ("main.bicep", """
                resource existingAccount 'Microsoft.Storage/storageAccounts@2023-01-01' existing = {
                  name: 'existingstorage'
                }

                @timeout(existingAccount.properties.primaryEndpoints.blob)
                resource group 'Microsoft.Resources/resourceGroups@2024-03-01' = {
                  name: 'test'
                  location: 'eastus'
                }
                targetScope = 'subscription'
                """));

        result.Template.Should().BeNull();
        result.Diagnostics.Should().Contain(x => x.Code == "BCP432" && x.Level == DiagnosticLevel.Error);
    }

    [TestMethod]
    public void Timeout_IsUnavailableByDefault()
    {
        var result = CompilationHelper.Compile("""
            @timeout('PT30M')
            resource account 'Microsoft.Storage/storageAccounts@2023-01-01' existing = {
              name: 'teststorage'
            }
            """);

        result.Template.Should().BeNull();
        result.Diagnostics.Should().Contain(x => x.Code == "BCP057" && x.Level == DiagnosticLevel.Error);
    }
}
