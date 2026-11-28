// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using Bicep.Core.Diagnostics;
using Bicep.Core.IntegrationTests.Extensibility;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.FileSystem;
using Bicep.Core.UnitTests.Utils;
using Bicep.Testing.Extensions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.IntegrationTests
{
    [TestClass]
    public class DeploymentModulesTests
    {
        [NotNull]
        public TestContext? TestContext { get; set; }

        private const string ApiVersion = "2026-10-05-preview";

        private ServiceBuilder ServicesOn => new ServiceBuilder().WithFeatureOverrides(new(TestContext, DeploymentModulesEnabled: true));

        private static JToken Res(CompilationHelper.CompilationResult result, string symbol)
            => result.Template!.SelectToken($"$.resources.{symbol}")!;

        private static JToken ModuleWithoutNestedTemplate(JToken module)
        {
            var clone = (JObject)module.Should().BeOfType<JObject>().Subject.DeepClone();
            var properties = clone["properties"].Should().BeOfType<JObject>().Subject;
            properties["template"].Should().BeOfType<JObject>();
            properties.Remove("template");
            return clone;
        }

        private static void AssertScopeId(CompilationHelper.CompilationResult result, string symbol, string expectedScopeId)
        {
            ModuleWithoutNestedTemplate(Res(result, symbol)).Should().DeepEqual(new JObject
            {
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = $"[format('{{0}}/{{1}}', split(deployment().name, '/')[0], '{symbol}')]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = expectedScopeId,
                    },
                },
            });
        }

        [TestMethod]
        public void Flag_off_emits_regular_deployments()
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(new(TestContext)),
                ("main.bicep", """
                    module mod 'mod.bicep' = {
                      name: 'mod'
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(result.Template!.SelectToken("$.resources[0]")!).Should().DeepEqual(new JObject
            {
                ["type"] = "Microsoft.Resources/deployments",
                ["apiVersion"] = "2025-04-01",
                ["name"] = "mod",
                ["properties"] = new JObject
                {
                    ["expressionEvaluationOptions"] = new JObject
                    {
                        ["scope"] = "inner",
                    },
                    ["mode"] = "Incremental",
                },
            });
        }

        [TestMethod]
        public void Same_scope_module_emits_deployment_module()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module mod 'mod.bicep' = {
                      name: 'myMod'
                      params: {
                        p: 'v'
                      }
                    }

                    output o string = mod.outputs.o
                    """),
                ("mod.bicep", """
                    param p string = 'x'
                    output o string = p
                    """));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "mod")).Should().DeepEqual(new JObject
            {
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], 'myMod')]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[resourceGroup().id]",
                    },
                    ["parameters"] = new JObject
                    {
                        ["p"] = new JObject
                        {
                            ["value"] = "v",
                        },
                    },
                },
            });
            result.Template!["languageVersion"].Should().DeepEqual("2.1-experimental");
            result.Template!["outputs"]!["o"].Should().DeepEqual(new JObject
            {
                ["type"] = "string",
                ["value"] = "[reference('mod').outputs.o.value]",
            });
        }

        [TestMethod]
        public void Module_without_name_gets_wrapped_generated_name()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module mod 'mod.bicep' = {
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "mod")).Should().DeepEqual(new JObject
            {
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], format('mod-{0}', uniqueString('mod', deployment().name)))]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[resourceGroup().id]",
                    },
                },
            });
        }

        [TestMethod]
        public void Explicit_resource_group_scopes_with_loops()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    param subId string
                    param names array

                    module a 'mod.bicep' = [for n in names: {
                      name: 'a${n}'
                      scope: resourceGroup('rg-${n}')
                    }]

                    module b 'mod.bicep' = [for n in names: {
                      name: 'b${n}'
                      scope: resourceGroup(subId, 'rg-${n}')
                    }]

                    module c 'mod.bicep' = {
                      name: 'c'
                      scope: resourceGroup('other')
                    }

                    module d 'mod.bicep' = {
                      name: 'd'
                      scope: resourceGroup(subId, 'other')
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "a")).Should().DeepEqual(new JObject
            {
                ["copy"] = new JObject
                {
                    ["name"] = "a",
                    ["count"] = "[length(parameters('names'))]",
                },
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], format('a{0}', parameters('names')[copyIndex()]))]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, format('rg-{0}', parameters('names')[copyIndex()]))]",
                    },
                },
            });
            ModuleWithoutNestedTemplate(Res(result, "b")).Should().DeepEqual(new JObject
            {
                ["copy"] = new JObject
                {
                    ["name"] = "b",
                    ["count"] = "[length(parameters('names'))]",
                },
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], format('b{0}', parameters('names')[copyIndex()]))]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[format('/subscriptions/{0}/resourceGroups/{1}', parameters('subId'), format('rg-{0}', parameters('names')[copyIndex()]))]",
                    },
                },
            });
            AssertScopeId(result, "c", "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, 'other')]");
            AssertScopeId(result, "d", "[format('/subscriptions/{0}/resourceGroups/{1}', parameters('subId'), 'other')]");
        }

        [TestMethod]
        public void Subscription_scope_parent_scopes()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    targetScope = 'subscription'

                    module implicitSub 'sub.bicep' = {
                      name: 'implicitSub'
                    }

                    module explicitSub 'sub.bicep' = {
                      name: 'explicitSub'
                      scope: subscription('xyz')
                    }

                    module rgMod 'mod.bicep' = {
                      name: 'rgMod'
                      scope: resourceGroup('rg')
                    }

                    module tenantMod 'tenant.bicep' = {
                      name: 'tenantMod'
                      scope: tenant()
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"),
                ("sub.bicep", "targetScope = 'subscription'\noutput o string = 'x'"),
                ("tenant.bicep", "targetScope = 'tenant'\noutput o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertScopeId(result, "implicitSub", "[subscription().id]");
            AssertScopeId(result, "explicitSub", "[format('/subscriptions/{0}', 'xyz')]");
            AssertScopeId(result, "rgMod", "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, 'rg')]");
            AssertScopeId(result, "tenantMod", "/");
        }

        [TestMethod]
        public void Management_group_scope_parent_scopes()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    targetScope = 'managementGroup'

                    module implicitMg 'mg.bicep' = {
                      name: 'implicitMg'
                    }

                    module explicitMg 'mg.bicep' = {
                      name: 'explicitMg'
                      scope: managementGroup('mg')
                    }
                    """),
                ("mg.bicep", "targetScope = 'managementGroup'\noutput o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertScopeId(result, "implicitMg", "[managementGroup().id]");
            AssertScopeId(result, "explicitMg", "[tenantResourceId('Microsoft.Management/managementGroups', 'mg')]");
        }

        [TestMethod]
        public void Tenant_scope_parent_with_management_group_module()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    targetScope = 'tenant'

                    module mg 'mg.bicep' = {
                      name: 'mg'
                      scope: managementGroup('mg')
                    }
                    """),
                ("mg.bicep", "targetScope = 'managementGroup'\noutput o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertScopeId(result, "mg", "[tenantResourceId('Microsoft.Management/managementGroups', 'mg')]");
        }

        [TestMethod]
        public void Conditional_module_and_depends_on()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    param deploy bool

                    module mod 'mod.bicep' = if (deploy) {
                      name: 'mod'
                    }

                    resource sa 'Microsoft.Storage/storageAccounts@2023-01-01' = {
                      name: 'sastorage1'
                      location: 'westus'
                      kind: 'StorageV2'
                      sku: {
                        name: 'Standard_LRS'
                      }
                      dependsOn: [
                        mod
                      ]
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "mod")).Should().DeepEqual(new JObject
            {
                ["condition"] = "[parameters('deploy')]",
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], 'mod')]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[resourceGroup().id]",
                    },
                },
            });
            Res(result, "sa")["dependsOn"].Should().DeepEqual(new JArray("mod"));
        }

        [TestMethod]
        public void Secure_output_uses_list_outputs_with_secure_values()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module mod 'mod.bicep' = {
                      name: 'mod'
                    }

                    output s string = mod.outputs.s
                    """),
                ("mod.bicep", """
                    @secure()
                    output s string = 'secret'
                    """));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            result.Template!["outputs"]!["s"].Should().DeepEqual(new JObject
            {
                ["type"] = "string",
                ["value"] = $"[listOutputsWithSecureValues('mod', '{ApiVersion}').s]",
            });
        }

        [TestMethod]
        public void Nested_modules_also_emit_deployment_modules()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module outer 'outer.bicep' = {
                      name: 'outer'
                    }
                    """),
                ("outer.bicep", """
                    module inner 'inner.bicep' = {
                      name: 'inner'
                    }
                    """),
                ("inner.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertScopeId(result, "outer", "[resourceGroup().id]");
            var inner = result.Template!.SelectToken("$.resources.outer.properties.template.resources.inner")!;
            ModuleWithoutNestedTemplate(inner).Should().DeepEqual(new JObject
            {
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], 'inner')]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[resourceGroup().id]",
                    },
                },
            });
        }

        [TestMethod]
        public void Module_name_access_returns_user_facing_name()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module mod 'mod.bicep' = {
                      name: 'myMod'
                    }

                    output n string = mod.name
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            result.Template!["outputs"]!["n"].Should().DeepEqual(new JObject
            {
                ["type"] = "string",
                ["value"] = "myMod",
            });
        }

        [TestMethod]
        public void Same_name_in_different_resource_groups_is_duplicate_when_flag_on()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module a 'mod.bicep' = {
                      name: 'deploy'
                      scope: resourceGroup('a')
                    }

                    module b 'mod.bicep' = {
                      name: 'deploy'
                      scope: resourceGroup('b')
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().HaveDiagnostics([
                ("BCP122", DiagnosticLevel.Error, "Modules: \"a\", \"b\" are defined with this same name in a file. Module names must be unique regardless of scope."),
                ("BCP122", DiagnosticLevel.Error, "Modules: \"a\", \"b\" are defined with this same name in a file. Module names must be unique regardless of scope."),
            ]);
        }

        [TestMethod]
        public void Loop_varying_only_scope_with_constant_name_is_invariant_when_flag_on()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    param rgs array

                    module mods 'mod.bicep' = [for rg in rgs: {
                      name: 'deploy'
                      scope: resourceGroup(rg)
                    }]
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Diagnostics.Should().Contain(d => d.Code == "BCP179");
        }

        [TestMethod]
        public void Loop_with_generated_name_and_varying_scope_is_fine()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    param rgs array

                    module mods 'mod.bicep' = [for rg in rgs: {
                      scope: resourceGroup(rg)
                    }]
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        }

        [TestMethod]
        public void Existing_resource_group_symbols_as_scopes()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    targetScope = 'subscription'

                    param names array

                    resource rgs 'Microsoft.Resources/resourceGroups@2022-09-01' existing = [for n in names: {
                      name: n
                    }]

                    resource rg 'Microsoft.Resources/resourceGroups@2022-09-01' existing = {
                      name: 'single'
                    }

                    module viaCollection 'mod.bicep' = [for (n, i) in names: {
                      name: 'viaCollection${n}'
                      scope: rgs[i]
                    }]

                    module viaSingle 'mod.bicep' = {
                      name: 'viaSingle'
                      scope: rg
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "viaCollection")).Should().DeepEqual(new JObject
            {
                ["copy"] = new JObject
                {
                    ["name"] = "viaCollection",
                    ["count"] = "[length(parameters('names'))]",
                },
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], format('viaCollection{0}', parameters('names')[copyIndex()]))]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, parameters('names')[copyIndex()])]",
                    },
                },
            });
            AssertScopeId(result, "viaSingle", "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, 'single')]");
        }

        [TestMethod]
        public void Existing_management_group_symbol_as_scope()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    targetScope = 'tenant'

                    resource mg 'Microsoft.Management/managementGroups@2023-04-01' existing = {
                      scope: tenant()
                      name: 'myMg'
                    }

                    module mod 'mg.bicep' = {
                      name: 'mod'
                      scope: mg
                    }
                    """),
                ("mg.bicep", "targetScope = 'managementGroup'\noutput o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertScopeId(result, "mod", "[tenantResourceId('Microsoft.Management/managementGroups', 'myMg')]");
        }

        [TestMethod]
        public void Module_extension_configs_are_emitted_under_properties()
        {
            var services = new ServiceBuilder()
                .WithFeatureOverrides(new(TestContext, DeploymentModulesEnabled: true, ModuleExtensionConfigsEnabled: true))
                .WithConfigurationPatch(c => c.WithExtensions("""
                    {
                      "az": "builtin:",
                      "kubernetes": "builtin:"
                    }
                    """))
                .WithNamespaceProvider(TestExtensionsNamespaceProvider.CreateWithDefaults());

            var result = CompilationHelper.Compile(
                services,
                ("main.bicep", """
                    module mod 'mod.bicep' = {
                      name: 'mod'
                      extensionConfigs: {
                        kubernetes: {
                          kubeConfig: 'cfg'
                          namespace: 'ns'
                        }
                      }
                    }
                    """),
                ("mod.bicep", """
                    extension kubernetes
                    output o string = 'x'
                    """));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "mod")).Should().DeepEqual(new JObject
            {
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], 'mod')]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[resourceGroup().id]",
                    },
                    ["extensionConfigs"] = new JObject
                    {
                        ["kubernetes"] = new JObject
                        {
                            ["kubeConfig"] = new JObject
                            {
                                ["value"] = "cfg",
                            },
                            ["namespace"] = new JObject
                            {
                                ["value"] = "ns",
                            },
                        },
                    },
                },
            });
        }

        [TestMethod]
        public void Local_target_scope_with_flag_on_emits_local_deploy_shape()
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(new(TestContext, DeploymentModulesEnabled: true, LocalDeployEnabled: true)),
                ("main.bicep", """
                    targetScope = 'local'

                    module mod 'mod.bicep' = {
                      name: 'mod'
                      scope: resourceGroup('00000000-0000-0000-0000-000000000000', 'rg')
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().HaveDiagnostics([
                ("BCP465", DiagnosticLevel.Warning, "Module \"mod\" will be deployed as a classic nested deployment because the \"deploymentModules\" experimental feature is not supported with local deploy."),
            ]);
            ModuleWithoutNestedTemplate(Res(result, "mod")).Should().DeepEqual(new JObject
            {
                ["import"] = "az0synthesized",
                ["type"] = "Microsoft.Resources/deployments",
                ["properties"] = new JObject
                {
                    ["subscriptionId"] = "00000000-0000-0000-0000-000000000000",
                    ["resourceGroup"] = "rg",
                    ["name"] = "mod",
                    ["sourceUri"] = InMemoryFileResolver.GetFileUri("/path/to/mod.bicep").AbsoluteUri,
                },
            });
        }

        [TestMethod]
        public void Local_target_scope_with_flag_off_does_not_warn()
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(new(TestContext, LocalDeployEnabled: true)),
                ("main.bicep", """
                    targetScope = 'local'

                    module mod 'mod.bicep' = {
                      name: 'mod'
                      scope: resourceGroup('00000000-0000-0000-0000-000000000000', 'rg')
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        }

        [TestMethod]
        public void Module_collection_references_compile()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module mods 'mod.bicep' = [for i in range(0, 2): {
                      name: 'mod${i}'
                    }]

                    module dependent 'mod.bicep' = {
                      name: 'dependent'
                      dependsOn: [
                        mods[0]
                      ]
                    }

                    output first string = mods[0].outputs.o
                    output all array = [for i in range(0, 2): mods[i].outputs.o]
                    output names array = [for i in range(0, 2): mods[i].name]
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "mods")).Should().DeepEqual(new JObject
            {
                ["copy"] = new JObject
                {
                    ["name"] = "mods",
                    ["count"] = "[length(range(0, 2))]",
                },
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], format('mod{0}', range(0, 2)[copyIndex()]))]",
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[resourceGroup().id]",
                    },
                },
            });
            Res(result, "dependent")["dependsOn"].Should().DeepEqual(new JArray("[format('mods[{0}]', 0)]"));
            result.Template!["outputs"]!["first"]!["value"].Should().DeepEqual("[reference(format('mods[{0}]', 0)).outputs.o.value]");
            result.Template!["outputs"]!["all"]!["copy"]!["input"].Should().DeepEqual("[reference(format('mods[{0}]', range(0, 2)[copyIndex()])).outputs.o.value]");
        }

        [TestMethod]
        public void Module_identity_passes_through()
        {
            var result = CompilationHelper.Compile(
                new ServiceBuilder().WithFeatureOverrides(new(TestContext, DeploymentModulesEnabled: true, ModuleExtensionConfigsEnabled: true)),
                ("main.bicep", """
                    module mod 'mod.bicep' = {
                      name: 'mod'
                      identity: {
                        type: 'UserAssigned'
                        userAssignedIdentities: {
                          id: {}
                        }
                      }
                    }
                    """),
                ("mod.bicep", "output o string = 'x'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ModuleWithoutNestedTemplate(Res(result, "mod")).Should().DeepEqual(new JObject
            {
                ["type"] = "Microsoft.Resources/deployments/modules",
                ["apiVersion"] = ApiVersion,
                ["name"] = "[format('{0}/{1}', split(deployment().name, '/')[0], 'mod')]",
                ["identity"] = new JObject
                {
                    ["type"] = "UserAssigned",
                    ["userAssignedIdentities"] = new JObject
                    {
                        ["id"] = new JObject(),
                    },
                },
                ["properties"] = new JObject
                {
                    ["resourceScope"] = new JObject
                    {
                        ["id"] = "[resourceGroup().id]",
                    },
                },
            });
            result.Template!["languageVersion"].Should().DeepEqual("2.2-experimental");
        }
    }
}
