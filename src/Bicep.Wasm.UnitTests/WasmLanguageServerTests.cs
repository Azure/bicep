// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.IO.Abstractions.TestingHelpers;
using System.Text.Json.Nodes;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.UnitTests.Utils;
using Bicep.Wasm.LanguageServer;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using static Bicep.Core.UnitTests.Utils.RegistryHelper;

namespace Bicep.Wasm.UnitTests;

[TestClass]
public class WasmLanguageServerTests
{
    private const string MainUri = "file:///workspace/main.bicep";
    private const string ChildUri = "file:///workspace/child.bicep";

    [TestMethod]
    public async Task Open_documents_compile_together_and_closing_a_removed_module_fails_the_entry_point()
    {
        await using var client = await TestClient.StartAsync();
        var files = new Dictionary<string, string>
        {
            ["main.bicep"] = "module child './child.bicep' = { name: 'child' }",
            ["child.bicep"] = "output name string = 'original'",
        };
        client.SetWorkspaceFiles(files);
        client.Open(MainUri, files["main.bicep"]);
        client.Open(ChildUri, files["child.bicep"]);

        (await client.GetTemplateAsync(MainUri)).Should().Contain("original");

        client.Change(ChildUri, 2, "output name string =\n  missing");
        (await client.GetTemplateAsync(MainUri)).Should().BeNull();
        (await client.WaitForDiagnosticsAsync(ChildUri, diagnostics => diagnostics.Count > 0))
            .Should().Contain(diagnostic => diagnostic!["range"]!["start"]!["line"]!.GetValue<int>() == 1);

        client.Change(ChildUri, 3, "output name string = 'edited'");
        (await client.GetTemplateAsync(MainUri)).Should().Contain("edited").And.NotContain("original");

        // The playground closes a removed document before mirroring its deletion.
        files.Remove("child.bicep");
        client.Close(ChildUri);
        client.SetWorkspaceFiles(files);
        (await client.GetTemplateAsync(MainUri)).Should().BeNull();
    }

    [TestMethod]
    public async Task Mirrored_configuration_and_auxiliary_files_apply_to_open_documents()
    {
        await using var client = await TestClient.StartAsync();
        var files = new Dictionary<string, string>
        {
            ["main.bicep"] = "assert check = true\noutput text string = loadTextContent('./message.txt')",
            ["message.txt"] = "first",
            ["bicepconfig.json"] = """{"experimentalFeaturesEnabled":{"assertions":true}}""",
        };
        client.SetWorkspaceFiles(files);
        client.Open(MainUri, files["main.bicep"]);

        (await client.GetTemplateAsync(MainUri)).Should().Contain("\"asserts\"").And.Contain("first");

        files["message.txt"] = "updated";
        client.SetWorkspaceFiles(files);
        (await client.GetTemplateAsync(MainUri)).Should().Contain("updated").And.NotContain("first");

        files["bicepconfig.json"] = """{"experimentalFeaturesEnabled":{"assertions":false}}""";
        client.SetWorkspaceFiles(files);
        (await client.GetTemplateAsync(MainUri)).Should().BeNull();
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("{invalid")]
    public async Task Mirrored_configuration_edits_refresh_configuration_diagnostics(string invalidConfiguration)
    {
        const string configUri = "file:///workspace/bicepconfig.json";
        await using var client = await TestClient.StartAsync();
        var files = new Dictionary<string, string>
        {
            ["main.bicep"] = "output name string = 'test'",
            ["bicepconfig.json"] = invalidConfiguration,
        };
        client.SetWorkspaceFiles(files);
        client.Open(MainUri, files["main.bicep"]);
        client.Open(configUri, invalidConfiguration, "json");
        await client.WaitForDiagnosticsAsync(configUri, diagnostics =>
            diagnostics.Any(diagnostic => diagnostic!["code"]!.GetValue<string>() == "BCP271"));
        (await client.GetTemplateAsync(MainUri)).Should().BeNull();

        files["bicepconfig.json"] = """{"experimentalFeaturesEnabled":{"symbolicNameCodegen":true}}""";
        client.Change(configUri, 2, files["bicepconfig.json"]);
        client.SetWorkspaceFiles(files);

        await client.WaitForDiagnosticsAsync(configUri, diagnostics => diagnostics.Count == 0);
        (await client.GetTemplateAsync(MainUri)).Should().NotBeNull();

        files["bicepconfig.json"] = invalidConfiguration;
        client.Change(configUri, 3, invalidConfiguration);
        client.SetWorkspaceFiles(files);

        await client.WaitForDiagnosticsAsync(configUri, diagnostics =>
            diagnostics.Any(diagnostic => diagnostic!["code"]!.GetValue<string>() == "BCP271"));
        (await client.GetTemplateAsync(MainUri)).Should().BeNull();
    }

    [TestMethod]
    public async Task Adding_a_missing_module_recompiles_the_documents_that_reference_it()
    {
        await using var client = await TestClient.StartAsync();
        var files = new Dictionary<string, string>
        {
            ["main.bicep"] = "module child './child.bicep' = { name: 'child' }",
        };
        client.SetWorkspaceFiles(files);
        client.Open(MainUri, files["main.bicep"]);
        (await client.GetTemplateAsync(MainUri)).Should().BeNull();

        files["child.bicep"] = "output name string = 'added'";
        client.SetWorkspaceFiles(files);

        (await client.GetTemplateAsync(MainUri)).Should().Contain("Microsoft.Resources/deployments");
    }

