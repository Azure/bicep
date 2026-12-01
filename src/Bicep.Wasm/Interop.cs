// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Text.Json;
using System.Text.RegularExpressions;
using Bicep.Core;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Highlighting;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Text;
using Bicep.Decompiler;
using Bicep.IO.Abstraction;
using Bicep.Wasm.LanguageHelpers;
using Microsoft.JSInterop;

namespace Bicep.Wasm
{
    public partial class Interop
    {
        private const string MainBicepFilePath = "/main.bicep";
        private const string WorkspaceRootPath = "/workspace/";

        public record Workspace(IReadOnlyDictionary<string, string> files, string entryPoint);

        public record DecompileResult(string? error, string? entrypoint, IReadOnlyDictionary<string, string>? files);

        public record CompileResult(string template, object diagnostics, string? error = null);

        private readonly Func<string, Task<string?>> loadQuickstartsFile;
        private readonly IServiceProvider serviceProvider;
        private readonly SemaphoreSlim compilationLock = new(1, 1);
        private string? cachedWorkspaceJson;
        private readonly HashSet<IOUri> workspaceFileUris = [];
        private Compilation? cachedCompilation;

        public Interop(Func<string, Task<string?>> loadQuickstartsFile, IServiceProvider serviceProvider)
        {
            this.loadQuickstartsFile = loadQuickstartsFile;
            this.serviceProvider = serviceProvider;
        }

