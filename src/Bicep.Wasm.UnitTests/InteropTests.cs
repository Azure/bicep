// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Abstractions.TestingHelpers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using static Bicep.Core.UnitTests.Utils.RegistryHelper;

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
    public async Task LoadSample_LoadsModulesRecursivelyWithoutChangingCompilerWorkspace()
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

        await interop.CompileAndEmitDiagnostics(SerializeWorkspace("output value string = 'unchanged'"));
        var files = await interop.LoadSample(
            "example/main.bicep",
            """
            module child './modules/child.bicep' = {
              name: 'child'
            }

            output childName string = child.outputs.name
            """);
        (await fileExplorer.GetFile(IOUri.FromFilePath("/workspace/main.bicep")).ReadAllTextAsync())
            .Should().Contain("unchanged");
        fileExplorer.GetFile(IOUri.FromFilePath("/workspace/example/modules/child.bicep")).Exists().Should().BeFalse();
        var result = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files, "example/main.bicep"));

        using var template = JsonDocument.Parse(result.template);
        template.RootElement.GetProperty("resources").GetArrayLength().Should().Be(1);
        jsRuntime.LoadedPaths.Where(path => path.EndsWith(".bicep", StringComparison.Ordinal)).Should().Equal(
            "example/modules/child.bicep",
            "example/shared/grandchild.bicep");
        fileExplorer.GetFile(IOUri.FromFilePath("/workspace/example/modules/child.bicep")).Exists().Should().BeTrue();
        fileExplorer.GetFile(IOUri.FromFilePath("/workspace/example/shared/grandchild.bicep")).Exists().Should().BeTrue();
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
    public async Task CompileWorkspace_UsesEditedModulesAndDoesNotRetainRemovedFiles()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);
        var files = new Dictionary<string, string>
        {
            ["main.bicep"] = "module child './child.bicep' = { name: 'child' }",
            ["child.bicep"] = "output name string = 'original'",
        };

        var original = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        original.error.Should().BeNull();
        original.template.Should().Contain("original");

        files["child.bicep"] = "output name string = 'edited'";
        var edited = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        edited.template.Should().Contain("edited").And.NotContain("original");

        files["child.bicep"] = "output name string =\n  missing";
        var invalid = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        var diagnostics = invalid.diagnostics.Should().BeAssignableTo<object[]>().Subject;
        diagnostics.Should().Contain(diagnostic =>
            GetProperty<string>(diagnostic, "filePath") == "child.bicep" &&
            GetProperty<int>(diagnostic, "startLineNumber") == 2);

        files["child.bicep"] = "output name string = 'valid again'";
        await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        files.Remove("child.bicep");
        var removed = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        removed.template.Should().Be("Compilation failed!");
        jsRuntime.LoadedPaths.Should().BeEmpty();
    }

    [TestMethod]
    public async Task LoadSample_ReturnsConfigurationAndAuxiliaryFiles_AndOnlyReloadsExplicitly()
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
        var files = new Dictionary<string, string>(await interop.LoadSample(entryPoint, content));
        files.Should().ContainKey("example/nested/child.bicep").WhoseValue.Should().Contain("downloaded");
        files.Should().ContainKey("example/nested/bicepconfig.json");
        files.Should().ContainKey("example/nested/message.txt").WhoseValue.Should().Be("sample text");
        var result = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files, entryPoint));
        result.template.Should().Contain("\"asserts\"").And.Contain("sample text");

        files["example/nested/child.bicep"] = "output name string = 'local override'";
        var overridden = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files, entryPoint));
        overridden.template.Should().Contain("local override");
        files.Remove("example/nested/child.bicep");
        var removed = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files, entryPoint));
        removed.template.Should().Be("Compilation failed!");
        jsRuntime.LoadedPaths.Should().Equal("example/nested/bicepconfig.json", "example/bicepconfig.json", "bicepconfig.json", "example/nested/child.bicep", "example/nested/message.txt");

        files = new Dictionary<string, string>(await interop.LoadSample(entryPoint, content));
        var reloaded = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files, entryPoint));
        reloaded.template.Should().Contain("downloaded").And.NotContain("local override");
    }

    [TestMethod]
    [DataRow("../outside.bicep")]
    [DataRow("/absolute.bicep")]
    [DataRow("module.bicep#fragment")]
    public async Task CompileWorkspace_RejectsInvalidFilePaths(string path)
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);
        var files = new Dictionary<string, string> { [path] = "" };

        var result = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files, path));

        result.error.Should().NotBeNullOrEmpty();
        result.template.Should().BeEmpty();
    }

    [TestMethod]
    public async Task CompileWorkspace_AppliesEditedConfigurationAndAuxiliaryFiles()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        using var serviceProvider = CreateServiceProvider(new InMemoryFileExplorer());
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);
        var files = new Dictionary<string, string>
        {
            ["main.bicep"] = "assert check = true\noutput text string = loadTextContent('./message.txt')",
            ["message.txt"] = "first",
            ["bicepconfig.json"] = """{"experimentalFeaturesEnabled":{"assertions":true}}""",
        };

        var enabled = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        enabled.error.Should().BeNull();
        enabled.template.Should().Contain("\"asserts\"").And.Contain("first");

        files["message.txt"] = "updated";
        var updated = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        updated.template.Should().Contain("updated").And.NotContain("first");

        files["bicepconfig.json"] = """{"experimentalFeaturesEnabled":{"assertions":false}}""";
        var disabled = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        disabled.template.Should().Be("Compilation failed!");

        files["bicepconfig.json"] = "{invalid";
        var invalid = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));
        invalid.template.Should().Be("Compilation failed!");
        jsRuntime.LoadedPaths.Should().BeEmpty();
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

    [TestMethod]
    public async Task CompileAndEmitDiagnostics_WithRemoteOciModule_RestoresModule()
    {
        var clientFactory = await RegistryHelper.CreateMockRegistryClientWithPublishedModulesAsync(
            new MockFileSystem(),
            new ModuleToPublish(
                "br:mcr.microsoft.com/bicep/test/module:v1",
                "output name string = 'from-registry'"));

        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        var fileExplorer = new InMemoryFileExplorer();
        using var serviceProvider = CreateServiceProvider(fileExplorer, clientFactory);
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var result = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(
            """
            module remote 'br:mcr.microsoft.com/bicep/test/module:v1' = {
              name: 'remote'
            }

            output remoteName string = remote.outputs.name
            """));

        using var template = JsonDocument.Parse(result.template);
        template.RootElement.GetProperty("resources").GetArrayLength().Should().Be(1);
    }

    [TestMethod]
    public async Task CompileAndEmitDiagnostics_WithEntrypointDiagnostic_MapsDiagnosticToEntrypointSpan()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        var fileExplorer = new InMemoryFileExplorer();
        using var serviceProvider = CreateServiceProvider(fileExplorer);
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var result = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(
            """
            var value = 'hello'
            output bad string = value.missing
            """));

        var diagnostic = result.diagnostics.Should().BeAssignableTo<object[]>().Subject.Should().ContainSingle().Subject;

        GetProperty<int>(diagnostic, "startLineNumber").Should().Be(2);
    }

    [TestMethod]
    public async Task CompileAndEmitDiagnostics_WithConcurrentRequests_DoesNotMixCompilationState()
    {
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        var fileExplorer = new InMemoryFileExplorer();
        using var serviceProvider = CreateServiceProvider(fileExplorer);
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var firstCompilation = interop.CompileAndEmitDiagnostics(SerializeWorkspace("output result string = 'first'"));
        var secondCompilation = interop.CompileAndEmitDiagnostics(SerializeWorkspace("output result string = 'second'"));

        var results = await Task.WhenAll(firstCompilation, secondCompilation);

        using var firstTemplate = JsonDocument.Parse(results[0].template);
        using var secondTemplate = JsonDocument.Parse(results[1].template);
        firstTemplate.RootElement
            .GetProperty("outputs")
            .GetProperty("result")
            .GetProperty("value")
            .GetString()
            .Should()
            .Be("first");
        secondTemplate.RootElement
            .GetProperty("outputs")
            .GetProperty("result")
            .GetProperty("value")
            .GetString()
            .Should()
            .Be("second");
    }

    [TestMethod]
    public async Task CompileWorkspace_WithDifferentEntryPoint_DoesNotReuseCachedCompilation()
    {
        const string source = """
            module child './modules/child.bicep' = {
              name: 'child'
            }

            output childName string = child.outputs.name
            """;
        var files = new Dictionary<string, string>
        {
            ["main.bicep"] = source,
            ["example/main.bicep"] = source,
            ["example/modules/child.bicep"] = "output name string = 'from-child'",
        };
        var jsRuntime = new MockJsRuntime(new Dictionary<string, string>());
        var fileExplorer = new InMemoryFileExplorer();
        using var serviceProvider = CreateServiceProvider(fileExplorer);
        var interop = new Interop(jsRuntime.LoadQuickstart, serviceProvider);

        var quickstartResult = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files, "example/main.bicep"));
        var standaloneResult = await interop.CompileAndEmitDiagnostics(SerializeWorkspace(files));

        using var quickstartTemplate = JsonDocument.Parse(quickstartResult.template);
        quickstartTemplate.RootElement.GetProperty("resources").GetArrayLength().Should().Be(1);
        standaloneResult.template.Should().Be("Compilation failed!");
        standaloneResult.diagnostics.Should().BeAssignableTo<object[]>().Subject.Should().NotBeEmpty();
        jsRuntime.LoadedPaths.Should().BeEmpty();
    }

    private static string SerializeWorkspace(string content)
        => SerializeWorkspace(new Dictionary<string, string> { ["main.bicep"] = content });

    private static string SerializeWorkspace(IReadOnlyDictionary<string, string> files, string entryPoint = "main.bicep")
        => JsonSerializer.Serialize(new Interop.Workspace(files, entryPoint));

    private static ServiceProvider CreateServiceProvider(IFileExplorer fileExplorer, IContainerRegistryClientFactory? clientFactory = null)
    {
        var services = new ServiceCollection();


        if (clientFactory is not null)
        {
            services.AddSingleton(clientFactory);
        }

        services.AddBicepWasm();
        services.AddSingleton(fileExplorer);

        return services.BuildServiceProvider();
    }

    private static T GetProperty<T>(object @object, string propertyName)
        => (T)@object.GetType().GetProperty(propertyName)!.GetValue(@object)!;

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
