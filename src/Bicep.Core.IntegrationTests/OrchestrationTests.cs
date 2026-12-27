// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Exceptions;
using Bicep.Core.Semantics;
using Bicep.Core.TypeSystem;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using Bicep.Core.Utils.Snapshots;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.IntegrationTests;

[TestClass]
public class OrchestrationTests : TestBase
{
    private static ServiceBuilder ServicesWithOrchestration => new ServiceBuilder()
        .WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true });

    [TestMethod]
    [DataRow("versoin", "version")]
    [DataRow("lables", "labels")]
    [DataRow("StagedRolluot", "StagedRollout")]
    public void Orchestration_suggests_known_names_without_closing_extensions(string typo, string expected)
    {
        var declaration = expected == "StagedRollout"
            ? $"rule rollout '{typo}' = {{}}"
            : $"component app './app.bicepparam' = {{ {typo}: 'x' }}";
        var result = CompilationHelper.Compile(ServicesWithOrchestration,
            ("app.bicepparam", "using none"),
            ("main.bicep", $$"""
                targetScope = 'orchestrator'
                component other './app.bicepparam' = { customMetadata: true }
                rule approval 'Approval' = {}
                rule extensionRule 'StagedRolloutV2' = { custom: true }
                {{declaration}}
                """));

        result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error).Should().ContainSingle()
            .Which.Message.Should().Contain(typo).And.Contain(expected);
    }

    [TestMethod]
    [DataRow("['secrets']")]
    [DataRow("[secrets, 'absent']")]
    [DataRow("'secrets'")]
    [DataRow("[{ name: 'secrets' }]")]
    public void Requires_rejects_non_component_references(string requires)
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("app.bicepparam", "using none"),
            ("main.bicep", $$"""
                targetScope = 'orchestrator'
                component secrets './app.bicepparam' = {}
                component app './app.bicepparam' = { requires: {{requires}} }
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP491" && d.Message.Contains("component reference"));
    }

    [TestMethod]
    public void Orchestration_declarations_bind_symbols_and_resolve_stack_param_files()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("app.bicep", "output value string = 'ok'"),
            ("app.bicepparam", "using './app.bicep'"),
            ("main.bicep", """
                targetScope = 'orchestrator'

                config settings = {
                  labels: { env: 'prod' }
                  values: { region: 'eastus' }
                }

                component global 'app.bicepparam' = {
                  labels: { tier: 'global' }
                  version: '1.0.0'
                }

                group regional = [for region in ['eastus', 'westus']: {
                  labels: { region: region }
                  component app 'app.bicepparam' = {
                    labels: { tier: 'app' }
                    requires: [global]
                  }
                }]

                component final 'app.bicepparam' = {
                  requires: [regional::app, regional[0]::app]
                }

                rule rollout 'stages' = {
                  stages: ['canary', 'prod']
                }
                """));

        var fileSymbol = result.Compilation.GetEntrypointSemanticModel().Root;
        fileSymbol.StackDeclarations.Select(s => s.Name).Should().Equal("global", "final");
        fileSymbol.GroupDeclarations.Select(g => g.Name).Should().Equal("regional");
        fileSymbol.AllStackDeclarations.Select(s => s.SymbolicName).Should().Equal("global", "final", "regional::app");
        fileSymbol.RuleDeclarations.Select(r => r.Name).Should().Equal("rollout");

        result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        result.Template.Should().NotBeNull();
    }

    [TestMethod]
    public void Groups_emit_nested_stacks_with_inherited_labels_and_qualified_dependencies()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("stack.bicep", "output value string = 'example'"),
            ("stack.bicepparam", "using './stack.bicep'"),
            ("main.bicep", """
                targetScope = 'orchestrator'
                group apps = {
                  labels: {
                    region: 'westus'
                    stamp: '0'
                  }
                  component backendApp 'stack.bicepparam' = {}
                  component frontendApp 'stack.bicepparam' = {
                    labels: { kind: 'frontend' }
                    requires: [backendApp]
                  }
                }
                component global './stack.bicepparam' = {
                  requires: [apps::frontendApp]
                }
                """));

        result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        var resources = result.Template!["resources"]!;
        resources["apps::backendApp"]!["type"]!.Value<string>().Should().Be("OrchestrationStack");
        resources["apps::backendApp"]!["properties"]!["template"]!.Value<string>().Should().Contain("outputs");
        resources["apps::backendApp"]!["properties"]!["parameters"]!.Value<string>().Should().Contain("deploymentParameters");
        resources["apps::backendApp"]!["properties"]!["body"]!["labels"]!["region"]!.Value<string>().Should().Be("westus");
        resources["apps::frontendApp"]!["dependsOn"]!.Values<string>().Should().Equal("apps::backendApp");
        resources["global"]!["dependsOn"]!.Values<string>().Should().Equal("apps::frontendApp");
        resources["apps::frontendApp"]!["properties"]!["body"]!["labels"]!.Value<string>().Should().Contain("union(");
        resources["apps::frontendApp"]!["properties"]!["__bicepGroupLabels"]!["region"]!.Value<string>().Should().Be("westus");
        resources["apps::frontendApp"]!["properties"]!["__bicepStackLabels"]!["kind"]!.Value<string>().Should().Be("frontend");
    }

    [TestMethod]
    public void Looping_group_combines_conditions_and_emits_instance_sibling_dependencies()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("stack.bicep", ""),
            ("stack.bicepparam", "using './stack.bicep'"),
            ("main.bicep", """
                targetScope = 'orchestrator'
                param deployGroup bool = true
                param deployFrontend bool = true

                group apps = [for region in ['westus', 'eastus']: if (deployGroup) {
                  @description('Backend stack')
                  component backend './stack.bicepparam' = {}
                  @sys.description('Frontend stack')
                  component frontend './stack.bicepparam' = if (deployFrontend) {
                    requires: [backend]
                  }
                }]
                """));

        result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        var resources = result.Template!["resources"]!;
        resources["apps::backend"]!["metadata"]!["description"]!.Value<string>().Should().Be("Backend stack");
        resources["apps::frontend"]!["metadata"]!["description"]!.Value<string>().Should().Be("Frontend stack");
        resources["apps::frontend"]!["condition"]!.Value<string>().Should().Contain("and(");
        resources["apps::frontend"]!["dependsOn"]!.Values<string>().Should().ContainSingle()
            .Which.Should().Contain("copyIndex()");
    }

    private static (string, string)[] RegionalFiles => [
            ("stack.bicep", """
                param environment string
                param location string
                """),
            ("stack.bicepparam", """
                using './stack.bicep'
                var cfg = config<{ environment: string, location: string }>()
                param environment = cfg.environment
                param location = cfg.location
                """),
            ("parameters.bicepparam", """
                using './main.bicep'
                param regions = ['westus', 'eastus']

                config global = {
                  labels: {}
                  values: { environment: 'production' }
                }
                config regional = [for region in regions: {
                  labels: { region: region }
                  values: { location: region }
                }]
                """),
            ("main.bicep", """
                targetScope = 'orchestrator'
                param regions array
                param isDogfood bool = false
                group apps = [for region in regions: {
                  labels: { region: region }
                  component backend './stack.bicepparam' = {}
                }]
                rule changeApproval 'Approval' = if (!isDogfood) {
                  provider: 'SafeFly'
                  selector: (x) => x.labels.region == 'westus'
                }
                """),
    ];

    [TestMethod]
    public void Configurations_and_conditional_rules_compile_cleanly()
    {
        var parameters = CompilationHelper.CompileParams(ServicesWithOrchestration, RegionalFiles);
        parameters.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        var emitted = OrchestrationEmitter.Emit(parameters.Compilation);
        emitted.Rules.Values<string>("name").Should().Equal("changeApproval");
        var layers = OrchestrationConfigResolver.ParseLayersFromParametersJson(emitted.Parameters);
        layers.Should().HaveCount(3);
        layers[0].Values.Value<string>("environment").Should().Be("production");
        layers.Skip(1).Select(layer => layer.Labels["region"]).Should().Equal("westus", "eastus");
        layers.Skip(1).Select(layer => layer.Values.Value<string>("location")).Should().Equal("westus", "eastus");
    }

    [TestMethod]
    public async Task Orchestration_snapshot_expands_stacks_with_optional_symbolic_names()
    {
        var result = CompilationHelper.Compile(ServicesWithOrchestration, RegionalFiles);
        result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        var parameters = CompilationHelper.CompileParams(ServicesWithOrchestration, RegionalFiles);
        parameters.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        var parametersJson = parameters.Parameters!.ToString();

        var withSymbolicNames = await SnapshotHelper.GetSnapshot(
            ResourceScope.Orchestrator,
            result.Template!.ToString(),
            parametersJson,
            null, null, null, null, null, null,
            [],
            includeSymbolicNames: true,
            CancellationToken.None);

        withSymbolicNames.Diagnostics.Should().BeEmpty();
        withSymbolicNames.PredictedResources.Should().HaveCount(2);
        withSymbolicNames.PredictedResources.Select(r => r.GetProperty("symbolicName").GetString())
            .Should().Equal("apps::backend[0]", "apps::backend[1]");
        var resolvedLabels = withSymbolicNames.PredictedResources
            .Select(r => r.GetProperty("properties").GetProperty("body").GetProperty("labels"))
            .ToArray();
        resolvedLabels.Select(l => l.GetProperty("region").GetString()).Should().Equal("westus", "eastus");
        var layers = OrchestrationConfigResolver.ParseLayersFromParametersJson(parametersJson);
        foreach (var labels in resolvedLabels)
        {
            var target = OrchestrationConfigResolver.ParseLabels(JObject.Parse(labels.GetRawText()));
            var config = OrchestrationConfigResolver.Resolve(layers, "", target, "backend");
            config.Value<string>("environment").Should().Be("production");
            config.Value<string>("location").Should().Be(target["region"]);
        }

        var withoutSymbolicNames = await SnapshotHelper.GetSnapshot(
            ResourceScope.Orchestrator,
            result.Template.ToString(),
            parametersJson,
            null, null, null, null, null, null,
            [],
            CancellationToken.None);

        withoutSymbolicNames.PredictedResources.Should().HaveCount(2);
        withoutSymbolicNames.PredictedResources.Should().AllSatisfy(r => r.TryGetProperty("symbolicName", out _).Should().BeFalse());
    }

    [TestMethod]
    public async Task Orchestration_snapshot_rejects_dynamic_group_stack_label_conflicts()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("stack.bicep", ""),
            ("stack.bicepparam", "using './stack.bicep'"),
            ("main.bicep", """
                targetScope = 'orchestrator'
                param stackLabels object = { REGION: 'override' }

                group apps = {
                  labels: { region: 'westus' }
                  component backend './stack.bicepparam' = {
                    labels: stackLabels
                  }
                }
                """));

        result.ExcludingLinterDiagnostics().Should().NotHaveAnyDiagnostics();
        const string emptyParams = """{"$schema":"https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#","contentVersion":"1.0.0.0","parameters":{}}""";

        var act = () => SnapshotHelper.GetSnapshot(
            ResourceScope.Orchestrator,
            result.Template!.ToString(),
            emptyParams,
            null, null, null, null, null, null,
            [],
            includeSymbolicNames: true,
            CancellationToken.None);

        await act.Should().ThrowAsync<BicepException>().WithMessage("*defined on both the group and component*");
    }

    [TestMethod]
    public void Nested_stack_loop_inside_group_loop_is_rejected()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("app.bicepparam", "using none"),
            ("main.bicep", """
                targetScope = 'orchestrator'

                group regional = [for region in ['eastus', 'westus']: {
                  component app 'app.bicepparam' = [for i in range(0, 2): {
                    labels: { region: region }
                  }]
                }]
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP481");
    }

    [TestMethod]
    public void Stack_must_reference_valid_bicepparam_file()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("other.bicep", "param p string = 'a'"),
            ("broken.bicepparam", "using './missing.bicep'"),
            ("main.bicep", """
                targetScope = 'orchestrator'

                component missing 'missing.bicepparam' = {}
                component wrongType 'other.bicep' = {}
                component broken 'broken.bicepparam' = {}
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP091");
        result.Diagnostics.Should().Contain(d => d.Code == "BCP104");
    }

    [TestMethod]
    public void Group_and_grouped_stack_binding_and_usage_rules_are_enforced()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("app.bicepparam", "using none"),
            ("main.bicep", """
                targetScope = 'orchestrator'

                group apps = {
                  component app 'app.bicepparam' = {}
                  component other 'app.bicepparam' = {
                    extra: app
                  }
                }

                component badMissing 'app.bicepparam' = {
                  requires: [apps::doesNotExist]
                }

                component badGroupValue 'app.bicepparam' = {
                  requires: [apps]
                }

                component badGroupedRef 'app.bicepparam' = {
                  extra: apps::app
                }
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP475" && d.Message.Contains("doesNotExist"));
        result.Diagnostics.Should().Contain(d => d.Code == "BCP477");
        result.Diagnostics.Count(d => d.Code == "BCP478").Should().Be(2);
    }

    [TestMethod]
    public void Group_label_conflicts_casing_and_interpolated_properties_are_validated()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("app.bicepparam", "using none"),
            ("main.bicep", """
                targetScope = 'orchestrator'

                param key string = 'k'

                group apps = {
                  labels: {
                    env: 'prod'
                  }
                  component app 'app.bicepparam' = {
                    '${key}': 'v'
                    labels: {
                      env: 'dev'
                      tier: 'a'
                      TIER: 'b'
                    }
                  }
                }
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP476" && d.Message.Contains("\"env\""));
        result.Diagnostics.Should().Contain(d => d.Code == "BCP479" && d.Message.Contains("\"TIER\""));
        result.Diagnostics.Should().Contain(d => d.Code == "BCP480");
    }

    [TestMethod]
    [DataRow("labels: { kind: 'web' }, values: { settings: { port: 'wrong' } }", "port")]
    [DataRow("labels: { kind: 'web' }, values: { settings: { porrt: 42 } }", "port")]
    [DataRow("labels: { kind: 'web' }, values: { settings: { port: 42 }, metadata: true }", null)]
    [DataRow("labels: {}, values: { settings: { port: 'allowed' } }", null)]
    [DataRow("namespace: 'other', values: { settings: { port: false } }", null)]
    [DataRow("labels: { kind: 'db' }, values: { settings: { port: 42 } }", "port")]
    public void Inferred_config_checks_only_supplied_values_for_matching_consumers(string layer, string? expected)
    {
        var result = CompilationHelper.CompileParams(ServicesWithOrchestration,
            ("web.bicepparam", "using none\nvar cfg = config<{ settings: { port: int, name: string } }>()"),
            ("db.bicepparam", "using none\nvar cfg = config<{ settings: { port: string } }>()"),
            ("main.bicep", """
                targetScope = 'orchestrator'
                component web './web.bicepparam' = { labels: { kind: 'web' } }
                component db './db.bicepparam' = { labels: { kind: 'db' } }
                """),
            ("parameters.bicepparam", $"using './main.bicep'\nconfig base = {{ {layer} }}"));

        var diagnostics = result.ExcludingLinterDiagnostics().Diagnostics;
        if (expected is null)
        {
            diagnostics.Should().BeEmpty();
        }
        else
        {
            diagnostics.Should().ContainSingle().Which.Level.Should().Be(DiagnosticLevel.Warning);
            diagnostics.Single().Message.Should().Contain(expected).And.NotContain("wrong");
        }
    }

    [TestMethod]
    [DataRow("config base = { values: { ports: [1, 'wrong'] } }", "ports[1]")]
    [DataRow("config base = { values: { tier: 'wrong' } }", "tier")]
    [DataRow("config base = [{ values: { tier: 7 } }]", "tier")]
    [DataRow("config base = [for i in range(0, 1): { values: { tier: 7 } }]", "tier")]
    [DataRow("config base = map([1], i => { values: { tier: 7 } })", "tier")]
    [DataRow("config base = { values: { tier: 'blue', ports: [1, 2] } }", null)]
    public void Inferred_config_checks_literal_choices_and_array_elements(string source, string? expected)
    {
        var result = CompilationHelper.CompileParams(ServicesWithOrchestration,
            ("web.bicepparam", "using none\nvar cfg = config<{ ports: int[], tier: 'blue' | 'green' }>()"),
            ("main.bicep", "targetScope = 'orchestrator'\ncomponent web './web.bicepparam' = {}"),
            ("parameters.bicepparam", $"using './main.bicep'\n{source}"));
        var diagnostics = result.ExcludingLinterDiagnostics().Diagnostics;
        if (expected is null)
        {
            diagnostics.Should().BeEmpty();
        }
        else
        {
            diagnostics.Should().ContainSingle().Which.Level.Should().Be(DiagnosticLevel.Warning);
            diagnostics.Single().Message.Should().Contain(expected).And.NotContain("wrong");
        }
    }

    [TestMethod]
    public void Configuration_body_is_type_checked_for_single_and_array_forms()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("main.bicep", """
                targetScope = 'orchestrator'

                config validSingle = {
                  labels: { env: 'prod' }
                  values: { count: 1 }
                }

                config validArray = [
                  {
                    labels: { env: 'dev' }
                    values: { count: 2 }
                  }
                ]

                config missingValues = {
                  labels: { env: 'prod' }
                }

                config badLabelType = {
                  labels: { env: 123 }
                  values: {}
                }
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP035" && d.Message.Contains("\"values\""));
        result.Diagnostics.Should().Contain(d => d.Code == "BCP036" && d.Message.Contains("string"));
    }

    [TestMethod]
    public void Orchestration_declarations_detect_cycles()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("app.bicepparam", "using none"),
            ("main.bicep", """
                targetScope = 'orchestrator'

                component a 'app.bicepparam' = {
                  requires: [b]
                }

                component b 'app.bicepparam' = {
                  requires: [a]
                }
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP080");
    }
}
