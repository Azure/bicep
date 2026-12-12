// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.IntegrationTests;

[TestClass]
public class OrchestrationTests : TestBase
{
    private static ServiceBuilder ServicesWithOrchestration => new ServiceBuilder()
        .WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true });

    [TestMethod]
    public void Orchestration_declarations_bind_symbols_and_resolve_stack_param_files()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("app.bicepparam", "using none"),
            ("main.bicep", """
                targetScope = 'orchestrator'

                configuration settings = {
                  labels: { env: 'prod' }
                  values: { region: 'eastus' }
                }

                stack global 'app.bicepparam' = {
                  labels: { tier: 'global' }
                  version: '1.0.0'
                }

                group regional = [for region in ['eastus', 'westus']: {
                  labels: { region: region }
                  stack app 'app.bicepparam' = {
                    labels: { tier: 'app' }
                    requires: [global]
                  }
                }]

                stack final 'app.bicepparam' = {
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

        // Until chunk 6 adds emission, only BCP472 (compilation not yet supported) should appear as errors.
        result.Diagnostics.Where(d => d.IsError()).Should().AllSatisfy(d => d.Code.Should().Be("BCP472"));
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
                  stack app 'app.bicepparam' = [for i in range(0, 2): {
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

                stack missing 'missing.bicepparam' = {}
                stack wrongType 'other.bicep' = {}
                stack broken 'broken.bicepparam' = {}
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
                  stack app 'app.bicepparam' = {}
                  stack other 'app.bicepparam' = {
                    extra: app
                  }
                }

                stack badMissing 'app.bicepparam' = {
                  requires: [apps::doesNotExist]
                }

                stack badGroupValue 'app.bicepparam' = {
                  requires: [apps]
                }

                stack badGroupedRef 'app.bicepparam' = {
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
                  stack app 'app.bicepparam' = {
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
    public void Configuration_body_is_type_checked_for_single_and_array_forms()
    {
        var result = CompilationHelper.Compile(
            ServicesWithOrchestration,
            ("main.bicep", """
                targetScope = 'orchestrator'

                configuration validSingle = {
                  labels: { env: 'prod' }
                  values: { count: 1 }
                }

                configuration validArray = [
                  {
                    labels: { env: 'dev' }
                    values: { count: 2 }
                  }
                ]

                configuration missingValues = {
                  labels: { env: 'prod' }
                }

                configuration badLabelType = {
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

                stack a 'app.bicepparam' = {
                  requires: [b]
                }

                stack b 'app.bicepparam' = {
                  requires: [a]
                }
                """));

        result.Diagnostics.Should().Contain(d => d.Code == "BCP080");
    }
}