    [TestMethod]
    public async Task Remote_modules_are_restored_without_blocking_the_server()
    {
        var clientFactory = await RegistryHelper.CreateMockRegistryClientWithPublishedModulesAsync(
            new MockFileSystem(),
            new ModuleToPublish("br:mcr.microsoft.com/bicep/test/module:v1", "output name string = 'from-registry'"));
        await using var client = await TestClient.StartAsync(services => services.AddSingleton(clientFactory));

        client.Open(MainUri, """
            module remote 'br:mcr.microsoft.com/bicep/test/module:v1' = {
              name: 'remote'
            }

            output remoteName string = remote.outputs.name
            """);

        // Restoration completes asynchronously and then refreshes the compilation.
        string? template = null;
        for (var attempt = 0; attempt < 100 && template is null; attempt++)
        {
            template = await client.GetTemplateAsync(MainUri);
            await Task.Delay(100);
        }

        template.Should().Contain("from-registry");
    }

    [TestMethod]
    [DataRow("../outside.bicep")]
    [DataRow("/absolute.bicep")]
    [DataRow("module.bicep#fragment")]
    [DataRow("C:/drive.bicep")]
    public void Workspace_file_paths_must_stay_inside_the_workspace(string path)
    {
        FluentActions.Invoking(() => SetWorkspaceFilesHandler.GetWorkspaceFileUri(path))
            .Should().Throw<ArgumentException>();
    }

    private sealed class TestClient : IAsyncDisposable
    {
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> pendingRequests = new();
        private readonly ConcurrentDictionary<string, JsonArray> diagnostics = new();
        private readonly WasmLanguageServer server;
        private readonly Task runTask;
        private int nextRequestId;

        private TestClient(Action<IServiceCollection>? configureServices)
        {
            server = new WasmLanguageServer(HandleServerMessage, configureServices);
            runTask = server.RunAsync();
        }

        public static async Task<TestClient> StartAsync(Action<IServiceCollection>? configureServices = null)
        {
            var client = new TestClient(configureServices);
            await client.RequestAsync("initialize", new JsonObject
            {
                ["processId"] = null,
                ["rootUri"] = null,
                ["capabilities"] = new JsonObject(),
            });
            client.Notify("initialized", new JsonObject());

            return client;
        }

        public void SetWorkspaceFiles(IReadOnlyDictionary<string, string> files)
            => Notify(SetWorkspaceFilesHandler.MethodName, new JsonObject
            {
                ["files"] = new JsonObject(files.Select(file => KeyValuePair.Create<string, JsonNode?>(file.Key, file.Value))),
            });

        public void Open(string uri, string text, string languageId = "bicep")
            => Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = languageId, ["version"] = 1, ["text"] = text },
            });

        public void Change(string uri, int version, string text)
            => Notify("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = version },
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
            });

        public void Close(string uri)
            => Notify("textDocument/didClose", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri } });

        public async Task<string?> GetTemplateAsync(string uri)
        {
            var result = await RequestAsync("bicep/getDeploymentData", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
            });

            return result?["templateJson"]?.GetValue<string>();
        }

        public async Task<JsonArray> WaitForDiagnosticsAsync(string uri, Func<JsonArray, bool> predicate)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (diagnostics.TryGetValue(uri, out var current) && predicate(current))
                {
                    return current;
                }

                await Task.Delay(50);
            }

            throw new TimeoutException($"Timed out waiting for diagnostics for {uri}.");
        }

        public async ValueTask DisposeAsync()
        {
            await server.DisposeAsync();
            try
            {
                await runTask.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // The server may fault while shutting down; the tests only assert on completed requests.
            }
        }

        private async Task<JsonNode?> RequestAsync(string method, JsonObject @params)
        {
            var id = Interlocked.Increment(ref nextRequestId);
            var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingRequests[id] = completion;
            server.SendMessage(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params }.ToJsonString());

            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        private void Notify(string method, JsonObject @params)
            => server.SendMessage(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = @params }.ToJsonString());

        private void HandleServerMessage(string json)
        {
            var message = JsonNode.Parse(json)!.AsObject();
            var method = message["method"]?.GetValue<string>();
            if (method is null)
            {
                if (pendingRequests.TryRemove(message["id"]!.GetValue<int>(), out var completion))
                {
                    if (message["error"] is { } error)
                    {
                        completion.SetException(new InvalidOperationException(error.ToJsonString()));
                    }
                    else
                    {
                        completion.SetResult(message["result"]?.DeepClone());
                    }
                }
            }
            else if (message["id"] is { } id)
            {
                // Acknowledge server requests such as capability registration.
                server.SendMessage(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = null }.ToJsonString());
            }
            else if (method == "textDocument/publishDiagnostics")
            {
                diagnostics[message["params"]!["uri"]!.GetValue<string>()] = message["params"]!["diagnostics"]!.AsArray();
            }
        }
    }
}
