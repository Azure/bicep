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
}
