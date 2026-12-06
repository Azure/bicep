// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using Bicep.Wasm.LanguageServer;

namespace Bicep.Wasm;

[SupportedOSPlatform("browser")]
public static partial class WorkerInterop
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<Interop> Interop = new(() =>
        new Interop(WorkerImports.LoadQuickstart, WasmServiceProvider.Create()));
    private static WasmLanguageServer? languageServer;

    [JSExport]
    public static string Ping(string value) => value;

    [JSExport]
    public static string ResetConsole() => JsonSerialize(Interop.Value.ResetConsole());

    [JSExport]
    public static string EvaluateConsole(string input, string sessionId) =>
        JsonSerialize(Interop.Value.EvaluateConsole(input, sessionId));

    [JSExport]
    public static async Task<string> LoadSample(string path, string content) =>
        JsonSerialize(await Interop.Value.LoadSample(path, content));

    [JSExport]
    public static async Task<string> Decompile(string content)
    {
        var result = await Interop.Value.Decompile(content);
        return JsonSerialize(result);
    }

    [JSExport]
    public static Task StartLanguageServer()
    {
        languageServer ??= new WasmLanguageServer(WorkerImports.SendLanguageServerMessage);
        return languageServer.RunAsync();
    }

    [JSExport]
    public static void SendLanguageServerMessage(string message)
    {
        if (languageServer is null)
        {
            throw new InvalidOperationException("The Bicep language server has not been started.");
        }

        languageServer.SendMessage(message);
    }

    private static string JsonSerialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);
}

[SupportedOSPlatform("browser")]
internal static partial class WorkerImports
{
    [JSImport("loadQuickstart", "bicepWorker")]
    public static partial Task<string?> LoadQuickstart(string filePath);

    [JSImport("sendLanguageServerMessage", "bicepWorker")]
    public static partial void SendLanguageServerMessage(string message);
}
