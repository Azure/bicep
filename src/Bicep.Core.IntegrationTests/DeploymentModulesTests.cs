// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.IntegrationTests.Extensibility;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.FileSystem;
using Bicep.Core.UnitTests.Utils;
using Bicep.Testing;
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

        private static string EmptyExperimentalModuleTemplate(string schema, string templateHash) => $$"""
        {
            "$schema": "{{schema}}",
            "languageVersion": "2.1-experimental",
            "contentVersion": "1.0.0.0",
            "metadata": {
                "_EXPERIMENTAL_WARNING": "This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.",
                "_EXPERIMENTAL_FEATURES_ENABLED": [
                    "Enable deployment modules"
                ],
                "_generator": {
                    "name": "bicep",
                    "version": "dev",
                    "templateHash": "{{templateHash}}"
                }
            },
            "resources": {}
        }
        """;

        private static readonly string ModuleTemplate = EmptyExperimentalModuleTemplate(
            "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
            "8418848600655275153");

        private static readonly string SubscriptionModuleTemplate = EmptyExperimentalModuleTemplate(
            "https://schema.management.azure.com/schemas/2018-05-01/subscriptionDeploymentTemplate.json#",
            "5786093753415689626");

        private static readonly string ManagementGroupModuleTemplate = EmptyExperimentalModuleTemplate(
            "https://schema.management.azure.com/schemas/2019-08-01/managementGroupDeploymentTemplate.json#",
            "6840867445751007060");

        private static readonly string TenantModuleTemplate = EmptyExperimentalModuleTemplate(
            "https://schema.management.azure.com/schemas/2019-08-01/tenantDeploymentTemplate.json#",
            "7901665997027141437");

        private ServiceBuilder ServicesOn => new ServiceBuilder().WithFeatureOverrides(new(TestContext, DeploymentModulesEnabled: true));

        private static JToken ResoureToken(CompilationHelper.CompilationResult result, string symbol)
            => result.Template!.SelectToken($"$.resources.{symbol}")!;

        private static JToken ArtifactsToken(CompilationHelper.CompilationResult result)
            => result.Template!["artifacts"]!;

        private static void AssertDeploymentModule(
            CompilationHelper.CompilationResult result,
            string symbol,
            string expectedScopeId,
            string expectedArtifactId = "0",
            string? expectedName = null)
        {
            ResoureToken(result, symbol).ToString().Should().DeepEqualJson($$"""
            {
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], '{{expectedName ?? symbol}}')]",
                "properties": {
                    "resourceScope": {
                        "id": "{{expectedScopeId}}"
                    },
                    "templateLink": {
                        "artifactId": "{{expectedArtifactId}}"
                    }
                }
            }
            """);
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
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            result.Template!.SelectToken("$.resources[0]")!.ToString().Should().DeepEqualJson("""
            {
                "type": "Microsoft.Resources/deployments",
                "apiVersion": "2025-04-01",
                "name": "mod",
                "properties": {
                    "expressionEvaluationOptions": {
                        "scope": "inner"
                    },
                    "mode": "Incremental",
                    "template": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "contentVersion": "1.0.0.0",
                        "metadata": {
                            "_generator": {
                                "name": "bicep",
                                "version": "dev",
                                "templateHash": "12740863314443779634"
                            }
                        },
                        "resources": []
                    }
                }
            }
            """);
            result.Template!.SelectToken("$.artifacts").Should().BeNull();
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
            result.Template!["resources"]!["mod"]!.ToString().Should().DeepEqualJson($$"""
            {
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'myMod')]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "parameters": {
                        "p": {
                            "value": "v"
                        }
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson("""
            {
                "0": {
                    "value": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "languageVersion": "2.1-experimental",
                        "contentVersion": "1.0.0.0",
                        "metadata": {
                            "_EXPERIMENTAL_WARNING": "This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.",
                            "_EXPERIMENTAL_FEATURES_ENABLED": [
                                "Enable deployment modules"
                            ],
                            "_generator": {
                                "name": "bicep",
                                "version": "dev",
                                "templateHash": "1227629127770919928"
                            }
                        },
                        "parameters": {
                            "p": {
                                "type": "string",
                                "defaultValue": "x"
                            }
                        },
                        "resources": {},
                        "outputs": {
                            "o": {
                                "type": "string",
                                "value": "[parameters('p')]"
                            }
                        }
                    }
                }
            }
            """);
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
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "mod").ToString().Should().DeepEqualJson($$"""
            {
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], format('mod-{0}', uniqueString('mod', deployment().name)))]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ModuleTemplate}}
                }
            }
            """);
        }

        [TestMethod]
        public void Modules_with_for_loops()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    param names array

                    module a 'mod.bicep' = [for n in names: {
                      name: 'a${n}'
                    }]
                    """),
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "a").ToString().Should().DeepEqualJson($$"""
            {
                "copy": {
                    "name": "a",
                    "count": "[length(parameters('names'))]"
                },
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], format('a{0}', parameters('names')[copyIndex()]))]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ModuleTemplate}}
                }
            }
            """);
        }

        [TestMethod]
        public void Resource_group_scope_parent_scopes()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module implicitRg 'rg.bicep' = {
                      name: 'implicitRg'
                    }

                    module explicitRg 'rg.bicep' = {
                      name: 'explicitRg'
                      scope: resourceGroup('xyz')
                    }

                    module rgWithSub 'rg.bicep' = {
                      name: 'rgMod'
                      scope: resourceGroup('subId', 'rg')
                    }
                    """),
                ("rg.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertDeploymentModule(result, "implicitRg", "[resourceGroup().id]", expectedArtifactId: "0");
            AssertDeploymentModule(result, "explicitRg", "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, 'xyz')]", expectedArtifactId: "0");
            AssertDeploymentModule(result, "rgWithSub", "[format('/subscriptions/{0}/resourceGroups/{1}', 'subId', 'rg')]", expectedArtifactId: "0", expectedName: "rgMod");
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ModuleTemplate}}
                }
            }
            """);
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

                    module tenantMod 'tenant.bicep' = {
                      name: 'tenantMod'
                      scope: tenant()
                    }
                    """),
                ("mod.bicep", ""),
                ("sub.bicep", "targetScope = 'subscription'"),
                ("tenant.bicep", "targetScope = 'tenant'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertDeploymentModule(result, "implicitSub", "[subscription().id]", expectedArtifactId: "0");
            AssertDeploymentModule(result, "explicitSub", "[format('/subscriptions/{0}', 'xyz')]", expectedArtifactId: "0");
            AssertDeploymentModule(result, "tenantMod", "/", expectedArtifactId: "1");
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{SubscriptionModuleTemplate}}
                },
                "1": {
                    "value": {{TenantModuleTemplate}}
                }
            }
            """);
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
                ("mg.bicep", "targetScope = 'managementGroup'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertDeploymentModule(result, "implicitMg", "[managementGroup().id]", expectedArtifactId: "0");
            AssertDeploymentModule(result, "explicitMg", "[tenantResourceId('Microsoft.Management/managementGroups', 'mg')]", expectedArtifactId: "0");
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ManagementGroupModuleTemplate}}
                }
            }
            """);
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
                ("mg.bicep", "targetScope = 'managementGroup'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertDeploymentModule(result, "mg", "[tenantResourceId('Microsoft.Management/managementGroups', 'mg')]", expectedArtifactId: "0");
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ManagementGroupModuleTemplate}}
                }
            }
            """);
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
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "mod").ToString().Should().DeepEqualJson($$"""
            {
                "condition": "[parameters('deploy')]",
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'mod')]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ModuleTemplate}}
                }
            }
            """);
            ResoureToken(result, "sa")["dependsOn"].Should().DeepEqual(new JArray("mod"));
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
                ("inner.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "outer").ToString().Should().DeepEqualJson($$"""
            {
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'outer')]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "templateLink": {
                        "artifactId": "1"
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ModuleTemplate}}
                },
                "1": {
                    "value": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "languageVersion": "2.1-experimental",
                        "contentVersion": "1.0.0.0",
                        "metadata": {
                            "_EXPERIMENTAL_WARNING": "This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.",
                            "_EXPERIMENTAL_FEATURES_ENABLED": [
                                "Enable deployment modules"
                            ],
                            "_generator": {
                                "name": "bicep",
                                "version": "dev",
                                "templateHash": "9136244161187583909"
                            }
                        },
                        "resources": {
                            "inner": {
                                "type": "Microsoft.Resources/deployments/modules",
                                "apiVersion": "{{ApiVersion}}",
                                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'inner')]",
                                "properties": {
                                    "resourceScope": {
                                        "id": "[resourceGroup().id]"
                                    },
                                    "templateLink": {
                                        "artifactId": "0"
                                    }
                                }
                            }
                        }
                    }
                }
            }
            """);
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
                ("mod.bicep", ""));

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
                ("mod.bicep", ""));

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
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Diagnostics.Should().HaveDiagnostics([
                ("BCP179", DiagnosticLevel.Warning, "Unique resource or deployment name is required when looping. The loop item variable \"rg\" must be referenced in at least one of the value expressions of the following properties: \"name\"")
            ]);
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
                ("mod.bicep", ""));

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
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "viaCollection").ToString().Should().DeepEqualJson($$"""
            {
                "copy": {
                    "name": "viaCollection",
                    "count": "[length(parameters('names'))]"
                },
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], format('viaCollection{0}', parameters('names')[copyIndex()]))]",
                "properties": {
                    "resourceScope": {
                        "id": "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, parameters('names')[copyIndex()])]"
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            AssertDeploymentModule(result, "viaSingle", "[format('/subscriptions/{0}/resourceGroups/{1}', subscription().subscriptionId, 'single')]", expectedArtifactId: "0");
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ModuleTemplate}}
                }
            }
            """);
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
                ("mg.bicep", "targetScope = 'managementGroup'"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            AssertDeploymentModule(result, "mod", "[tenantResourceId('Microsoft.Management/managementGroups', 'myMg')]", expectedArtifactId: "0");
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ManagementGroupModuleTemplate}}
                }
            }
            """);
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
                ("mod.bicep", "extension kubernetes"));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "mod").ToString().Should().DeepEqualJson($$"""
            {
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'mod')]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "extensionConfigs": {
                        "kubernetes": {
                            "kubeConfig": {
                                "value": "cfg"
                            },
                            "namespace": {
                                "value": "ns"
                            }
                        }
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson("""
            {
                "0": {
                    "value": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "languageVersion": "2.2-experimental",
                        "contentVersion": "1.0.0.0",
                        "metadata": {
                            "_EXPERIMENTAL_WARNING": "This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.",
                            "_EXPERIMENTAL_FEATURES_ENABLED": [
                                "Enable defining extension configs for modules",
                                "Enable deployment modules"
                            ],
                            "_generator": {
                                "name": "bicep",
                                "version": "dev",
                                "templateHash": "13471815024031673224"
                            }
                        },
                        "extensions": {
                            "kubernetes": {
                                "name": "Kubernetes",
                                "version": "1.0.0"
                            }
                        },
                        "resources": {}
                    }
                }
            }
            """);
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
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().HaveDiagnostics([
                ("BCP465", DiagnosticLevel.Warning, "Module \"mod\" will be deployed as a classic nested deployment because the \"deploymentModules\" experimental feature is not supported with local deploy."),
            ]);
            result.Template!.SelectToken("$.artifacts").Should().BeNull();
            ResoureToken(result, "mod").ToString().Should().DeepEqualJson($$"""
            {
                "import": "az0synthesized",
                "type": "Microsoft.Resources/deployments",
                "properties": {
                    "subscriptionId": "00000000-0000-0000-0000-000000000000",
                    "resourceGroup": "rg",
                    "name": "mod",
                    "template": {
                        "$schema": "['https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#']",
                        "languageVersion": "['2.1-experimental']",
                        "contentVersion": "['1.0.0.0']",
                        "metadata": {
                            "_EXPERIMENTAL_WARNING": "['This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.']",
                            "_EXPERIMENTAL_FEATURES_ENABLED": [
                                "['Enable local deploy']",
                                "['Enable deployment modules']"
                            ],
                            "_generator": {
                                "name": "['bicep']",
                                "version": "['dev']",
                                "templateHash": "['10616969039746082347']"
                            }
                        },
                        "resources": {}
                    },
                    "sourceUri": "{{InMemoryFileResolver.GetFileUri("/path/to/mod.bicep").AbsoluteUri}}"
                }
            }
            """);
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
                ("mod.bicep", ""));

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
            ResoureToken(result, "mods").ToString().Should().DeepEqualJson($$"""
            {
                "copy": {
                    "name": "mods",
                    "count": "[length(range(0, 2))]"
                },
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], format('mod{0}', range(0, 2)[copyIndex()]))]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            ResoureToken(result, "dependent")["properties"]!["templateLink"]!.ToString().Should().DeepEqualJson("""
            {
                "artifactId": "0"
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson("""
            {
                "0": {
                    "value": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "languageVersion": "2.1-experimental",
                        "contentVersion": "1.0.0.0",
                        "metadata": {
                            "_EXPERIMENTAL_WARNING": "This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.",
                            "_EXPERIMENTAL_FEATURES_ENABLED": [
                                "Enable deployment modules"
                            ],
                            "_generator": {
                                "name": "bicep",
                                "version": "dev",
                                "templateHash": "13683914582197839737"
                            }
                        },
                        "resources": {},
                        "outputs": {
                            "o": {
                                "type": "string",
                                "value": "x"
                            }
                        }
                    }
                }
            }
            """);
            ResoureToken(result, "dependent")["dependsOn"].Should().DeepEqual(new JArray("[format('mods[{0}]', 0)]"));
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
                ("mod.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "mod").ToString().Should().DeepEqualJson($$"""
            {
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'mod')]",
                "identity": {
                    "type": "UserAssigned",
                    "userAssignedIdentities": {
                        "id": {}
                    }
                },
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "templateLink": {
                        "artifactId": "0"
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson("""
            {
                "0": {
                    "value": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "languageVersion": "2.2-experimental",
                        "contentVersion": "1.0.0.0",
                        "metadata": {
                            "_EXPERIMENTAL_WARNING": "This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.",
                            "_EXPERIMENTAL_FEATURES_ENABLED": [
                                "Enable defining extension configs for modules",
                                "Enable deployment modules"
                            ],
                            "_generator": {
                                "name": "bicep",
                                "version": "dev",
                                "templateHash": "707709080078528703"
                            }
                        },
                        "resources": {}
                    }
                }
            }
            """);
        }

        [TestMethod]
        public void Identical_modules_across_levels_deduplicate_into_single_artifact_store()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module directLeaf 'inner.bicep' = {
                      name: 'directLeaf'
                    }

                    module outer1 'outer.bicep' = {
                      name: 'outer1'
                    }

                    module outer2 'outer.bicep' = {
                      name: 'outer2'
                    }
                    """),
                ("outer.bicep", """
                    module inner 'inner.bicep' = {
                      name: 'inner'
                    }
                    """),
                ("inner.bicep", ""));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            result.Template!["resources"]!.ToString().Should().DeepEqualJson($$"""
            {
                "directLeaf": {
                    "type": "Microsoft.Resources/deployments/modules",
                    "apiVersion": "{{ApiVersion}}",
                    "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'directLeaf')]",
                    "properties": {
                        "resourceScope": {
                            "id": "[resourceGroup().id]"
                        },
                        "templateLink": {
                            "artifactId": "0"
                        }
                    }
                },
                "outer1": {
                    "type": "Microsoft.Resources/deployments/modules",
                    "apiVersion": "{{ApiVersion}}",
                    "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'outer1')]",
                    "properties": {
                        "resourceScope": {
                            "id": "[resourceGroup().id]"
                        },
                        "templateLink": {
                            "artifactId": "1"
                        }
                    }
                },
                "outer2": {
                    "type": "Microsoft.Resources/deployments/modules",
                    "apiVersion": "{{ApiVersion}}",
                    "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'outer2')]",
                    "properties": {
                        "resourceScope": {
                            "id": "[resourceGroup().id]"
                        },
                        "templateLink": {
                            "artifactId": "1"
                        }
                    }
                }
            }
            """);
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{ModuleTemplate}}
                },
                "1": {
                    "value": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "languageVersion": "2.1-experimental",
                        "contentVersion": "1.0.0.0",
                        "metadata": {
                            "_EXPERIMENTAL_WARNING": "This template uses ARM features that are experimental. Experimental features should be enabled for testing purposes only, as there are no guarantees about the quality or stability of these features. Do not enable these settings for any production usage, or your production environment may be subject to breaking.",
                            "_EXPERIMENTAL_FEATURES_ENABLED": [
                                "Enable deployment modules"
                            ],
                            "_generator": {
                                "name": "bicep",
                                "version": "dev",
                                "templateHash": "9136244161187583909"
                            }
                        },
                        "resources": {
                            "inner": {
                                "type": "Microsoft.Resources/deployments/modules",
                                "apiVersion": "{{ApiVersion}}",
                                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'inner')]",
                                "properties": {
                                    "resourceScope": {
                                        "id": "[resourceGroup().id]"
                                    },
                                    "templateLink": {
                                        "artifactId": "0"
                                    }
                                }
                            }
                        }
                    }
                }
            }
            """);
        }

        [TestMethod]
        public void Arm_json_module_is_stored_in_artifacts()
        {
            const string armModuleJson = """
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
                    "bar": {
                        "type": "string",
                        "value": "[parameters('foo')]"
                    }
                }
            }
            """;

            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    module jsonMod1 'mod.json' = {
                      name: 'jsonMod1'
                      params: { foo: 'a' }
                    }

                    module jsonMod2 'mod.json' = {
                      name: 'jsonMod2'
                      params: { foo: 'b' }
                    }
                    """),
                ("mod.json", armModuleJson));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            ResoureToken(result, "jsonMod1")["properties"]!["templateLink"]!.ToString().Should().DeepEqualJson("""{ "artifactId": "0" }""");
            ResoureToken(result, "jsonMod2")["properties"]!["templateLink"]!.ToString().Should().DeepEqualJson("""{ "artifactId": "0" }""");
            ArtifactsToken(result).ToString().Should().DeepEqualJson($$"""
            {
                "0": {
                    "value": {{armModuleJson}}
                }
            }
            """);
        }

        [TestMethod]
        public async Task Template_spec_module_keeps_templateLink_id_and_omits_artifacts()
        {
            const string templateSpecId = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test-rg/providers/Microsoft.Resources/templateSpecs/test-ts/versions/v1";
            const string templateSpecJson = $$"""
            {
                "id": "{{templateSpecId}}",
                "properties": {
                    "mainTemplate": {
                        "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                        "contentVersion": "1.0.0.0",
                        "resources": []
                    }
                }
            }
            """;

            var artifactManager = new TestExternalArtifactManager();
            artifactManager.UpsertTemplateSpec(templateSpecId, templateSpecJson);

            var compiler = TestCompiler.ForMockFileSystemCompilation()
                .ConfigureServices(services => services.AddExternalArtifactManager(artifactManager));

            var result = await compiler.Compile(
                ("bicepconfig.json", """
                    {
                      "experimentalFeaturesEnabled": {
                        "deploymentModules": true
                      }
                    }
                    """),
                ("main.bicep", """
                    module tsMod 'ts:00000000-0000-0000-0000-000000000000/test-rg/test-ts:v1' = {
                      name: 'tsMod'
                    }
                    """));

            result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error).Should().BeEmpty();
            using var stringWriter = new StringWriter { NewLine = "\n" };
            new TemplateEmitter(result.Compilation.GetEntrypointSemanticModel()).Emit(stringWriter).Status.Should().Be(EmitStatus.Succeeded);
            var template = JToken.Parse(stringWriter.ToString());
            template.SelectToken("$.artifacts").Should().BeNull();
            template.SelectToken("$.resources.tsMod")!.ToString().Should().DeepEqualJson($$"""
            {
                "type": "Microsoft.Resources/deployments/modules",
                "apiVersion": "{{ApiVersion}}",
                "name": "[format('{0}/{1}', split(deployment().name, '/')[0], 'tsMod')]",
                "properties": {
                    "resourceScope": {
                        "id": "[resourceGroup().id]"
                    },
                    "templateLink": {
                        "id": "{{templateSpecId}}"
                    }
                }
            }
            """);
        }

        [TestMethod]
        public void Template_without_modules_omits_artifacts()
        {
            var result = CompilationHelper.Compile(
                ServicesOn,
                ("main.bicep", """
                    output x int = 1
                    """));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            result.Template!.SelectToken("$.artifacts").Should().BeNull();
        }

        [TestMethod]
        public void Source_map_maps_nested_modules_to_artifacts_entries()
        {
            var services = new ServiceBuilder()
                .WithFeatureOverrides(new(TestContext, DeploymentModulesEnabled: true, SourceMappingEnabled: true));

            var result = CompilationHelper.Compile(
                services,
                ("main.bicep", """
                    module outer 'outer.bicep' = {
                      name: 'outer'
                    }
                    """),
                ("outer.bicep", """
                    module inner 'inner.bicep' = {
                      name: 'inner'
                      params: {
                        val: 'hello'
                      }
                    }
                    """),
                ("inner.bicep", """
                    param val string
                    output echoed string = val
                    """));

            result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
            using var stringWriter = new StringWriter();
            var emitResult = new TemplateEmitter(result.Compilation.GetEntrypointSemanticModel()).Emit(stringWriter);
            emitResult.Status.Should().Be(EmitStatus.Succeeded);
            emitResult.SourceMap.Should().NotBeNull();

            var jsonLines = stringWriter.ToString().Split(Environment.NewLine, StringSplitOptions.None);
            var artifactsLine = Array.FindIndex(jsonLines, l => l.Contains("\"artifacts\":"));
            artifactsLine.Should().BeGreaterThan(0);

            var innerEntry = emitResult.SourceMap!.Entries.Single(e => e.FilePath == "inner.bicep");
            var outerEntry = emitResult.SourceMap!.Entries.Single(e => e.FilePath == "outer.bicep");

            // All mapped target lines for nested modules should point into the top-level "artifacts" section
            // and match the actual emitted JSON properties for each nested module.
            innerEntry.SourceMap.Should().OnlyContain(m => m.TargetLine > artifactsLine);
            outerEntry.SourceMap.Should().OnlyContain(m => m.TargetLine > artifactsLine);
            innerEntry.SourceMap.Where(m => m.SourceLine == 1).Select(m => jsonLines[m.TargetLine]).Should().Contain(l => l.Contains("\"echoed\"") || l.Contains("[parameters('val')]"));
            outerEntry.SourceMap.Where(m => m.SourceLine == 3).Select(m => jsonLines[m.TargetLine]).Should().Contain(l => l.Contains("\"hello\""));
        }
    }
}
