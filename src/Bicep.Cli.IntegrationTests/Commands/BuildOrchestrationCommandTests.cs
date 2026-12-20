// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Cli.IntegrationTests.Commands;

[TestClass]
public class BuildOrchestrationCommandTests : TestBase
{
    [TestMethod]
    public async Task FirstPartyOrchestration_requires_orchestration_even_without_orchestration_syntax()
    {
        var outputDir = FileHelper.GetUniqueTestOutputPath(TestContext);
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "bicepconfig.json"), """
            {
              "experimentalFeaturesEnabled": { "orchestration1p": true },
              "analyzers": { "core": { "enabled": false } }
            }
            """);
        var path = Path.Combine(outputDir, "main.bicep");
        File.WriteAllText(path, "output value string = 'ok'");

        var (_, stderr, exitCode) = await Bicep("build", path, "--stdout");

        exitCode.Should().Be(1);
        stderr.Should().Contain("BCP273").And.Contain("'orchestration1p' requires 'orchestration' to be enabled");
    }

    [TestMethod]
    [DataRow(false, 0, 0)]
    [DataRow(true, 1, 2)]
    public async Task StagedRollout_limit_counts_conditional_declarations_only_for_first_party(
        bool firstParty, int expectedExit, int expectedDiagnostics)
    {
        var outputDir = FileHelper.GetUniqueTestOutputPath(TestContext);
        Directory.CreateDirectory(outputDir);
        var config = new
        {
            experimentalFeaturesEnabled = new { orchestration = true, orchestration1p = firstParty },
        };
        File.WriteAllText(Path.Combine(outputDir, "bicepconfig.json"), JsonSerializer.Serialize(config));
        File.WriteAllText(Path.Combine(outputDir, "main.bicep"), """
            targetScope = 'orchestrator'
            param fast bool = true
            rule first 'StagedRollout' = if (fast) {}
            rule approval 'Approval' = {}
            rule second 'StagedRollout' = if (!fast) {}
            rule third 'StagedRollout' = if (false) {}
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(expectedExit, stderr);
        stderr.Split('\n').Count(line => line.Contains("max-staged-rollout-rules")).Should().Be(expectedDiagnostics, stderr);
    }

    [TestMethod]
    public async Task BuildOrchestration_emits_self_contained_payload_json_to_file_and_stdout()
    {
        var outputDir = FileHelper.GetUniqueTestOutputPath(TestContext);
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "bicepconfig.json"), """
            {
              "experimentalFeaturesEnabled": {
                "orchestration": true,
                "deployCommands": true
              }
            }
            """);
        File.WriteAllText(Path.Combine(outputDir, "app.bicep"), "param name string\noutput outName string = name");
        File.WriteAllText(Path.Combine(outputDir, "app.bicepparam"), """
            using './app.bicep' with {
              mode: 'stack'
              name: 'app'
              scope: '/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg'
              actionOnUnmanage: { resources: 'delete' }
              denySettings: { mode: 'none' }
            }
            param name = 'hello'
            """);
        File.WriteAllText(Path.Combine(outputDir, "main.bicep"), """
            targetScope = 'orchestrator'

            stack base './app.bicepparam' = {
              region: 'eastus'
              labels: { tier: 'base' }
            }

            stack app './app.bicepparam' = {
              region: 'westus'
              labels: { tier: 'app' }
              requires: [base]
            }
            """);
        File.WriteAllText(Path.Combine(outputDir, "main.bicepparam"), "using './main.bicep'");

        var entryPath = Path.Combine(outputDir, "main.bicepparam");
        var (stdout, stderr, exitCode) = await Bicep("orchestration", "build", entryPath);

        exitCode.Should().Be(0, stderr);
        stdout.Should().BeEmpty();

        var expectedFile = Path.Combine(outputDir, "main.orchestration.json");
        File.Exists(expectedFile).Should().BeTrue();

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(expectedFile));
        doc.RootElement.GetProperty("schemaVersion").GetString().Should().Be("1.0");
        doc.RootElement.GetProperty("template").GetProperty("resources").TryGetProperty("base", out _).Should().BeTrue();
        doc.RootElement.GetProperty("template").GetProperty("resources").TryGetProperty("app", out _).Should().BeTrue();
        doc.RootElement.GetProperty("parameters").GetProperty("parameters").ValueKind.Should().Be(JsonValueKind.Object);
        var sources = doc.RootElement.GetProperty("sources");
        sources.GetProperty("base").GetProperty("declaration").GetProperty("line").GetInt32().Should().Be(3);
        sources.GetProperty("app").GetProperty("requires").GetProperty("line").GetInt32().Should().Be(11);

        var (stdoutJson, stderr2, exitCode2) = await Bicep("orchestration", "build", entryPath, "--stdout");
        exitCode2.Should().Be(0, stderr2);
        using var stdoutDoc = JsonDocument.Parse(stdoutJson);
        stdoutDoc.RootElement.GetProperty("schemaVersion").GetString().Should().Be("1.0");

        File.WriteAllText(Path.Combine(outputDir, "bicepconfig.json"), """
            {
              "experimentalFeaturesEnabled": {
                "orchestration": true,
                "orchestration1p": true,
                "deployCommands": true
              }
            }
            """);
        var (firstPartyJson, firstPartyErrors, firstPartyExit) = await Bicep("orchestration", "build", entryPath, "--stdout");
        firstPartyExit.Should().Be(0, firstPartyErrors);
        firstPartyJson.Should().Be(stdoutJson);
    }

    [TestMethod]
    public async Task BuildOrchestration_rejects_non_orchestrator_files()
    {
        var outputDir = FileHelper.GetUniqueTestOutputPath(TestContext);
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "main.bicep"), "param name string = 'a'");
        File.WriteAllText(Path.Combine(outputDir, "main.bicepparam"), "using './main.bicep'");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", Path.Combine(outputDir, "main.bicepparam"));
        exitCode.Should().Be(1);
        stderr.Should().Contain("orchestrator");
    }

    [TestMethod]
    public async Task BuildOrchestration_emits_evaluated_rules_with_resolved_selectors_and_conditions()
    {
        var outputDir = FileHelper.GetUniqueTestOutputPath(TestContext);
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "bicepconfig.json"), """
            {
              "experimentalFeaturesEnabled": {
                "orchestration": true,
                "deployCommands": true
              }
            }
            """);
        File.WriteAllText(Path.Combine(outputDir, "app.bicep"), "param name string\noutput outName string = name");
        File.WriteAllText(Path.Combine(outputDir, "app.bicepparam"), """
            using './app.bicep' with {
              mode: 'stack'
              name: 'app'
              scope: '/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg'
              actionOnUnmanage: { resources: 'delete' }
              denySettings: { mode: 'none' }
            }
            param name = 'hello'
            """);
        File.WriteAllText(Path.Combine(outputDir, "main.bicep"), """
            targetScope = 'orchestrator'

            param mode 'hotfix' | 'standard'
            param enableApproval bool
            param stageMappings array

            stack east './app.bicepparam' = {
              region: 'eastus'
              labels: { region: 'eastus', tier: 'canary' }
            }

            stack west './app.bicepparam' = {
              region: 'westus'
              labels: { region: 'westus', tier: 'broad' }
            }

            rule stages 'StagedRollout' = {
              groups: [for (mapping, i) in stageMappings: {
                order: i
                name: mapping.name
                selector: (stack) => contains(mapping.regions, stack.labels.region)
              }]
              minimumWaitTimeBetweenBatches: mode == 'hotfix' ? 'PT1H' : 'PT24H'
            }

            rule approvals 'Approval' = if (enableApproval) {
              minApprovers: 2
            }
            """);
        File.WriteAllText(Path.Combine(outputDir, "main.bicepparam"), """
            using './main.bicep'

            param mode = 'standard'
            param enableApproval = false
            param stageMappings = [
              { name: 'stage0', regions: ['eastus'] }
              { name: 'stage1', regions: ['westus'] }
            ]
            """);

        var entryPath = Path.Combine(outputDir, "main.bicepparam");
        var (stdout, stderr, exitCode) = await Bicep("orchestration", "build", entryPath, "--stdout");
        exitCode.Should().Be(0, stderr);

        using var doc = JsonDocument.Parse(stdout);
        var rules = doc.RootElement.GetProperty("rules");
        rules.GetArrayLength().Should().Be(1, "conditional rule with enableApproval=false should be omitted");

        var stagesRule = rules[0];
        stagesRule.GetProperty("name").GetString().Should().Be("stages");
        stagesRule.GetProperty("type").GetString().Should().Be("StagedRollout");
        var props = stagesRule.GetProperty("properties");
        props.GetProperty("minimumWaitTimeBetweenBatches").GetString().Should().Be("PT24H");

        var groups = props.GetProperty("groups");
        groups.GetArrayLength().Should().Be(2);
        groups[0].GetProperty("name").GetString().Should().Be("stage0");
        groups[0].GetProperty("order").GetInt32().Should().Be(0);
        groups[0].GetProperty("stacks").EnumerateArray().Select(e => e.GetString()).Should().Equal("east");
        groups[0].GetProperty("regions").EnumerateArray().Select(e => e.GetString()).Should().Equal("eastus");

        groups[1].GetProperty("name").GetString().Should().Be("stage1");
        groups[1].GetProperty("order").GetInt32().Should().Be(1);
        groups[1].GetProperty("stacks").EnumerateArray().Select(e => e.GetString()).Should().Equal("west");
        groups[1].GetProperty("regions").EnumerateArray().Select(e => e.GetString()).Should().Equal("westus");
    }
}
