// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bicep.Core.Artifacts.Registries;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Bicep.Wasm.UnitTests;

[TestClass]
public class InteropTests
{
    [TestMethod]
    public void Wasm_registers_only_the_OCI_registry()
    {
        using var services = new ServiceCollection().AddBicepWasm().BuildServiceProvider();
        services.GetServices<IRemoteArtifactRegistry>().Should().ContainSingle()
            .Which.Should().BeSameAs(services.GetRequiredService<OciArtifactRegistry>());
    }

    [TestMethod]
    public async Task LoadSample_LoadsModulesRecursivelyWithoutWritingFiles()
    {
        var quickstartFiles = new Dictionary<string, string>
        {
            ["example/modules/child.bicep"] = """
                module grandchild '../shared/grandchild.bicep' = {
                  name: 'grandchild'
                }

                output name string = grandchild.outputs.name
                """,
            ["example/shared/grandchild.bicep"] = """
                output name string = 'from-grandchild'
                """,
        };

        var jsRuntime = new MockJsRuntime(quickstartFiles);
        var fileExplorer = new InMemoryFileExplorer();
        using var serviceProvider = CreateServiceProvider(fileExplorer);
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var files = await interop.LoadSample(
            "example/main.bicep",
            """
            module child './modules/child.bicep' = {
              name: 'child'
            }

            output childName string = child.outputs.name
            """);
        files.Keys.Should().BeEquivalentTo("example/main.bicep", "example/modules/child.bicep", "example/shared/grandchild.bicep");
        files["example/shared/grandchild.bicep"].Should().Contain("from-grandchild");
        fileExplorer.GetFile(IOUri.FromFilePath("/workspace/example/modules/child.bicep")).Exists().Should().BeFalse();
        jsRuntime.LoadedPaths.Where(path => path.EndsWith(".bicep", StringComparison.Ordinal)).Should().Equal(
            "example/modules/child.bicep",
            "example/shared/grandchild.bicep");
    }

    [TestMethod]
    public async Task Decompile_WithInMemoryFileExplorer_UsesLocalEntrypointUri()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        var fileExplorer = new InMemoryFileExplorer();
        using var serviceProvider = CreateServiceProvider(fileExplorer);
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var result = await interop.Decompile(
            """
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "contentVersion": "1.0.0.0",
              "parameters": {
                "foo": {
                  "type": "string"
                }
              },
              "resources": []
            }
            """);

