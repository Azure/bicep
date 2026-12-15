// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Text.RegularExpressions;
using Bicep.Decompiler;
using Bicep.IO.Abstraction;
using Bicep.Wasm.LanguageServer;
using Microsoft.JSInterop;

namespace Bicep.Wasm
{
    public partial class Interop
    {
        private const string MainBicepFilePath = "/main.bicep";
        private const string WorkspaceRootPath = SetWorkspaceFilesHandler.WorkspaceRootPath;

        public record DecompileResult(string? error, string? entrypoint, IReadOnlyDictionary<string, string>? files);

        private readonly Func<string, Task<string?>> loadQuickstartsFile;
        private readonly IServiceProvider serviceProvider;

        public Interop(Func<string, Task<string?>> loadQuickstartsFile, IServiceProvider serviceProvider)
        {
            this.loadQuickstartsFile = loadQuickstartsFile;
            this.serviceProvider = serviceProvider;
        }

        [JSInvokable]
        public async Task<DecompileResult> Decompile(string jsonContent)
        {
            using var serviceScope = serviceProvider.CreateScope();
            var decompiler = serviceScope.ServiceProvider.GetRequiredService<BicepDecompiler>();

            try
            {
                var (entrypointUri, filesToSave) = await decompiler.Decompile(IOUri.FromFilePath(MainBicepFilePath), jsonContent);
                var rootUri = entrypointUri.Resolve(".");
                var entrypoint = entrypointUri.GetPathRelativeTo(rootUri);
                var files = filesToSave.ToDictionary(
                    file => file.Key.GetPathRelativeTo(rootUri),
                    file => file.Value,
                    StringComparer.Ordinal);

                return new DecompileResult(null, entrypoint, files);
            }
            catch (Exception exception)
            {
                return new DecompileResult(exception.Message, null, null);
            }
        }

        [JSInvokable]
        public async Task<IReadOnlyDictionary<string, string>> LoadSample(string path, string content)
        {
            var uri = SetWorkspaceFilesHandler.GetWorkspaceFileUri(path);
            var files = new Dictionary<string, string> { [path] = content };
            await LoadSampleFiles(uri, content, [uri], files);
            return files;
        }

        private async Task LoadSampleFiles(IOUri sourceFileUri, string sourceContent, HashSet<IOUri> loadedUris, Dictionary<string, string> files)
        {
            var directoryUri = sourceFileUri.Resolve(".");
            while (directoryUri.Path.StartsWith(WorkspaceRootPath, StringComparison.Ordinal))
            {
                var configUri = directoryUri.Resolve("bicepconfig.json");
                var configPath = configUri.Path[WorkspaceRootPath.Length..];
                if (loadedUris.Add(configUri))
                {
                    var configContent = await loadQuickstartsFile(configPath);
                    if (configContent is not null)
                    {
                        files[configPath] = configContent;
                    }
                }
                directoryUri = directoryUri.Resolve("..");
            }

            var referencedPaths = GetLocalModulePaths(sourceContent).Concat(GetFileContentPathRegex().Matches(sourceContent)
                .Select(match => match.Groups["path"].Value));
            foreach (var modulePath in referencedPaths)
            {
                var moduleUri = sourceFileUri.Resolve(modulePath);

                if (!moduleUri.Path.StartsWith(WorkspaceRootPath, StringComparison.Ordinal) ||
                    !loadedUris.Add(moduleUri))
                {
                    continue;
                }

                var modulePathRelative = moduleUri.Path[WorkspaceRootPath.Length..];
                var moduleContents = await loadQuickstartsFile(modulePathRelative);
                if (moduleContents is null)
                {
                    continue;
                }

                files[modulePathRelative] = moduleContents;
                if (moduleUri.Path.EndsWith(".bicep", StringComparison.Ordinal))
                {
                    await LoadSampleFiles(moduleUri, moduleContents, loadedUris, files);
                }
            }
        }

        private static IEnumerable<string> GetLocalModulePaths(string sourceContent)
            => GetModulePathRegex().Matches(sourceContent)
                .Select(match => match.Groups["path"].Value)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Where(path => !HasAbsoluteSchemePrefix(path));

        private static bool HasAbsoluteSchemePrefix(string path) => GetAbsoluteSchemePrefixRegex().IsMatch(path);

        [GeneratedRegex("^\\s*module\\s+\\w+\\s+'(?<path>[^']+)'", RegexOptions.Multiline)]
        private static partial Regex GetModulePathRegex();

        [GeneratedRegex(@"\b(?:loadTextContent|loadJsonContent|loadYamlContent|loadFileAsBase64)\(\s*'(?<path>[^']+)'")]
        private static partial Regex GetFileContentPathRegex();

        [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:")]
        private static partial Regex GetAbsoluteSchemePrefixRegex();
    }
}
