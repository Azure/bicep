// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.IntegrationTests.Scenarios
{
    [TestClass]
    public class ScopeTests
    {
        [TestMethod]
        [DataRow("component app 'app.bicepparam' = {}", "component")]
        [DataRow("group apps = {}", "group")]
        [DataRow("rule rollout 'stages' = {}", "rule")]
        [DataRow("config settings = { values: {} }", "config")]
        [DataRow("component app 'app.bicepparam' = [for name in ['app']: if (true) { name: name }]", "component")]
        [DataRow("group apps = [for region in ['eastus']: { component app 'app.bicepparam' = {} }]", "group")]
        [DataRow("@description('app')\ncomponent app 'app.bicepparam' = {}", "component")]
        [DataRow("group apps = if (true) {\n@description('app')\ncomponent app 'app.bicepparam' = {}\n}", "group")]
        [DataRow("rule rollout 'stages' = if (true) {}", "rule")]
        public void Orchestration_syntax_is_blocked_outside_orchestrator_scope_and_emits_inside(string declaration, string keyword)
        {
            var blocked = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true }),
                ("app.bicep", ""),
                ("app.bicepparam", "using './app.bicep'"),
                ("main.bicep", $"targetScope = 'resourceGroup'\n{declaration}"));

            blocked.Diagnostics.Should().Contain(d => d.Code == "BCP471" && d.Message.Contains($"\"{keyword}\""));
            blocked.Should().NotGenerateATemplate();

            var allowed = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true }),
                ("app.bicep", ""),
                ("app.bicepparam", "using './app.bicep'"),
                ("main.bicep", $"targetScope = 'orchestrator'\n{declaration}"));

            allowed.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            allowed.Template.Should().NotBeNull();
        }

        [TestMethod]
        [DataRow("", false)]
        [DataRow("\"orchestration\": false", false)]
        [DataRow("\"orchestration\": true", true)]
        public void Orchestration_declaration_parsing_uses_the_file_configuration(string setting, bool enabled)
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides),
                ("bicepconfig.json", $$"""
                    {
                      "experimentalFeaturesEnabled": { {{setting}} }
                    }
                    """),
                ("app.bicep", ""),
                ("app.bicepparam", "using './app.bicep'"),
                ("main.bicep", """
                    targetScope = 'orchestrator'
                    component app 'app.bicepparam' = {}
                    """));

            result.BicepFile.ProgramSyntax.Declarations.OfType<StackDeclarationSyntax>().Should().HaveCount(enabled ? 1 : 0);
            if (enabled)
            {
                result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
                result.Template.Should().NotBeNull();
            }
            else
            {
                result.Diagnostics.Should().Contain(d => d.Code == "BCP007");
                result.Should().NotGenerateATemplate();
            }
        }

        [TestMethod]
        [DataRow("", false)]
        [DataRow("\"orchestration\": false", false)]
        [DataRow("\"orchestration\": true", true)]
        public void Orchestrator_scope_requires_explicit_opt_in(string setting, bool enabled)
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides),
                ("bicepconfig.json", $$"""
                    {
                      "experimentalFeaturesEnabled": { {{setting}} }
                    }
                    """),
                ("main.bicep", "targetScope = 'orchestrator'"));

            if (enabled)
            {
                result.Should().NotHaveAnyDiagnostics();
                result.Compilation.GetEntrypointSemanticModel().TargetScope.Should().Be(ResourceScope.Orchestrator);
            }
            else
            {
                result.Diagnostics.Should().ContainSingle().Which.Code.Should().Be("BCP033");
                result.Should().NotGenerateATemplate();
            }
        }

        [TestMethod]
        [DataRow("local", true, false)]
        [DataRow("orchestrator", false, true)]
        public void Experimental_target_scopes_are_enabled_independently(string scope, bool orchestration, bool localDeploy)
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides with
                {
                    OrchestrationEnabled = orchestration,
                    LocalDeployEnabled = localDeploy,
                }),
                $"targetScope = '{scope}'");

            result.Diagnostics.Should().ContainSingle().Which.Code.Should().Be("BCP033");
            result.Should().NotGenerateATemplate();
        }

        [TestMethod]
        [DataRow("tenant")]
        [DataRow("managementGroup")]
        [DataRow("subscription")]
        [DataRow("resourceGroup")]
        [DataRow("local")]
        public void Enabling_orchestration_does_not_change_existing_scope_templates(string scope)
        {
            var source = $"""
                targetScope = '{scope}'
                output value int = 42
                """;

            var features = BicepTestConstants.FeatureOverrides with { LocalDeployEnabled = scope == "local" };
            var control = CompilationHelper.Compile(new ServiceBuilder().WithFeatureOverrides(features), source);
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(features with { OrchestrationEnabled = true }),
                source);

            control.Should().NotHaveAnyDiagnostics();
            result.Should().NotHaveAnyDiagnostics();
            result.Template.Should().DeepEqual(control.Template!);
        }

        [TestMethod]
        public void Enabling_orchestration_does_not_restrict_ordinary_files()
        {
            (string, string)[] files = [
                ("main.bicep", """
                    resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
                      name: 'storage'
                      location: 'eastus'
                      kind: 'StorageV2'
                      sku: { name: 'Standard_LRS' }
                    }
                    module child './child.bicep' = { name: 'child' }
                    output storageName string = storage.name
                    output childValue string = child.outputs.value
                    """),
                ("child.bicep", "output value string = 'value'"),
            ];
            var control = CompilationHelper.Compile(files);
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true }),
                files);

            control.Should().NotHaveAnyDiagnostics();
            result.Should().NotHaveAnyDiagnostics();
            result.Template.Should().DeepEqual(control.Template!);
        }

        [TestMethod]
        [DataRow("output value string = 'value'", "output")]
        [DataRow("resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = { name: 'storage', location: 'eastus', kind: 'StorageV2', sku: { name: 'Standard_LRS' } }", "resource")]
        [DataRow("resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = { name: 'storage' }", "resource")]
        [DataRow("resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = [for name in ['storage']: { name: name, location: 'eastus', kind: 'StorageV2', sku: { name: 'Standard_LRS' } }]", "resource")]
        [DataRow("module child './child.bicep' = { name: 'child' }", "module")]
        public void Orchestrator_scope_blocks_ordinary_declarations(string declaration, string keyword)
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true }),
                ("main.bicep", $"""
                    targetScope = 'orchestrator'
                    {declaration}
                    """),
                ("child.bicep", ""));

            result.Should().ContainDiagnostic("BCP470", DiagnosticLevel.Error,
                $"""Usage of syntax with keyword "{keyword}" is not permitted if the target scope is set to "orchestrator".""");
            result.Should().NotGenerateATemplate();
        }

        [TestMethod]
        public void Orchestrator_scope_supports_shared_language_declarations()
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true }),
                """
                targetScope = 'orchestrator'
                type environment = 'dev' | 'prod'
                param env environment = 'dev'
                var settings = { environment: env }
                """);

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        }

        [TestMethod]
        public void UsingIndexValueInModuleScope_ShouldInlineTheResourceGroupName()
        {
            var result = CompilationHelper.Compile(("main.bicep", @"
targetScope = 'subscription'

// parameters
param tags object
param location string

// variables
var resourceGroups = [
  'test-uat-rg'
  'test-uat-blue-rg'
  'test-uat-green-rg'
]

// base resource group deployment
resource rgs 'Microsoft.Resources/resourceGroups@2021-04-01' = [for rgname in resourceGroups: {
  name: rgname
  location: location
  tags: tags
}]

module storage 'storage.bicep' = {
  name: 'str'
  scope: rgs[0]
  params: {
    environment: 'uat'
  }
}
"), ("storage.bicep", @"
param environment string
output env string = environment
"));

            result.Should().NotHaveAnyDiagnostics();
            using (new AssertionScope())
            {
                result.Template.Should().HaveValueAtPath("$.resources[?(@.name == 'str')].resourceGroup", "[variables('resourceGroups')[0]]");
            }
        }

        [TestMethod]
        public void UsingIndexValueInModuleScope_ShouldInlineTheManagementGroupName_1()
        {
            var result = CompilationHelper.Compile(("main.bicep", @"
targetScope = 'tenant'

// variables
var managementGroups = [
  'mg1'
  'mg2'
]

resource mgs 'Microsoft.Management/managementGroups@2020-02-01' = [for mgname in managementGroups: {
  name: mgname  
}]


module mod 'mod.bicep' = {
  name: 'mod'
  scope: mgs[0]
  params: {
    environment: 'uat'
  }
}
"), ("mod.bicep", @"
targetScope = 'managementGroup'
param environment string
output env string = environment
"));

            result.Should().NotHaveAnyDiagnostics();
            using (new AssertionScope())
            {
                result.Template.Should().HaveValueAtPath("$.resources[?(@.name == 'mod')].scope", "[format('Microsoft.Management/managementGroups/{0}', variables('managementGroups')[0])]");
            }
        }

        [TestMethod]
        public void UsingIndexValueInModuleScope_ShouldInlineTheManagementGroupName_2()
        {
            var result = CompilationHelper.Compile(("main.bicep", @"
targetScope = 'tenant'

// variables
var managementGroups = [
  'mg1'
  'mg2'
]

resource mgs 'Microsoft.Management/managementGroups@2020-02-01' existing = [for mgname in managementGroups: {
  name: mgname  
}]


module mod 'mod.bicep' = {
  name: 'mod'
  scope: mgs[0]
  params: {
    environment: 'uat'
  }
}
"), ("mod.bicep", @"
targetScope = 'managementGroup'
param environment string
output env string = environment
"));

            result.Should().NotHaveAnyDiagnostics();
            using (new AssertionScope())
            {
                result.Template.Should().HaveValueAtPath("$.resources[?(@.name == 'mod')].scope", "[format('Microsoft.Management/managementGroups/{0}', variables('managementGroups')[0])]");
            }
        }

        [TestMethod]
        public void UsingIndexValueInModuleScope_ShouldInlineTheResourceGroupAndSubscription()
        {
            var result = CompilationHelper.Compile(("main.bicep", @"
targetScope = 'subscription'

// variables
var resourceGroups = [
  {
    name: 'test-uat-rg'
    sub: '00000000-0000-0000-0000-000000000000'
  } 
]

// base resource group deployment
resource rgs 'Microsoft.Resources/resourceGroups@2021-04-01' existing = [for rg in resourceGroups: {
  name: rg.name
  scope: subscription(rg.sub)  
}]

module storage 'storage.bicep' = {
  name: 'str'
  scope: rgs[0]
  params: {
    environment: 'uat'
  }
}
"), ("storage.bicep", @"
param environment string
output env string = environment
"));

            result.Should().NotHaveAnyDiagnostics();
            using (new AssertionScope())
            {
                result.Template.Should().HaveValueAtPath("$.resources[?(@.name == 'str')].resourceGroup", "[variables('resourceGroups')[0].name]");
                result.Template.Should().HaveValueAtPath("$.resources[?(@.name == 'str')].subscriptionId", "[variables('resourceGroups')[0].sub]");
            }
        }
        [TestMethod]
        public void ScopeToNestedChildResource_ShouldGenerateScopeIdCorrectly()
        {
            var result = CompilationHelper.Compile(("main.bicep", @"
param postgreSqlServerId string
param PSQL_DATABASES {
  database: {
    name: string
    charset: string?
    collation: string?
  }
}[]

resource postgreSQL 'Microsoft.DBForPostgreSQL/servers@2017-12-01' existing = {
  name: last(split(postgreSqlServerId, '/'))!
  resource database 'databases' = [for (item, index) in PSQL_DATABASES: {
    name: item.database.name
    properties: {
      charset: item.database.?charset ?? 'utf8'
      collation: item.database.?collation ?? 'English_United States.1252'
    }
  }]
}

resource dbLocks 'Microsoft.Authorization/locks@2016-09-01' = [for (item, index) in PSQL_DATABASES: {
  name: 'dbLock'
  scope: postgreSQL::database[index]
  properties: {
    level: 'CanNotDelete'
    notes: 'Database cannot be deleted'
  }
}]
"));

            result.Should().NotHaveAnyDiagnostics();
            using (new AssertionScope())
            {
                result.Template.Should().HaveValueAtPath("$.resources['dbLocks'].scope", "[resourceId('Microsoft.DBforPostgreSQL/servers/databases', last(split(parameters('postgreSqlServerId'), '/')), parameters('PSQL_DATABASES')[copyIndex()].database.name)]");
                result.Template.Should().HaveValueAtPath("$.resources['dbLocks'].dependsOn", new JArray
                {
                    "[format('postgreSQL::database[{0}]', copyIndex())]"
                });
            }
        }
    }
}