        [JSInvokable]
        public async Task<CompileResult> CompileAndEmitDiagnostics(string workspaceJson)
        {
            await compilationLock.WaitAsync();

            try
            {
                var compilation = await GetCompilation(workspaceJson);
                var emitter = new TemplateEmitter(compilation.GetEntrypointSemanticModel());

                var stringWriter = new StringWriter();
                var emitResult = emitter.Emit(stringWriter);
                var diagnostics = compilation.GetAllDiagnosticsByBicepFile()
                    .OrderBy(pair => pair.Key.FileHandle.Uri.Path, StringComparer.Ordinal)
                    .SelectMany(pair => pair.Value.Select(d => ToMonacoDiagnostic(d, pair.Key)))
                    .ToArray();

                if (emitResult.Status != EmitStatus.Failed)
                {
                    // compilation was successful or had warnings - return the compiled template
                    return new(stringWriter.ToString(), diagnostics);
                }

                // compilation failed
                return new("Compilation failed!", diagnostics);
            }
            catch (Exception exception)
            {
                return new(string.Empty, Enumerable.Empty<object>(), exception.Message);
            }
            finally
            {
                compilationLock.Release();
            }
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
        public object GetSemanticTokensLegend()
        {
            var tokenTypes = Enum.GetValues(typeof(SemanticTokenType)).Cast<SemanticTokenType>();
            var tokenStrings = tokenTypes.OrderBy(t => (int)t).Select(t => t.ToString().ToLowerInvariant());

            return new
            {
                tokenModifiers = new string[] { },
                tokenTypes = tokenStrings.ToArray(),
            };
        }

        [JSInvokable]
        public async Task<object> GetSemanticTokens(string workspaceJson)
        {
            await compilationLock.WaitAsync();

            try
            {
                var compilation = await GetCompilation(workspaceJson);
                var tokens = GetTokenPositions(compilation.GetEntrypointSemanticModel());

                var data = new List<int>();
                TokenPosition? prevToken = null;
                foreach (var token in tokens)
                {
                    if (prevToken == null)
                    {
                        data.Add(token.Line);
                        data.Add(token.Character);
                        data.Add(token.Length);
                    }
                    else if (prevToken.Line != token.Line)
                    {
                        data.Add(token.Line - prevToken.Line);
                        data.Add(token.Character);
                        data.Add(token.Length);
                    }
                    else
                    {
                        data.Add(0);
                        data.Add(token.Character - prevToken.Character);
                        data.Add(token.Length);
                    }

                    data.Add((int)token.TokenType);
                    data.Add(0);

                    prevToken = token;
                }

                return new
                {
                    data = data.ToArray(),
                };
            }
            finally
            {
                compilationLock.Release();
            }
        }

        private async Task<Compilation> GetCompilation(string workspaceJson)
        {
            if (cachedCompilation is not null && cachedWorkspaceJson == workspaceJson)
            {
                return cachedCompilation;
            }

            using var serviceScope = serviceProvider.CreateScope();
            var compiler = serviceScope.ServiceProvider.GetRequiredService<BicepCompiler>();
            var fileExplorer = serviceScope.ServiceProvider.GetRequiredService<IFileExplorer>();
            cachedCompilation = null;

            var workspace = JsonSerializer.Deserialize<Workspace>(workspaceJson)
                ?? throw new ArgumentException("Expected a Bicep workspace.");
            if (!workspace.entryPoint.EndsWith(".bicep", StringComparison.Ordinal) ||
                !workspace.files.ContainsKey(workspace.entryPoint))
            {
                throw new ArgumentException("The Bicep entry point is missing from the workspace.");
            }
            foreach (var uri in workspaceFileUris)
            {
                fileExplorer.GetFile(uri).Delete();
            }
            workspaceFileUris.Clear();
            foreach (var (path, content) in workspace.files)
            {
                var uri = GetWorkspaceFileUri(path);
                var file = fileExplorer.GetFile(uri);
                file.GetParent().EnsureExists();
                await file.WriteAllTextAsync(content);
                workspaceFileUris.Add(uri);
            }
            serviceScope.ServiceProvider.GetRequiredService<IBicepConfigurationManager>().InvalidateAll();
            var auxiliaryFileCache = serviceScope.ServiceProvider.GetRequiredService<IAuxiliaryFileCache>();
            foreach (var uri in auxiliaryFileCache.Keys.Where(uri => uri.Path.StartsWith(WorkspaceRootPath, StringComparison.Ordinal)))
            {
                auxiliaryFileCache.TryRemove(uri);
            }

            cachedCompilation = await compiler.CreateCompilation(GetWorkspaceFileUri(workspace.entryPoint));
            cachedWorkspaceJson = workspaceJson;

            return cachedCompilation;
        }

        [JSInvokable]
        public async Task<IReadOnlyDictionary<string, string>> LoadSample(string path, string content)
        {
            var uri = GetWorkspaceFileUri(path);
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

        private static IOUri GetWorkspaceFileUri(string path)
        {
            var uri = IOUri.FromFilePath(WorkspaceRootPath).Resolve(path);
            if (path.Contains('\\') || path.Contains(':') || path.Contains('?') || path.Contains('#') ||
                path.Split('/').Any(segment => segment is "" or "." or "..") ||
                !uri.Path.StartsWith(WorkspaceRootPath, StringComparison.Ordinal))
            {
                throw new ArgumentException($"File path '{path}' is outside the playground workspace.");
            }
            return uri;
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

        private static object ToMonacoDiagnostic(IDiagnostic diagnostic, BicepSourceFile sourceFile)
        {
            var sourcePath = sourceFile.FileHandle.Uri.Path;
            if (!sourcePath.StartsWith(WorkspaceRootPath, StringComparison.Ordinal))
            {
                // Remote module files have no editable tab.
                return new
                {
                    code = diagnostic.Code,
                    message = $"{sourcePath}: {diagnostic.Message}",
                    severity = ToMonacoSeverity(diagnostic.Level),
                    startLineNumber = 1,
                    startColumn = 1,
                    endLineNumber = 1,
                    endColumn = 1,
                };
            }

            var lineStarts = sourceFile.LineStarts;
            var (startLine, startChar) = TextCoordinateConverter.GetPosition(lineStarts, diagnostic.Span.Position);
            var (endLine, endChar) = TextCoordinateConverter.GetPosition(lineStarts, diagnostic.GetEndPosition());

            return new
            {
                filePath = sourcePath[WorkspaceRootPath.Length..],
                code = diagnostic.Code,
                message = diagnostic.Message,
                severity = ToMonacoSeverity(diagnostic.Level),
                startLineNumber = startLine + 1,
                startColumn = startChar + 1,
                endLineNumber = endLine + 1,
                endColumn = endChar + 1,
            };
        }

        private static int ToMonacoSeverity(DiagnosticLevel level)
            => level switch
            {
                DiagnosticLevel.Info => 2,
                DiagnosticLevel.Warning => 4,
                DiagnosticLevel.Error => 8,
                _ => throw new ArgumentException($"Unrecognized level {level}"),
            };


        private static IEnumerable<TokenPosition> GetTokenPositions(SemanticModel model)
        {
            var tokens = SemanticTokenVisitor.Build(model);

            // the builder is fussy about ordering. tokens are visited out of order, we need to call build after visiting everything
            foreach (var (positionable, tokenType) in tokens.OrderBy(t => t.Positionable.GetPosition()))
            {
                var tokenRanges = positionable.ToRangeSpanningLines(model.SourceFile.LineStarts);
                foreach (var tokenRange in tokenRanges)
                {
                    yield return new(tokenRange.Start.Line, tokenRange.Start.Character, tokenRange.End.Character - tokenRange.Start.Character, tokenType);
                }
            }
        }
    }
}