        result.error.Should().BeNull();
        result.entrypoint.Should().Be("main.bicep");
        result.files.Should().ContainSingle().Which.Key.Should().Be(result.entrypoint);
        result.files![result.entrypoint!].Should().Contain("param foo string");

        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        serialized.RootElement.TryGetProperty("bicepFile", out _).Should().BeFalse();
    }

    [TestMethod]
    public async Task LoadSample_ReturnsConfigurationAndAuxiliaryFiles()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>
        {
            ["example/nested/child.bicep"] = "output name string = 'downloaded'",
            ["example/nested/bicepconfig.json"] = """{"experimentalFeaturesEnabled":{"assertions":true}}""",
            ["example/nested/message.txt"] = "sample text",
        });
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);
        const string entryPoint = "example/nested/main.bicep";
        const string content = "assert check = true\nmodule child './child.bicep' = { name: 'child' }\noutput text string = loadTextContent('./message.txt')";
        var files = await interop.LoadSample(entryPoint, content);
        files.Should().ContainKey("example/nested/child.bicep").WhoseValue.Should().Contain("downloaded");
        files.Should().ContainKey("example/nested/bicepconfig.json");
        files.Should().ContainKey("example/nested/message.txt").WhoseValue.Should().Be("sample text");
        jsRuntime.LoadedPaths.Should().Equal("example/nested/bicepconfig.json", "example/bicepconfig.json", "bicepconfig.json", "example/nested/child.bicep", "example/nested/message.txt");

    }

    [TestMethod]
    public async Task Decompile_WithEmptyTemplate_ReturnsEmptyEntrypointContents()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var result = await interop.Decompile(
            """
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "contentVersion": "1.0.0.0",
              "resources": []
            }
            """);

        result.error.Should().BeNull();
        result.entrypoint.Should().Be("main.bicep");
        result.files.Should().ContainSingle().Which.Key.Should().Be(result.entrypoint);
        result.files![result.entrypoint!].Should().MatchRegex(@"^\r?\n$");
    }

    [TestMethod]
    public async Task Decompile_WithNestedOuterScopedTemplates_ReturnsEveryGeneratedFile()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);
        var template = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Files", "create-vm.json"));

        var result = await interop.Decompile(template);

        result.error.Should().BeNull();
        result.entrypoint.Should().Be("main.bicep");
        result.files.Should().HaveCount(4);
        result.files!.Keys.Should().BeEquivalentTo("main.bicep", "nested_newVnet.bicep", "nested_storage.bicep", "nested_metadata.bicep");
        var entrypointContents = result.files[result.entrypoint!];
        entrypointContents.Should().Contain("Microsoft.Compute/virtualMachines");
        entrypointContents.Should().Contain("vnetName: vnetName");
        entrypointContents.Should().Contain("'./nested_metadata.bicep'").And.Contain("innerVmName: vmName");
        result.files["nested_newVnet.bicep"].Should()
            .Contain("param vnetName string")
            .And.Contain("Microsoft.Network/virtualNetworks")
            .And.Contain("location: resourceGroup().location")
            .And.Contain("'./nested_storage.bicep'");
        result.files["nested_storage.bicep"].Should()
            .Contain("Microsoft.Storage/storageAccounts")
            .And.Contain("'hackathonstorage'");
        result.files["nested_metadata.bicep"].Should()
            .Contain("param innerVmName string")
            .And.Contain("output name string = innerVmName");

        foreach (var (path, content) in result.files)
        {
            path.Should().NotContain("\\").And.NotContain(":").And.NotStartWith("/");
            path.Split('/').Should().NotContain("..");
            foreach (Match module in Regex.Matches(content, @"(?m)^module\s+\w+\s+'([^']+)'"))
            {
                var moduleUri = IOUri.FromFilePath($"/{path}").Resolve(module.Groups[1].Value);
                result.files.Should().ContainKey(moduleUri.GetPathRelativeTo(IOUri.FromFilePath("/")));
            }
        }

        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        serialized.RootElement.TryGetProperty("bicepFile", out _).Should().BeFalse();
        serialized.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().BeEquivalentTo("error", "entrypoint", "files");
        serialized.RootElement.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
        serialized.RootElement.GetProperty("entrypoint").GetString().Should().Be("main.bicep");
        serialized.RootElement.GetProperty("files").EnumerateObject()
            .ToDictionary(file => file.Name, file => file.Value.GetString())
            .Should().BeEquivalentTo(result.files);
        jsRuntime.LoadedPaths.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("{}")]
    public async Task Decompile_WithInvalidTemplate_ReturnsOnlyError(string template)
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var result = await interop.Decompile(template);

        result.error.Should().NotBeNullOrWhiteSpace();
        result.entrypoint.Should().BeNull();
        result.files.Should().BeNull();

        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        serialized.RootElement.GetProperty("error").GetString().Should().Be(result.error);
        serialized.RootElement.TryGetProperty("bicepFile", out _).Should().BeFalse();
        serialized.RootElement.GetProperty("entrypoint").ValueKind.Should().Be(JsonValueKind.Null);
        serialized.RootElement.GetProperty("files").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [TestMethod]
    public async Task Decompile_WithInvalidOuterScopedTemplate_DoesNotReturnPartialFiles()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);
        var template = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Files", "create-vm.json")))!;
        var nestedTemplate = template["resources"]![1]!["properties"]!["template"]!;
        nestedTemplate["parameters"] = JsonNode.Parse("""{"unexpected": {"type": "string"}}""");

        var result = await interop.Decompile(template.ToJsonString());

        result.error.Should().Contain("Outer-scoped nested templates cannot contain parameters");
        result.entrypoint.Should().BeNull();
        result.files.Should().BeNull();
        jsRuntime.LoadedPaths.Should().BeEmpty();
    }

    private static ServiceProvider CreateServiceProvider(IFileExplorer fileExplorer)
    {
        var services = new ServiceCollection();
        services.AddBicepWasm();
        services.AddSingleton(fileExplorer);

        return services.BuildServiceProvider();
    }

    private sealed class MockJsRuntime(IReadOnlyDictionary<string, string> files)
    {
        private readonly List<string> loadedPaths = [];

        public IReadOnlyList<string> LoadedPaths => this.loadedPaths;

        public Task<string?> LoadQuickstart(string filePath)
        {
            this.loadedPaths.Add(filePath);
            files.TryGetValue(filePath, out var contents);

            return Task.FromResult(contents);
        }
    }
}
