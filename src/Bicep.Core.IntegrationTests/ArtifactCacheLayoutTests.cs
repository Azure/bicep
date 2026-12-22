// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text.Json;
using Bicep.Core.Artifacts.Codecs;
using Bicep.Core.Artifacts.Packages;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Features;
using Bicep.Core.Samples;
using Bicep.IO.Abstraction;
using Bicep.Testing;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.IntegrationTests;

/// <summary>
/// Pins the on-disk layout of the artifact cache. Older Bicep versions on the same machine read and write the same
/// cache, so these paths must not change.
/// </summary>
[TestClass]
public class ArtifactCacheLayoutTests
{
    private const string TemplateSpecId = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/Test-RG/providers/Microsoft.Resources/templateSpecs/Test-TS/versions/V1.0";

    private const string TemplateSpecContent = """
        {
          "id": "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/Test-RG/providers/Microsoft.Resources/templateSpecs/Test-TS/versions/V1.0",
          "properties": {
            "mainTemplate": {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "contentVersion": "1.0.0.0",
              "resources": []
            }
          }
        }
        """;

    private readonly TestExternalArtifactManager artifactManager = new();

    [TestMethod]
    [DataRow("extension './local.tgz'")]
    [DataRow("extension 'br:mcr.microsoft.com/bicep/extensions/remote/v1:1.2.3'")]
    [DataRow("module registry 'br:mockregistry.io/test/module:v1' = {}")]
    [DataRow("module spec 'ts:00000000-0000-0000-0000-000000000000/Test-RG/Test-TS:V1.0' = {}")]
    public async Task Compile_InvalidCacheEnvironmentVariable_ReportsErrorWithoutWritingToDefaultCache(string source)
    {
        var compiler = this.CreateCompiler();
        var homeUri = compiler.FileSet.GetUri("home");
        var environment = (FakeEnvironment.Default with { HomeDirectory = homeUri.GetFilePath() })
            .WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, "relative/cache"));
        compiler.ConfigureServices(services => services.AddSingleton<IEnvironment>(environment));
        var localPackage = await LocalExtensionArtifactCodec.Encode(new ExtensionArtifactPackage(
            MockExtensionFactory.CreateMockExtWithNoConfigType("local").TypesTgzData, []));

        var result = await compiler.Compile(
            ("main.bicep", source),
            ("local.tgz", localPackage));

        result.Diagnostics.Where(x => x.Level == DiagnosticLevel.Error)
            .Should().NotBeEmpty().And.OnlyContain(x => x.Code == "BCP469");
        compiler.GetService<BicepEnvironmentSettings>().ArtifactCacheDirectory.IsSuccess(out var cacheDirectory).Should().BeFalse();
        cacheDirectory.Should().BeNull();
        compiler.FileSet.FileExplorer.GetDirectory(homeUri).GetDirectory(".bicep").Exists().Should().BeFalse();
    }

    [TestMethod]
    public async Task Compile_UnresolvableHomeDirectory_ReportsErrorWithoutWritingToRootCache()
    {
        var compiler = this.CreateCompiler()
            .ConfigureServices(services => services.ReplaceSingleton<IEnvironment>(FakeEnvironment.Default with { HomeDirectory = "" }));

        var result = await compiler.Compile("module registry 'br:mockregistry.io/test/module:v1' = {}");

        result.Diagnostics.Where(x => x.Level == DiagnosticLevel.Error)
            .Should().NotBeEmpty().And.OnlyContain(x => x.Code == "BCP477");
        compiler.GetService<BicepEnvironmentSettings>().ArtifactCacheDirectory.IsSuccess().Should().BeFalse();
        compiler.FileSet.FileExplorer.GetDirectory(IOUri.FromFilePath("/.bicep")).Exists().Should().BeFalse();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Compile_RemovedCacheSettings_UsesProcessCacheForAllArtifactKinds(bool setEnvironmentVariable)
    {
        var compiler = this.CreateCompiler();
        var homePath = compiler.FileSet.GetUri("home").GetFilePath();
        var environmentCachePath = compiler.FileSet.GetUri("process-cache").GetFilePath();
        var repositoryCacheUri = compiler.FileSet.GetUri("repository-cache");
        var baseCacheUri = compiler.FileSet.GetUri("base-cache");
        var environment = (FakeEnvironment.Default with { HomeDirectory = homePath })
            .WithVariables((BicepEnvironmentVariables.ArtifactCacheDir, setEnvironmentVariable ? environmentCachePath : null));
        compiler.ConfigureServices(services => services.AddSingleton<IEnvironment>(environment));

        var architecture = SupportedArchitectures.TryGetCurrent() ??
            throw new AssertInconclusiveException("Extension binaries are not supported on this platform.");
        var binary = BinaryData.FromString("test extension binary");
        var localPackage = await LocalExtensionArtifactCodec.Encode(new ExtensionArtifactPackage(
            MockExtensionFactory.CreateMockExtWithNoConfigType("local").TypesTgzData, [new(architecture, binary)]));
        var remoteExtension = MockExtensionFactory.CreateMockExtWithNoConfigType("remote");
        await this.artifactManager.PublishExtension(remoteExtension);
        await this.artifactManager.PublishRegistryModule("br:mockregistry.io/test/module:v1", "output value string = 'test'");
        this.artifactManager.UpsertTemplateSpec(TemplateSpecId, TemplateSpecContent);

        var result = await compiler.Compile(
            ("main.bicep", $$"""
                extension './local.tgz'
                extension '{{remoteExtension.ExtensionRepoReference}}'
                module registry 'br:mockregistry.io/test/module:v1' = {}
                module spec 'ts:00000000-0000-0000-0000-000000000000/Test-RG/Test-TS:V1.0' = {}
                """),
            ("local.tgz", localPackage),
            ("bicepconfig.json", $$"""
                {
                  "extends": "./base.json",
                  "cacheRootDirectory": {{JsonSerializer.Serialize(repositoryCacheUri.GetFilePath())}}
                }
                """),
            ("base.json", $$"""{ "cacheRootDirectory": {{JsonSerializer.Serialize(baseCacheUri.GetFilePath())}} }"""));

        result.Diagnostics.Where(x => x.Level == DiagnosticLevel.Error).Should().BeEmpty();
        result.Diagnostics.Count(x => x.Code == "BCP476").Should().Be(2);
        var cacheRoot = GetCacheRoot(compiler);
        var expectedCacheUri = IOUri.FromFilePath(setEnvironmentVariable ? environmentCachePath : Path.Combine(homePath, ".bicep"));
        cacheRoot.Uri.Should().Be(compiler.FileSet.FileExplorer.GetDirectory(expectedCacheUri).Uri);

        var localDigest = $"sha256_{Convert.ToHexString(SHA256.HashData(localPackage.ToArray())).ToLowerInvariant()}";
        cacheRoot.GetFile($"local/{localDigest}/extension.bin").TryReadBinaryData().Unwrap().ToArray().Should().Equal(binary.ToArray());
        GetCachedFiles(compiler).Should().Contain([
            $"local/{localDigest}/types.tgz",
            "br/mockregistry.io/test$module/v1$/main.json",
            "br/mcr.microsoft.com/bicep$extensions$remote$v1/1.2.3$/types.tgz",
            "ts/00000000-0000-0000-0000-000000000000/test-rg/test-ts/v1.0/main.json",
        ]);
        compiler.FileSet.FileExplorer.GetDirectory(repositoryCacheUri).Exists().Should().BeFalse();
        compiler.FileSet.FileExplorer.GetDirectory(baseCacheUri).Exists().Should().BeFalse();
    }

    [TestMethod]
    public async Task Restored_artifacts_are_cached_at_the_expected_paths()
    {
        var compiler = this.CreateCompiler();
        var remoteExtension = MockExtensionFactory.CreateMockExtWithNoConfigType("foo");
        var localExtensionPackage = await LocalExtensionArtifactCodec.Encode(new ExtensionArtifactPackage(MockExtensionFactory.CreateMockExtWithNoConfigType("bar").TypesTgzData, []));

        await this.artifactManager.PublishRegistryModules(
            new("br:mockregistry.io/test/module1:v1", "output o string = 'v1'", WithSource: true),
            new("br:mockregistry.io/test/module1:Mixed_Tag", "output o string = 'mixed'"),
            new("br:MockRegistry.IO/test/casing:v1", "output o string = 'casing'"),
            new("br:localhost:5000/test/app:v1", "output o string = 'port'"),
            new("br:mockregistry.io/test/nested/deep/mod:v1", "output o string = 'nested'"));
        await this.artifactManager.PublishExtension(remoteExtension);
        this.artifactManager.UpsertTemplateSpec(TemplateSpecId, TemplateSpecContent);

        var result = await compiler.Compile(
            ("main.bicep", $$"""
                extension '{{remoteExtension.ExtensionRepoReference}}'
                extension './local.tgz'

                module tagged 'br:mockregistry.io/test/module1:v1' = {}
                module mixedTag 'br:mockregistry.io/test/module1:Mixed_Tag' = {}
                module mixedCaseRegistry 'br:MockRegistry.IO/test/casing:v1' = {}
                module port 'br:localhost:5000/test/app:v1' = {}
                module nested 'br:mockregistry.io/test/nested/deep/mod:v1' = {}
                module spec 'ts:00000000-0000-0000-0000-000000000000/Test-RG/Test-TS:V1.0' = {}
                """),
            ("local.tgz", localExtensionPackage));

        result.Diagnostics.Where(x => x.Level == DiagnosticLevel.Error).Should().BeEmpty();

        // A local extension package is unpacked under the SHA-256 of the package file.
        var localDigest = $"sha256_{Convert.ToHexString(SHA256.HashData(localExtensionPackage.ToArray())).ToLowerInvariant()}";
        GetCachedFiles(compiler).Should().BeEquivalentTo(
            "br/mockregistry.io/test$module1/v1$/main.json",
            "br/mockregistry.io/test$module1/v1$/manifest",
            "br/mockregistry.io/test$module1/v1$/metadata",
            "br/mockregistry.io/test$module1/v1$/source.tgz",
            // Upper-case letters of a tag are encoded as a bit mask after "$": M (0) and T (6) => 0x41.
            "br/mockregistry.io/test$module1/Mixed_Tag$41/main.json",
            "br/mockregistry.io/test$module1/Mixed_Tag$41/manifest",
            "br/mockregistry.io/test$module1/Mixed_Tag$41/metadata",
            "br/mockregistry.io/test$casing/v1$/main.json",
            "br/mockregistry.io/test$casing/v1$/manifest",
            "br/mockregistry.io/test$casing/v1$/metadata",
            "br/localhost$5000/test$app/v1$/main.json",
            "br/localhost$5000/test$app/v1$/manifest",
            "br/localhost$5000/test$app/v1$/metadata",
            "br/mockregistry.io/test$nested$deep$mod/v1$/main.json",
            "br/mockregistry.io/test$nested$deep$mod/v1$/manifest",
            "br/mockregistry.io/test$nested$deep$mod/v1$/metadata",
            "br/mcr.microsoft.com/bicep$extensions$foo$v1/1.2.3$/types.tgz",
            "br/mcr.microsoft.com/bicep$extensions$foo$v1/1.2.3$/manifest",
            "br/mcr.microsoft.com/bicep$extensions$foo$v1/1.2.3$/metadata",
            "ts/00000000-0000-0000-0000-000000000000/test-rg/test-ts/v1.0/main.json",
            $"local/{localDigest}/types.tgz");
    }

    [TestMethod]
    public async Task Artifacts_restored_by_digest_are_cached_under_the_digest()
    {
        var compiler = this.CreateCompiler();
        await this.artifactManager.PublishRegistryModule("br:mockregistry.io/test/module1:v1", "output o string = 'v1'");

        // The manifest digest is the SHA-256 of the manifest content, which restoring the tag writes to the cache.
        await compiler.Compile("module tagged 'br:mockregistry.io/test/module1:v1' = {}");
        var manifest = GetCacheRoot(compiler).GetFile("br/mockregistry.io/test$module1/v1$/manifest").TryReadBinaryData().Unwrap().ToArray();
        var digestHex = Convert.ToHexString(SHA256.HashData(manifest)).ToLowerInvariant();

        var result = await compiler.Compile($"module pinned 'br:mockregistry.io/test/module1@sha256:{digestHex}' = {{}}");

        result.Diagnostics.Where(x => x.Level == DiagnosticLevel.Error).Should().BeEmpty();
        GetCachedFiles(compiler).Where(path => path.Contains('#')).Should().BeEquivalentTo(
            $"br/mockregistry.io/test$module1/sha256#{digestHex}/main.json",
            $"br/mockregistry.io/test$module1/sha256#{digestHex}/manifest",
            $"br/mockregistry.io/test$module1/sha256#{digestHex}/metadata");
    }

    private TestCompiler CreateCompiler() => TestCompiler
        .ForMockFileSystemCompilation()
        .ConfigureServices(services => services.AddExternalArtifactManager(this.artifactManager));

    private static IDirectoryHandle GetCacheRoot(TestCompiler compiler) =>
        compiler.GetService<BicepEnvironmentSettings>().ArtifactCacheDirectory.Unwrap();

    // The "lock" files are left out: whether they remain after the lock is released depends on the file system.
    private static IEnumerable<string> GetCachedFiles(TestCompiler compiler)
    {
        var root = GetCacheRoot(compiler);
        var rootPath = root.Uri.Path.TrimEnd('/') + "/";

        return EnumerateFilesRecursively(root)
            .Select(file => file.Uri.Path[rootPath.Length..])
            .Where(path => !path.EndsWith("/lock", StringComparison.Ordinal));
    }

    private static IEnumerable<IFileHandle> EnumerateFilesRecursively(IDirectoryHandle directory) =>
        directory.EnumerateFiles().Concat(directory.EnumerateDirectories().SelectMany(EnumerateFilesRecursively));
}
