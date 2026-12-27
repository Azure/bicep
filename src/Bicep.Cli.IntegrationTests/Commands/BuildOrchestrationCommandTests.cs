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
            rule first 'StagedRollout' = if (fast) { groups: [] }
            rule approval 'Approval' = {}
            rule second 'StagedRollout' = if (!fast) { groups: [] }
            rule third 'StagedRollout' = if (false) { groups: [] }
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(expectedExit, stderr);
        stderr.Split('\n').Count(line => line.Contains("max-staged-rollout-rules")).Should().Be(expectedDiagnostics, stderr);
    }

    private string WriteRegionalOrchestration(string source, bool firstParty = true, bool deployCommands = true)
    {
        var outputDir = FileHelper.GetUniqueTestOutputPath(TestContext);
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "bicepconfig.json"), JsonSerializer.Serialize(new
        {
            experimentalFeaturesEnabled = new { orchestration = true, orchestration1p = firstParty, deployCommands },
        }));
        File.WriteAllText(Path.Combine(outputDir, "app.bicep"), "output test bool = true");
        File.WriteAllText(Path.Combine(outputDir, "app.bicepparam"), """
            using './app.bicep' with {
              mode: 'stack'
              scope: '/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg'
              actionOnUnmanage: { resources: 'delete' }
              denySettings: { mode: 'none' }
            }
            """);
        File.WriteAllText(Path.Combine(outputDir, "main.bicep"), source);
        return outputDir;
    }

    [TestMethod]
    [DataRow(true, "['eastus', 'EASTUS']", "Instances 0 and 1 of component 'regional::app' target the same region")]
    [DataRow(true, "['eastus', '  ']", "Component 'regional::app' requires a non-empty deployment region")]
    [DataRow(true, "['skip', 'skip']", null)]
    [DataRow(false, "['eastus', 'eastus']", null)]
    public async Task Stack_regions_are_validated_per_active_declaration(bool firstParty, string regions, string? error)
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            param regions string[]
            group regional = [for region in regions: {
              component app './app.bicepparam' = if (region != 'skip') {
                region: region
              }
            }]
            component other './app.bicepparam' = { region: 'eastus' }
            """, firstParty);
        var validPath = Path.Combine(outputDir, "valid.bicepparam");
        File.WriteAllText(validPath, "using './main.bicep'\nparam regions = ['eastus', 'westus']");
        var (_, validErrors, validExit) = await Bicep("orchestration", "build", validPath, "--stdout");
        validExit.Should().Be(0, validErrors);

        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, $"using './main.bicep'\nparam regions = {regions}");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().Contain("main.bicepparam(2,28)").And.Contain("stack-region").And.Contain(error);
        }
    }

    [TestMethod]
    [DataRow("", "{}", "", null)]
    [DataRow("", "{ region: '' }", "", "requires a non-empty deployment region")]
    [DataRow("param location string", "{ region: location }", "param location = ' '", "requires a non-empty deployment region")]
    [DataRow("param locations string[] = ['a', 'a']", "[for r in locations: { region: r }]", "", "target the same region")]
    [DataRow("var locations = [for i in range(0, 2): 'eastus']", "[for r in locations: { region: r }]", "", "target the same region")]
    [DataRow("param locations string[]", "[for r in locations: { region: toLower(r) }]", "param locations = ['a', 'b']", null)]
    [DataRow("param locations string[]", "[for r in locations: { region: 'eastus' }]", "param locations = ['a', 'b']", "target the same region")]
    [DataRow("", "if (false) {}", "", null)]
    [DataRow("func location() string => 'westus'", "{ region: location() }", "", null)]
    public async Task Stack_region_checks_the_evaluated_region(string declarations, string body, string assignments, string? error)
    {
        var outputDir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            {{declarations}}
            component app './app.bicepparam' = {{body}}
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, $"using './main.bicep'\n{assignments}");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().Contain("stack-region").And.Contain(error);
        }
    }

    [TestMethod]
    [DataRow(true, true, "['database', 'app']", 2)]
    [DataRow(false, true, "['database', 'app']", 0)]
    [DataRow(true, false, "['database', 'app']", 0)]
    [DataRow(false, true, "['app']", 0)]
    [DataRow(false, true, "['eastus', 'all']", 0)]
    [DataRow(true, true, "['app']", 2, "does not match")]
    [DataRow(true, true, "[]", 4, "does not match")]
    [DataRow(true, true, "['unused', 'eastus', 'westus']", 0)]
    [DataRow(true, true, "['app', 'database']", 0)]
    [DataRow(true, true, "['eastus', 'all']", 2, "matches multiple")]
    [DataRow(true, true, "['eastus', 'westus', 'global']", 0)]
    [DataRow(true, true, "['database', 'all']", 2, "matches multiple")]
    public async Task Regional_rollout_checks_effective_waves(bool firstParty, bool enabled, string stages, int errors, string? coverageError = null)
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            param stages string[]
            param enabled bool
            group regional = [for region in ['eastus', 'westus']: {
              labels: { area: region }
              component database './app.bicepparam' = {
                region: region
                labels: { kind: 'database' }
              }
              component app './app.bicepparam' = {
                region: region
                labels: { kind: 'app' }
                requires: [database]
              }
            }]
            component global './app.bicepparam' = {
              region: 'eastus'
              labels: { kind: 'global', area: 'global' }
              requires: [regional::app]
            }
            rule rollout 'StagedRollout' = if (enabled) {
              groups: [for (stage, i) in stages: {
                order: i
                selector: (stack) => stage == 'all' || stack.labels.kind == stage || stack.labels.area == stage
              }]
            }
            """, firstParty);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, $"using './main.bicep'\nparam stages = {stages}\nparam enabled = {(enabled ? "true" : "false")}");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(errors == 0 ? 0 : 1, stderr);
        stderr.Split('\n').Count(line => line.Contains("regional-rollout")).Should().Be(errors, stderr);
        if (coverageError is not null)
        {
            stderr.Should().Contain("main.bicepparam(2,16)").And.Contain("regional::database[0]").And.Contain(coverageError);
        }
        else if (errors > 0)
        {
            stderr.Should().Contain("main.bicepparam(2,16)").And.Contain("regional::database[0]").And.Contain("regional::app[0]")
                .And.Contain("region 'eastus'").And.Contain("region 'westus'");
        }
    }

    [TestMethod]
    [DataRow("first", "second", true)]
    [DataRow("second", "first", false)]
    [DataRow("first", "first", true)]
    public async Task Regional_rollout_checks_literal_selectors_in_source(string earlier, string later, bool split)
    {
        var outputDir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            component first './app.bicepparam' = { region: 'eastus' }
            component second './app.bicepparam' = {
              region: 'eastus'
              requires: [first]
            }
            rule stages 'StagedRollout' = {
              groups: [
                { selector: (s) => s.name == '{{earlier}}' }
                { selector: (s) => s.name == '{{later}}' }
              ]
            }
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(split ? 1 : 0, stderr);
        if (earlier == later)
        {
            stderr.Should().Contain("main.bicep(8,").And.Contain("matches multiple").And.Contain("does not match");
        }
        else if (split)
        {
            stderr.Should().Contain("main.bicep(8,").And.Contain("regional-rollout").And.Contain("'first' and 'second'");
        }
    }

    [TestMethod]
    [DataRow("0", "1", true)]
    [DataRow("4", "4", false)]
    public async Task Regional_rollout_uses_orders_and_excludes_transitive_post_regional_work(string first, string second, bool split)
    {
        var outputDir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            component a './app.bicepparam' = { region: 'eastus', labels: { tier: 'a' } }
            component b './app.bicepparam' = { region: 'eastus', labels: { tier: 'b' } }
            component c './app.bicepparam' = { region: 'westus', labels: { tier: 'a' } }
            component shared './app.bicepparam' = { region: 'eastus', requires: [c] }
            component final './app.bicepparam' = { region: 'eastus', requires: [shared] }
            rule stages 'StagedRollout' = {
              groups: [
                { order: {{first}}, selector: { tier: ['a'] } }
                { order: {{second}}, selector: { tier: 'b' } }
                { order: 5, stacks: ['shared', 'final'] }
              ]
            }
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(split ? 1 : 0, stderr);
        if (split)
        {
            stderr.Should().Contain("regional-rollout").And.Contain("'a' and 'b'");
        }
    }

    [TestMethod]
    [DataRow(true, "true", "requires: [backend]", null)]
    [DataRow(true, "region == 'eastus'", "requires: [backend]", "Differing prerequisites: regional::backend")]
    [DataRow(true, "true", "requires: [bootstrap]", "'regional::app[0]' is regional but 'regional::app[1]' is post-regional")]
    [DataRow(false, "true", "requires: [bootstrap]", null)]
    public async Task Stack_dependencies_compare_active_declarations_without_rollout(bool firstParty, string condition, string requires, string? error)
    {
        var outputDir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            param regions string[]
            component bootstrap './app.bicepparam' = { region: 'eastus' }
            group regional = [for region in regions: {
              component backend './app.bicepparam' = if ({{condition}}) { region: region }
              component app './app.bicepparam' = {
                region: region
                {{requires}}
              }
            }]
            """, firstParty);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'\nparam regions = ['eastus', 'westus']");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().Contain("main.bicepparam(2,28)").And.Contain("stack-dependencies").And.Contain(error);
        }
    }

    [TestMethod]
    [DataRow("regional::app", "eastus", false)]
    [DataRow("regional::app", "westus", true)]
    [DataRow("regional[0]::app", "westus", false)]
    public async Task Stack_dependencies_distinguish_collection_barriers_from_indexed_dependencies(string prerequisite, string finalRegion, bool conflict)
    {
        var outputDir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            group regional = [for region in ['eastus']: {
              component app './app.bicepparam' = { region: region }
            }]
            component shared './app.bicepparam' = { region: 'eastus', requires: [{{prerequisite}}] }
            component final './app.bicepparam' = { region: '{{finalRegion}}', requires: [shared] }
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(conflict ? 1 : 0, stderr);
        if (conflict)
        {
            stderr.Should().Contain("main.bicep(6,").And.Contain("stack-dependencies")
                .And.Contain("'shared' in 'eastus' and 'final' in 'westus'");
        }
    }

    [TestMethod]
    public async Task Stack_dependencies_propagate_the_post_regional_phase_to_local_dependents()
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component base './app.bicepparam' = { region: 'eastus' }
            component shared './app.bicepparam' = { region: 'westus', requires: [base] }
            group regional = [for r in ['eastus', 'westus']: {
              component relay './app.bicepparam' = if (r == 'westus') { region: r, requires: [shared] }
              component app './app.bicepparam' = { region: r, requires: [relay] }
            }]
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(1, stderr);
        stderr.Should().Contain("stack-dependencies").And.Contain("'regional::app[0]' is regional but 'regional::app[1]' is post-regional");
    }

    [TestMethod]
    [DataRow(true, true, true, 0)]
    [DataRow(true, true, false, 1)]
    [DataRow(true, false, false, 0)]
    [DataRow(false, true, false, 0)]
    public async Task Only_active_first_party_components_require_deployment_configuration(bool firstParty, bool active, bool configured, int expected)
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            param active bool
            component child './app.bicepparam' = if (active) { region: 'eastus' }
            """, firstParty, configured);
        File.WriteAllText(Path.Combine(outputDir, "app.bicepparam"), configured
            ? "using './app.bicep' with { mode: 'deployment', scope: '/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg' }"
            : "using './app.bicep'");
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, $"using './main.bicep'\nparam active = {JsonSerializer.Serialize(active)}");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(expected, stderr);
        if (expected != 0)
        {
            stderr.Should().Contain("stack-deployment").And.Contain("mode 'deployment' or 'stack'");
        }
    }

    [TestMethod]
    [DataRow("groups: [{ selector: 'bad' }]", "BCP493")]
    [DataRow("groupz: []", "BCP089")]
    public async Task Regional_rollout_requires_valid_groups(string body, string code)
    {
        var dir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = { region: 'eastus' }
            rule stages 'StagedRollout' = { {{body}} }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(1, stderr);
        stderr.Should().Contain(code).And.Contain("groups").And.Contain("main.bicep(3,");
    }

    [TestMethod]
    [DataRow("settings: { ports: [1, 2], kind: 'blue' }", null)]
    [DataRow("settings: { ports: [], kind: 'green', note: null }", null)]
    [DataRow("settings: { ports: [1, 'bad'], kind: 'blue' }", "settings.ports[1]")]
    [DataRow("settings: { ports: [1], kind: 'other' }", "settings.kind")]
    [DataRow("settings: { kind: 'blue' }", "settings.ports")]
    [DataRow("settings: null", "settings")]
    [DataRow("settings: []", "settings")]
    [DataRow("", "settings")]
    public async Task Resolved_configuration_checks_nested_types(string values, string? error)
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = { region: 'eastus' }
            """, firstParty: false);
        File.WriteAllText(Path.Combine(dir, "app.bicepparam"), """
            type Settings = { ports: int[], kind: 'blue' | 'green', note: string? }
            var cfg = config<{ settings: Settings }>()
            using './app.bicep' with { mode: 'deployment', scope: '/' }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'\n" + (values.Length == 0 ? "" : $"config base = {{ labels: {{}}, values: {{ {values} }} }}"));
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Split('\n').Should().Contain(line => line.Contains("app.bicepparam(2,") &&
                line.Contains("Error ") && line.Contains("component 'app'") && line.Contains(error));
            stderr.Should().NotContain("'bad'");
        }
    }

    [TestMethod]
    [DataRow("clusterNmae", "clusterName")]
    [DataRow("settings.porrt", "port")]
    public async Task Orchestration_config_typos_point_to_child(string access, string expected)
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = {}
            """, firstParty: false);
        File.WriteAllText(Path.Combine(dir, "app.bicepparam"), $$"""
            var cfg = config<{ clusterName: string, settings: { port: int } }>()
            var bad = cfg.{{access}}
            using './app.bicep' with { mode: 'deployment', scope: '/' }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(1, stderr);
        stderr.Split('\n').FirstOrDefault(line => line.Contains("Error ")).Should()
            .Contain("app.bicepparam(2,").And.Contain("Did you mean").And.Contain(expected);
        stderr.Should().Contain("BCP104");
        stderr.Should().NotContain("BCP187");
    }

    [TestMethod]
    public async Task Orchestration_selector_suggests_available_label()
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = { labels: { region: 'east' } }
            rule rollout 'StagedRollout' = {
              groups: [{ selector: (s) => s.labels.regoin == 'east' }]
            }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(1, stderr);
        stderr.Should().Contain("main.bicep(4,").And.Contain("regoin").And.Contain("Did you mean 'region'");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Orchestration_reports_config_label_typo_before_missing_value(bool firstParty)
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = { labels: { region: 'east' } }
            component other './app.bicepparam' = { labels: { region: 'east' } }
            """, firstParty);
        File.WriteAllText(Path.Combine(dir, "app.bicepparam"), """
            var cfg = config<{ subscriptionId: string }>()
            using './app.bicep' with { mode: 'deployment', scope: '/subscriptions/${cfg.subscriptionId}' }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, """
            using './main.bicep'
            config regional = { labels: { regoin: 'east' }, values: { subscriptionId: 'private' } }
            """);
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(1, stderr);
        stderr.Should().Contain("main.bicepparam(2,").And.Contain("regoin").And.Contain("Did you mean 'region'").And.NotContain("private");
        stderr.Split('\n').Where(line => line.Contains("Error ")).Should().ContainSingle();
    }

    [TestMethod]
    public async Task Orchestration_overridden_config_mismatch_is_only_a_warning()
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = { labels: { region: 'east' } }
            """, firstParty: false);
        File.WriteAllText(Path.Combine(dir, "app.bicepparam"), """
            var cfg = config<{ port: int }>()
            using './app.bicep' with { mode: 'deployment', scope: '/' }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, """
            using './main.bicep'
            config base = { values: { port: 'wrong' } }
            config east = { labels: { region: 'east' }, values: { port: 8080 } }
            """);
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(0, stderr);
        stderr.Split('\n').Single(line => line.Contains("Warning BCP495")).Should()
            .Contain("main.bicepparam(2,").And.Contain("'port'").And.Contain("int").And.NotContain("wrong");
    }

    [TestMethod]
    public async Task Orchestration_groups_shared_scope_errors_without_exposing_values()
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component first './app.bicepparam' = { region: 'east' }
            component second './app.bicepparam' = { region: 'west' }
            """);
        File.WriteAllText(Path.Combine(dir, "app.bicepparam"), """
            var cfg = sys.config()
            using './app.bicep' with { mode: 'deployment', scope: '/subscriptions/${cfg.subscriptionId}' }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, """
            using './main.bicep'
            config shared = { labels: {}, values: { subscriptionId: 'not-for-output' } }
            """);
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(1, stderr);
        stderr.Split('\n').Where(line => line.Contains("Error stack-deployment")).Should().ContainSingle()
            .Which.Should().Contain("main.bicepparam(2,").And.Contain("first").And.Contain("second").And.Contain("subscriptionId");
        stderr.Should().NotContain("not-for-output");
    }

    [TestMethod]
    [DataRow("'standard'", null)]
    [DataRow("42", "tier")]
    public async Task Resolved_configuration_uses_explicit_labels_instead_of_local_labels(string tier, string? error)
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = { labels: { region: 'east' } }
            """, firstParty: false);
        File.WriteAllText(Path.Combine(dir, "app.bicepparam"), """
            var peer = config<{ tier: string }>({ region: 'west' })
            using './app.bicep' with { mode: 'deployment', scope: '/' }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, $$"""
            using './main.bicep'
            config east = { labels: { region: 'east' }, values: { tier: 'local' } }
            config west = { labels: { region: 'west' }, values: { tier: {{tier}} } }
            """);
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().Contain("component 'app'").And.Contain(error).And.Contain("string");
        }
    }

    [TestMethod]
    [DataRow("cfg.target.subscription", true, null)]
    [DataRow("true ? cfg.target.subscription : cfg.typo", true, null)]
    [DataRow("cfg.?missing ?? cfg.target.subscription", true, null)]
    [DataRow("externalInput('example.subscription')", true, null)]
    [DataRow("cfg.target.typo", true, "target.typo")]
    [DataRow("cfg['missing']", true, "missing")]
    [DataRow("cfg.target.typo", false, null)]
    public async Task Deployment_scope_checks_untyped_config_paths(string access, bool firstParty, string? error)
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = { region: 'eastus' }
            """, firstParty);
        File.WriteAllText(Path.Combine(dir, "app.bicepparam"), $$$"""
            var cfg = sys.config()
            using './app.bicep' with {
              mode: 'deployment'
              scope: '/subscriptions/${{{{access}}}}'
            }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, """
            using './main.bicep'
            config base = { labels: {}, values: { target: { subscription: '11111111-1111-1111-1111-111111111111' } } }
            """);
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().Contain("stack-deployment").And.Contain("app").And.Contain(error);
        }
    }

    [TestMethod]
    [DataRow("east", "west", "22222222-2222-2222-2222-222222222222", null)]
    [DataRow("east", "EAST", "22222222-2222-2222-2222-222222222222", "same deployment-stack name")]
    [DataRow("east", "west", "invalid", "valid Azure deployment scope")]
    public async Task Stack_deployment_resolves_regional_settings(string first, string second, string subscription, string? error)
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component app './app.bicepparam' = [for r in ['eastus', 'westus']: {
              region: r
              labels: { region: r }
            }]
            """);
        File.WriteAllText(Path.Combine(outputDir, "app.bicepparam"), """
            type Settings = { subscription: string, prefix: string }
            type Labels = { region: string }
            var cfg = config<Settings>()
            var lbl = labels<Labels>()
            using './app.bicep' with {
              mode: 'stack'
              scope: '/subscriptions/${cfg.subscription}/resourceGroups/rg-${lbl.region}'
              name: '${cfg.prefix}-app'
              actionOnUnmanage: { resources: 'detach' }
              denySettings: { mode: 'none' }
            }
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, $$"""
            using './main.bicep'
            config base = {
              labels: {}
              values: { subscription: '11111111-1111-1111-1111-111111111111', prefix: '{{first}}' }
            }
            config west = {
              labels: { region: 'westus' }
              values: { subscription: '{{subscription}}', prefix: '{{second}}' }
            }
            """);

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().Contain("stack-deployment").And.Contain("app[1]").And.Contain(error);
        }
    }

    [TestMethod]
    [DataRow("/subscriptions/11111111-1111-1111-1111-111111111111", true)]
    [DataRow("/providers/Microsoft.Management/managementGroups/example", true)]
    [DataRow("/subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/foo", false)]
    [DataRow("not-a-scope", false)]
    public async Task Stack_deployment_distinguishes_scopes_from_resource_ids(string scope, bool valid)
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component child './app.bicepparam' = { region: 'eastus' }
            """);
        File.WriteAllText(Path.Combine(outputDir, "app.bicepparam"), $$"""
            using './app.bicep' with {
              mode: 'stack'
              scope: '{{scope}}'
              description: 'Optional settings are not restricted by this rule.'
              actionOnUnmanage: { resources: 'delete', resourceGroups: 'delete' }
              denySettings: { mode: 'denyDelete', applyToChildScopes: true }
            }
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(valid ? 0 : 1, stderr);
        if (!valid)
        {
            stderr.Should().Contain("main.bicep(2,").And.Contain("stack-deployment").And.Contain("valid Azure deployment scope");
        }
    }

    [TestMethod]
    public async Task Stack_deployment_rejects_name_collisions_between_distinct_declarations()
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            component first './app.bicepparam' = { region: 'eastus', labels: { id: 'Alpha' } }
            component second './app.bicepparam' = { region: 'westus', labels: { id: 'alpha' } }
            """);
        File.WriteAllText(Path.Combine(outputDir, "app.bicepparam"), """
            type Labels = { id: string }
            using './app.bicep' with {
              mode: 'stack'
              scope: '/subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/rg'
              name: labels<Labels>().id
              actionOnUnmanage: { resources: 'delete' }
              denySettings: { mode: 'none' }
            }
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");

        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");

        exitCode.Should().Be(1, stderr);
        stderr.Should().Contain("stack-deployment").And.Contain("'first' and 'second' have the same deployment-stack name");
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
              scope: '/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg'
              actionOnUnmanage: { resources: 'delete' }
              denySettings: { mode: 'none' }
            }
            param name = 'hello'
            """);
        File.WriteAllText(Path.Combine(outputDir, "main.bicep"), """
            targetScope = 'orchestrator'

            component base './app.bicepparam' = {
              region: 'eastus'
              labels: { tier: 'base' }
            }

            component app './app.bicepparam' = {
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
        doc.RootElement.GetProperty("schemaVersion").GetString().Should().Be("2.0");
        var topology = doc.RootElement.GetProperty("template");
        topology.GetProperty("kind").GetString().Should().Be("orchestration");
        topology.TryGetProperty("resources", out _).Should().BeFalse();
        topology.GetProperty("components").GetProperty("app").GetProperty("requires")[0].GetString().Should().Be("base");
        using var child = JsonDocument.Parse(topology.GetProperty("children").GetProperty("app").GetProperty("template").GetString()!);
        child.RootElement.GetProperty("resources").ValueKind.Should().BeOneOf(JsonValueKind.Object, JsonValueKind.Array);
        doc.RootElement.GetProperty("parameters").GetProperty("parameters").ValueKind.Should().Be(JsonValueKind.Object);
        var sources = doc.RootElement.GetProperty("sources");
        sources.GetProperty("base").GetProperty("declaration").GetProperty("line").GetInt32().Should().Be(3);
        sources.GetProperty("app").GetProperty("requires").GetProperty("line").GetInt32().Should().Be(11);

        var (stdoutJson, stderr2, exitCode2) = await Bicep("orchestration", "build", entryPath, "--stdout");
        exitCode2.Should().Be(0, stderr2);
        using var stdoutDoc = JsonDocument.Parse(stdoutJson);
        stdoutDoc.RootElement.GetProperty("schemaVersion").GetString().Should().Be("2.0");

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
    [DataRow("groups: [{ regions: [], order: 0 }, { regions: [], order: 0 }]", null)]
    [DataRow("groups: [{ regions: [], order: -1 }]", "order")]
    [DataRow("groups: [{ regions: [], order: 'bad' }]", "order")]
    [DataRow("groups: [{ regions: [], name: 'A' }, { regions: [], name: 'A' }]", "duplicate")]
    [DataRow("groups: [], minimumWaitTimeBetweenBatches: 'bad-duration'", "duration")]
    [DataRow("groups: [], minimumWaitTimeBetweenBatches: '-PT1H'", "duration")]
    [DataRow("groups: [], minimumWaitTimeBetweenBatches: 12", "minimumWaitTimeBetweenBatches")]
    [DataRow("groups: [{ seletcor: (s) => true }]", "selector")]
    [DataRow("groups: [{ selector: (s) => 'yes' }]", "bool")]
    [DataRow("groups: [{ selector: (s, t) => true }]", "lambda")]
    [DataRow("groupz: []", "groups")]
    [DataRow("target: slots, groups: [{ selector: (s) => true }], minimumWaitTimeBetweenBatches: 'PT1H'", "scoped")]
    [DataRow("target: slots, groups: [{ selector: (s) => true }]", "duplicate", true)]
    public async Task Orchestration_rollout_contract(string body, string? error, bool duplicate = false)
    {
        var dir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            group slots = [for slot in {{(duplicate ? "['main', 'main']" : "['main']")}}: { labels: { slot: slot } }]
            rule rollout 'StagedRollout' = { {{body}} }
            """, firstParty: false);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exit) = await Bicep("orchestration", "build", path, "--stdout");
        exit.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().ContainEquivalentOf(error).And.Contain("main.bicep(");
        }
    }

    [TestMethod]
    [DataRow("rule duplicate 'StagedRollout' = if (false) { target: slots, groups: [] }", "max-staged-rollout-rules")]
    [DataRow("rule other 'StagedRollout' = { target: single }", "BCP490")]
    [DataRow("rule other 'StagedRollout' = { target: sites, groups: [{ selector: (s) => s.labels.region }] }", "BCP")]
    public async Task Scoped_rollout_validates_group_collection_and_predicate(string additionalRule, string code)
    {
        var dir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            group single = {}
            group sites = [for region in ['east']: { labels: { region: region } }]
            group slots = [for slot in ['trial']: { labels: { slot: slot } }]
            rule first 'StagedRollout' = {
              target: slots
              groups: [{ selector: (s) => s.labels.slot == 'trial' }]
            }
            {{additionalRule}}
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");
        exitCode.Should().Be(1, stderr);
        stderr.Should().Contain($"Error {code}");
    }

    [TestMethod]
    [DataRow("sites::slots", "['trial', 'live']", null)]
    [DataRow("sites::slots", "['trial']", "does not match any stage")]
    [DataRow("sites::slots", "['trial', 'trial', 'live']", "exactly one stage")]
    [DataRow("'sites::slots'", "['trial', 'live']", "BCP490")]
    [DataRow("sites[0]::slots", "['trial', 'live']", "BCP490")]
    public async Task Scoped_rollout_binds_group_instances_separately_from_regional_stages(string target, string order, string? error)
    {
        var dir = WriteRegionalOrchestration($$"""
            targetScope = 'orchestrator'
            param sequence string[]
            group sites = [for site in ['east', 'west']: {
              labels: { region: site }
              group slots = [for slot in ['live', 'trial']: {
                labels: { slot: slot }
                component app './app.bicepparam' = {}
              }]
            }]
            rule slots 'StagedRollout' = {
              target: {{target}}
              groups: [for (slot, i) in sequence: {
                order: i
                selector: (s) => s.labels.slot == slot
              }]
            }
            rule regional 'StagedRollout' = {
              groups: [
                { selector: (s) => s.labels.region == 'east' }
                { selector: (s) => s.labels.region == 'west' }
              ]
            }
            """);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, $"using './main.bicep'\nparam sequence = {order}");
        var (stdout, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");
        exitCode.Should().Be(error is null ? 0 : 1, stderr);
        if (error is not null)
        {
            stderr.Should().Contain(error).And.Contain("main.bicep(");
            return;
        }
        using var doc = JsonDocument.Parse(stdout);
        var rules = doc.RootElement.GetProperty("rules");
        var scoped = rules[0].GetProperty("properties");
        scoped.GetProperty("target").GetString().Should().Be("sites::slots");
        scoped.GetProperty("groups")[0].GetProperty("instances").EnumerateArray().Select(x => x.GetString())
            .Should().Equal("sites::slots[0][1]", "sites::slots[1][1]");
        rules[1].GetProperty("properties").GetProperty("groups")[0].GetProperty("stacks").GetArrayLength().Should().Be(2);
    }

    [TestMethod]
    public async Task Nested_groups_cannot_redefine_inherited_labels()
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            group sites = {
              labels: { region: 'east' }
              group roles = {
                labels: { region: 'west' }
                component app './app.bicepparam' = {}
              }
            }
            """, firstParty: false);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, "using './main.bicep'");
        var (_, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");
        exitCode.Should().Be(1);
        stderr.Should().Contain("BCP489");
    }

    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(1, 0)]
    [DataRow(2, -1)]
    public async Task Indexed_nested_dependency_distinguishes_filtered_and_missing_items(int index, int expectedCount)
    {
        var dir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            param index int
            group sites = [for site in ['east', 'west']: {
              component finish './app.bicepparam' = { requires: [roles[index]::app] }
              group roles = [for role in ['web', 'skip']: if (role != 'skip') {
                component app './app.bicepparam' = {}
              }]
            }]
            """, firstParty: false);
        var path = Path.Combine(dir, "main.bicepparam");
        File.WriteAllText(path, $"using './main.bicep'\nparam index = {index}");
        var (stdout, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");
        if (expectedCount < 0)
        {
            exitCode.Should().Be(1);
            stderr.Should().Contain("outside the collection 'sites::roles::app'");
            return;
        }
        exitCode.Should().Be(0, stderr);
        using var doc = JsonDocument.Parse(stdout);
        var requires = doc.RootElement.GetProperty("template").GetProperty("groups")[1]
            .GetProperty("components").GetProperty("sites::finish[1]").GetProperty("requires");
        requires.GetArrayLength().Should().Be(expectedCount);
        if (expectedCount > 0)
        {
            requires[0].GetString().Should().Be("sites::roles::app[1][0]");
        }
    }

    [TestMethod]
    public async Task Native_groups_bind_ragged_loops_and_parent_local_dependencies()
    {
        var outputDir = WriteRegionalOrchestration("""
            targetScope = 'orchestrator'
            param sites { name: string, roles: string[] }[]
            group regions = [for (site, i) in sites: {
              labels: { region: site.name }
              group roles = [for (role, j) in site.roles: if (role != 'skip') {
                labels: { role: role }
                component app './app.bicepparam' = { labels: { position: '${i}-${j}' } }
                group replicas = [for replica in range(0, j + 1): {
                  component worker './app.bicepparam' = {
                    labels: { replica: string(replica) }
                    requires: [app]
                  }
                }]
              }]
              component finish './app.bicepparam' = { requires: [roles::app] }
            }]
            """);
        var path = Path.Combine(outputDir, "main.bicepparam");
        File.WriteAllText(path, """
            using './main.bicep'
            param sites = [
              { name: 'east', roles: ['api', 'skip', 'web'] }
              { name: 'west', roles: [] }
              { name: 'north', roles: ['jobs'] }
            ]
            """);
        var (stdout, stderr, exitCode) = await Bicep("orchestration", "build", path, "--stdout");
        exitCode.Should().Be(0, stderr);
        using var doc = JsonDocument.Parse(stdout);
        var regions = doc.RootElement.GetProperty("template").GetProperty("groups");
        string?[] Dependencies(int i) => regions[i].GetProperty("components").GetProperty($"regions::finish[{i}]")
            .GetProperty("requires").EnumerateArray().Select(x => x.GetString()).ToArray();
        Dependencies(0).Should().Equal("regions::roles::app[0][0]", "regions::roles::app[0][2]");
        Dependencies(1).Should().BeEmpty();
        Dependencies(2).Should().Equal("regions::roles::app[2][0]");
        var web = regions[0].GetProperty("groups")[1];
        web.GetProperty("components").GetProperty("regions::roles::app[0][2]").GetProperty("body")
            .GetProperty("labels").GetProperty("position").GetString().Should().Be("0-2");
        var worker = web.GetProperty("groups")[2].GetProperty("components").GetProperty("regions::roles::replicas::worker[0][2][2]");
        worker.GetProperty("requires")[0].GetString().Should().Be("regions::roles::app[0][2]");
        worker.GetProperty("body").GetProperty("labels").GetProperty("role").GetString().Should().Be("web");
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

            component east './app.bicepparam' = {
              region: 'eastus'
              labels: { region: 'eastus', tier: 'canary' }
            }

            component west './app.bicepparam' = {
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
