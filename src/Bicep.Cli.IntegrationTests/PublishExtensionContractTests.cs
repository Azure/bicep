// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Bicep.Cli.UnitTests.Assertions;
using Bicep.Core.Artifacts.Codecs;
using Bicep.Core.Artifacts.Packages;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Features;
using Bicep.Core.UnitTests.RegistryClients.Oci.AzureSdk;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.Abstraction;
using Bicep.Local.Deploy.Extensibility;
using Bicep.Testing.Mocks;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using static Bicep.Core.UnitTests.Utils.RegistryHelper;

namespace Bicep.Cli.IntegrationTests;

[TestClass]
public class PublishExtensionContractTests : TestBase
{
    private const string Registry = "example.com";
    private const string RepositoryPath = "test/extension";
    private const string Version = "0.0.1";
    private const string Target = $"br:{Registry}/{RepositoryPath}:{Version}";

    // The media type strings are a published contract, so they are spelled out instead of read from BicepMediaTypes.
    private const string TypesLayerMediaType = "application/vnd.ms.bicep.provider.layer.v1.tar+gzip";
    private const string V1LinuxX64BinaryMediaType = "application/vnd.ms.bicep.provider.layer.v1.linux-x64.binary";
    private const string V2LinuxX64BinaryMediaType = "application/vnd.ms.bicep.provider.layer.v2.linux-x64.binary";

    [TestMethod]
    public async Task Publish_extension_with_contract_v2_should_push_v2_binary_layer_and_leave_local_deploy_unset()
    {
        var (settings, blobClient) = CreateRegistrySettings();
        var indexPath = SaveTestExtensionIndex();
        var binaryPath = FileHelper.SaveResultFile(TestContext, "linux-x64.bin", "linux-x64 binary");

        var result = await Bicep(settings, "publish-extension", indexPath, "--contract", "v2", "--bin-linux-x64", binaryPath, "--target", Target);

        result.Should().Succeed().And.NotHaveStdout();
        result.Stderr.Should().Match("WARNING: The 'publish-extension' CLI command group is an experimental feature.*");

        var manifest = GetManifest(blobClient);
        using (new AssertionScope())
        {
            manifest.ArtifactType.Should().Be("application/vnd.ms.bicep.provider.artifact");
            manifest.Config.MediaType.Should().Be("application/vnd.ms.bicep.provider.config.v1+json");
            GetConfig(blobClient, manifest).EnumerateObject().Should().BeEmpty("old clients must not try to launch an HTTP binary over gRPC");
            manifest.Layers.Select(x => x.MediaType).Should().Equal(TypesLayerMediaType, V2LinuxX64BinaryMediaType);
            blobClient.Blobs[manifest.Layers[1].Digest].ToString().Should().Be("linux-x64 binary");
        }
    }

    [TestMethod]
    public async Task Publish_extension_with_contract_v2_should_push_one_v2_binary_layer_per_rid()
    {
        var (settings, blobClient) = CreateRegistrySettings();
        var indexPath = SaveTestExtensionIndex();
        var linuxBinaryPath = FileHelper.SaveResultFile(TestContext, "linux-x64.bin", "linux-x64 binary");
        var windowsBinaryPath = FileHelper.SaveResultFile(TestContext, "win-x64.bin", "win-x64 binary");

        var result = await Bicep(settings, "publish-extension", indexPath, "--contract", "v2", "--bin-linux-x64", linuxBinaryPath, "--bin-win-x64", windowsBinaryPath, "--target", Target);

        result.Should().Succeed();

        var manifest = GetManifest(blobClient);
        var binaryLayers = manifest.Layers.Skip(1).ToDictionary(x => x.MediaType, x => blobClient.Blobs[x.Digest].ToString());
        using (new AssertionScope())
        {
            manifest.Layers[0].MediaType.Should().Be(TypesLayerMediaType);
            binaryLayers.Should().BeEquivalentTo(new Dictionary<string, string>
            {
                [V2LinuxX64BinaryMediaType] = "linux-x64 binary",
                ["application/vnd.ms.bicep.provider.layer.v2.win-x64.binary"] = "win-x64 binary",
            });
            GetConfig(blobClient, manifest).EnumerateObject().Should().BeEmpty();
        }
    }

    [TestMethod]
    public async Task Publish_extension_without_contract_should_use_v1_binary_layers()
    {
        var (settings, blobClient) = CreateRegistrySettings();
        var indexPath = SaveTestExtensionIndex();
        var binaryPath = FileHelper.SaveResultFile(TestContext, "linux-x64.bin", "linux-x64 binary");

        var result = await Bicep(settings, "publish-extension", indexPath, "--bin-linux-x64", binaryPath, "--target", Target);

        result.Should().Succeed();

        var manifest = GetManifest(blobClient);
        var config = GetConfig(blobClient, manifest);
        using (new AssertionScope())
        {
            manifest.Layers.Select(x => x.MediaType).Should().Equal(TypesLayerMediaType, V1LinuxX64BinaryMediaType);
            config.GetProperty("localDeployEnabled").GetBoolean().Should().BeTrue();
            config.GetProperty("supportedArchitectures").EnumerateArray().Select(x => x.GetString()).Should().Equal("linux-x64");
        }
    }

    [TestMethod]
    public async Task Publish_extension_with_contract_v2_without_index_file_should_fail_without_launching_the_binary()
    {
        var binaryPath = FileHelper.SaveResultFile(TestContext, "linux-x64.bin", "linux-x64 binary");

        // A strict mock with no setups fails the command if anything tries to start the binary.
        var result = await Bicep(
            services => services.AddSingleton(StrictMock.Of<ILocalExtensionFactory>().Object),
            "publish-extension", "--contract", "v2", "--bin-linux-x64", binaryPath, "--target", Target);

        result.Should().Fail().And.HaveStderrMatch("*An index file and at least one binary must be specified with --contract v2.*");
    }

    [TestMethod]
    public async Task Publish_extension_with_contract_v2_without_binaries_should_fail()
    {
        var indexPath = SaveTestExtensionIndex();

        var result = await Bicep("publish-extension", indexPath, "--contract", "v2", "--target", Target);

        result.Should().Fail().And.HaveStderrMatch("*An index file and at least one binary must be specified with --contract v2.*");
    }

    [TestMethod]
    public async Task Publish_extension_with_contract_v2_to_local_file_should_write_a_v2_binary_entry()
    {
        var indexPath = SaveTestExtensionIndex();
        var binaryPath = FileHelper.SaveResultFile(TestContext, "linux-x64.bin", "linux-x64 binary");
        var targetPath = Path.Combine(FileHelper.GetUniqueTestOutputPath(TestContext), "extension.tgz");

        var result = await Bicep("publish-extension", indexPath, "--contract", "v2", "--bin-linux-x64", binaryPath, "--target", targetPath);

        result.Should().Succeed();
        ReadArchiveBinaries(targetPath).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["linux-x64.v2.bin"] = "linux-x64 binary",
        }, "older Bicep versions ignore unknown entries and see a types-only package");
    }

    [TestMethod]
    [DataRow("1")]
    [DataRow("2")]
    [DataRow("v3")]
    public async Task Publish_extension_with_unknown_contract_should_fail_without_publishing(string contract)
    {
        var (settings, blobClient) = CreateRegistrySettings();
        var indexPath = SaveTestExtensionIndex();
        var binaryPath = FileHelper.SaveResultFile(TestContext, "linux-x64.bin", "linux-x64 binary");

        var result = await Bicep(settings, "publish-extension", indexPath, "--contract", contract, "--bin-linux-x64", binaryPath, "--target", Target);

        result.Should().Fail().And.HaveStderrMatch($"*Argument '{contract}' not recognized*");
        blobClient.ManifestTags.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("v2", false)]
    [DataRow("v1", false)]
    [DataRow("v2", true)]
    [DataRow("v1", true)]
    public async Task Restoring_an_extension_should_cache_the_current_binary_under_its_contract(string contract, bool localArchive)
    {
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var (settings, _) = CreateRegistrySettings(cacheRoot);
        var indexPath = SaveTestExtensionIndex();
        var architecture = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Unsupported test platform.");
        var binaryPath = FileHelper.SaveResultFile(TestContext, "current.bin", "current binary");
        var bicepPath = FileHelper.SaveResultFile(TestContext, "main.bicep", $"extension '{(localArchive ? "./extension.tgz" : Target)}'\n");
        var target = localArchive ? Path.Combine(Path.GetDirectoryName(bicepPath) ?? throw new InvalidOperationException("Missing test directory."), "extension.tgz") : Target;

        var publishResult = await Bicep(settings, "publish-extension", indexPath, "--contract", contract, $"--bin-{architecture.Name}", binaryPath, "--target", target);
        publishResult.Should().Succeed();
        var buildResult = await Bicep(settings, "build", bicepPath);

        buildResult.Should().Succeed();
        var restoredBinaries = Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "extension*.bin", SearchOption.AllDirectories).ToArray();
        restoredBinaries.Select(Path.GetFileName).Should().Equal(contract == "v2" ? $"extension.v2.{architecture.Name}.bin" : "extension.bin");
        var restoredContents = await File.ReadAllTextAsync(restoredBinaries.Single());
        restoredContents.Should().Be("current binary");
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    [DataRow(true, false)]
    public async Task Restoring_a_mixed_extension_should_cache_the_compatible_binary(bool localArchive, bool currentArchitectureIsV2)
    {
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var (settings, blobClient) = CreateRegistrySettings(cacheRoot);
        var current = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Unsupported test platform.");
        var other = SupportedArchitectures.All.First(x => x.Name != current.Name);
        var v1 = currentArchitectureIsV2 ? other : current;
        var v2 = currentArchitectureIsV2 ? current : other;
        var bicepPath = FileHelper.SaveResultFile(TestContext, "main.bicep", $"extension '{(localArchive ? "./extension.tgz" : Target)}'\n");
        var v1Binary = BinaryData.FromString("v1 binary");
        var v2Binary = BinaryData.FromString("v2 binary");

        if (localArchive)
        {
            WriteArchive(
                Path.Combine(Path.GetDirectoryName(bicepPath) ?? throw new InvalidOperationException("Missing test directory."), "extension.tgz"),
                ($"{v1.Name}.bin", v1Binary),
                ($"{v2.Name}.v2.bin", v2Binary));
        }
        else
        {
            await PublishMixedExtension(settings, blobClient, (v1, v1Binary), (v2, v2Binary));
        }

        var build = await Bicep(settings, "build", bicepPath);

        build.Should().Succeed();
        var expectedBinary = currentArchitectureIsV2 ? $"extension.v2.{current.Name}.bin" : "extension.bin";
        var restored = Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "extension*.bin", SearchOption.AllDirectories).ToArray();
        restored.Select(Path.GetFileName).Should().Equal(expectedBinary);
        var contents = await File.ReadAllTextAsync(restored.Single());
        contents.Should().Be(currentArchitectureIsV2 ? "v2 binary" : "v1 binary");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task Local_deploy_should_report_a_v2_extension_cached_without_its_binary(bool localArchive, bool keepPlatformList)
    {
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var (settings, _) = CreateRegistrySettings(cacheRoot);
        var current = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Unsupported test platform.");
        var index = SaveTestExtensionIndex();
        var binary = FileHelper.SaveResultFile(TestContext, "v2.bin", "v2 executable");
        var parameters = await SaveLocalDeployFiles(UseStorageAccount(localArchive ? "./extension.tgz" : Target));
        var directory = Path.GetDirectoryName(parameters) ?? throw new InvalidOperationException("Missing test directory.");
        var publish = await Bicep(settings, "publish-extension", index, "--contract", "v2", $"--bin-{current.Name}", binary, "--target", localArchive ? Path.Combine(directory, "extension.tgz") : Target);
        publish.Should().Succeed();
        var build = await Bicep(settings, "build", Path.Combine(directory, "main.bicep"));
        build.Should().Succeed();

        // An older Bicep version that ignores V2 binaries leaves only the types in the cache entry. A CLI on another
        // machine sharing the cache writes the platform list but not this machine's binary.
        var types = Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "types.tgz", SearchOption.AllDirectories).Single();
        var pattern = keepPlatformList ? "extension.v2.*.bin" : "extension*";
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(types) ?? throw new InvalidOperationException("Missing cache directory."), pattern))
        {
            File.Delete(file);
        }

        var deployment = await Bicep(settings, "local-deploy", parameters, "--format", "json");

        deployment.Should().Fail();
        using var output = JsonDocument.Parse(deployment.Stdout);
        output.RootElement.GetProperty("error").GetString().Should()
            .StartWith("ExtensionBinaryNotCached:")
            .And.Contain(keepPlatformList ? "is missing from the cache" : "cached by an older version of Bicep")
            .And.Contain(localArchive ? "Delete" : "restore --force");
    }

    [TestMethod]
    [DataRow("types-only", "")]
    [DataRow("v1", "V1 launch fixture reached.")]
    [DataRow("v2-current", "Failed to start V2 extension")]
    [DataRow("v2-other", "UnsupportedExtensionPlatform:")]
    [DataRow("v2-stale", "ExtensionBinaryNotCached:")]
    public async Task Local_deploy_should_accept_the_same_extension_referenced_by_tag_and_digest(string binaries, string expectedError)
    {
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var (settings, registry) = CreateRegistrySettings(cacheRoot);
        var current = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Unsupported test platform.");
        var other = SupportedArchitectures.All.First(x => x.Name != current.Name);
        var index = SaveTestExtensionIndex();
        var binary = FileHelper.SaveResultFile(TestContext, "extension.bin", "not an executable");
        string[] binaryArgs = binaries switch
        {
            "v1" => [$"--bin-{current.Name}", binary],
            "v2-current" or "v2-stale" => ["--contract", "v2", $"--bin-{current.Name}", binary],
            "v2-other" => ["--contract", "v2", $"--bin-{other.Name}", binary],
            _ => [],
        };
        var publish = await Bicep(settings, ["publish-extension", index, .. binaryArgs, "--target", Target]);
        publish.Should().Succeed();
        var byDigest = $"br:{Registry}/{RepositoryPath}@{registry.ManifestTags[Version]}";
        // Errors surface only when a resource uses the extension; the other cases resolve at startup.
        var bicep = binaries is "v2-other" or "v2-stale"
            ? UseStorageAccount(Target).Replace($"extension '{Target}'", $"extension '{Target}' as byTag").Replace("'Microsoft.Storage", "'byTag:Microsoft.Storage")
            : $"targetScope = 'local'\nextension '{Target}' as byTag";
        var parameters = await SaveLocalDeployFiles($"{bicep}\nextension '{byDigest}' as byDigest\n");
        if (binaries == "v2-stale")
        {
            var build = await Bicep(settings, "build", Path.Combine(Path.GetDirectoryName(parameters) ?? throw new InvalidOperationException("Missing test directory."), "main.bicep"));
            build.Should().Succeed();

            // An older Bicep version restored the digest reference and left out the V2 binary.
            var types = Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "types.tgz", SearchOption.AllDirectories).Single(x => x.Contains("sha256", StringComparison.Ordinal));
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(types) ?? throw new InvalidOperationException("Missing cache directory."), "extension*"))
            {
                File.Delete(file);
            }
        }
        var factory = StrictMock.Of<ILocalExtensionFactory>();
        factory.Setup(x => x.Start(It.IsAny<IOUri>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("V1 launch fixture reached."));

        string[] restoreArgs = binaries == "v2-stale" ? ["--no-restore"] : [];
        var deployment = await Bicep(settings, services => services.AddSingleton(factory.Object),
            TestContext.CancellationTokenSource.Token, ["local-deploy", parameters, .. restoreArgs, "--format", "json"]);

        deployment.Stdout.Should().NotContain("Conflicting local extension artifacts");
        if (expectedError.Length == 0)
        {
            deployment.Should().Succeed("output: {0}", deployment.Stdout);
        }
        else
        {
            deployment.Stdout.Should().NotBeEmpty("stderr: {0}", deployment.Stderr);
            using var output = JsonDocument.Parse(deployment.Stdout);
            output.RootElement.GetProperty("error").GetString().Should().Contain(expectedError);
        }
    }

    [TestMethod]
    public async Task Local_deploy_should_report_an_unsupported_platform_for_a_v2_only_registry_extension()
    {
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var (settings, _) = CreateRegistrySettings(cacheRoot);
        var current = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Unsupported test platform.");
        var other = SupportedArchitectures.All.First(x => x.Name != current.Name);
        var index = SaveTestExtensionIndex();
        var binary = FileHelper.SaveResultFile(TestContext, "v2.bin", "other v2 executable");
        var parameters = await SaveLocalDeployFiles(UseStorageAccount(Target));
        var publish = await Bicep(settings, "publish-extension", index, "--contract", "v2", $"--bin-{other.Name}", binary, "--target", Target);
        publish.Should().Succeed();
        var factory = StrictMock.Of<ILocalExtensionFactory>();

        var deployment = await Bicep(settings, services => services.AddSingleton(factory.Object),
            TestContext.CancellationTokenSource.Token, ["local-deploy", parameters, "--format", "json"]);

        deployment.Should().Fail();
        using var output = JsonDocument.Parse(deployment.Stdout);
        output.RootElement.GetProperty("error").GetString().Should()
            .StartWith("UnsupportedExtensionPlatform:").And.Contain($"does not support architecture {current.Name}");
    }

    [TestMethod]
    public async Task Local_deploy_should_use_the_cached_binary_as_is_for_a_v1_only_registry_extension()
    {
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var (settings, _) = CreateRegistrySettings(cacheRoot);
        var current = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Unsupported test platform.");
        var index = SaveTestExtensionIndex();
        var binary = FileHelper.SaveResultFile(TestContext, "v1.bin", "published v1 executable");
        var publish = await Bicep(settings, "publish-extension", index, $"--bin-{current.Name}", binary, "--target", Target);
        publish.Should().Succeed();
        var parameters = await SaveLocalDeployFiles($"targetScope = 'local'\nextension '{Target}'\n");
        var build = await Bicep(settings, "build", Path.Combine(Path.GetDirectoryName(parameters) ?? throw new InvalidOperationException("Missing test directory."), "main.bicep"));
        build.Should().Succeed();
        var cached = Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "extension.bin", SearchOption.AllDirectories).Single();
        await File.WriteAllTextAsync(cached, "locally replaced v1 executable");
        var factory = StrictMock.Of<ILocalExtensionFactory>();
        string? launched = null;
        factory.Setup(x => x.Start(It.IsAny<IOUri>(), It.IsAny<CancellationToken>()))
            .Callback<IOUri, CancellationToken>((uri, _) => launched = File.ReadAllText(uri.GetFilePath()))
            .ThrowsAsync(new InvalidOperationException("V1 launch fixture reached."));

        var deployment = await Bicep(settings, services => services.AddSingleton(factory.Object),
            TestContext.CancellationTokenSource.Token, ["local-deploy", parameters, "--no-restore", "--format", "json"]);

        deployment.Stdout.Should().Contain("V1 launch fixture reached.");
        launched.Should().Be("locally replaced v1 executable", "V1-only extensions keep using the cached binary as-is");
    }

    [TestMethod]
    public async Task Local_deploy_should_start_nothing_for_a_v1_only_registry_extension_missing_its_cached_binary()
    {
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var (settings, _) = CreateRegistrySettings(cacheRoot);
        var current = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Unsupported test platform.");
        var index = SaveTestExtensionIndex();
        var binary = FileHelper.SaveResultFile(TestContext, "v1.bin", "published v1 executable");
        var publish = await Bicep(settings, "publish-extension", index, $"--bin-{current.Name}", binary, "--target", Target);
        publish.Should().Succeed();
        var parameters = await SaveLocalDeployFiles($"targetScope = 'local'\nextension '{Target}'\n");
        var build = await Bicep(settings, "build", Path.Combine(Path.GetDirectoryName(parameters) ?? throw new InvalidOperationException("Missing test directory."), "main.bicep"));
        build.Should().Succeed();
        File.Delete(Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "extension.bin", SearchOption.AllDirectories).Single());

        var deployment = await Bicep(settings, services => services.AddSingleton(StrictMock.Of<ILocalExtensionFactory>().Object),
            TestContext.CancellationTokenSource.Token, ["local-deploy", parameters, "--no-restore", "--format", "json"]);

        deployment.Should().Succeed("V1-only extensions without a cached binary start nothing, as before; output: {0}", deployment.Stdout);
    }

    private static string UseStorageAccount(string extensionReference) => $$"""
        targetScope = 'local'
        extension '{{extensionReference}}'
        resource account 'Microsoft.Storage/storageAccounts@2022-05-01' = {
          name: 'account'
          location: 'westus'
          kind: 'StorageV2'
          sku: { name: 'Standard_LRS' }
        }
        """;

    private async Task<string> SaveLocalDeployFiles(string bicep)
    {
        var directory = Directory.CreateDirectory(FileHelper.GetUniqueTestOutputPath(TestContext)).FullName;
        await File.WriteAllTextAsync(Path.Combine(directory, "bicepconfig.json"), """{"experimentalFeaturesEnabled":{"localDeploy":true}}""");
        await File.WriteAllTextAsync(Path.Combine(directory, "main.bicep"), bicep);
        var parameters = Path.Combine(directory, "main.bicepparam");
        await File.WriteAllTextAsync(parameters, "using './main.bicep'\n");
        return parameters;
    }

    private async Task PublishMixedExtension(InvocationSettings settings, FakeRegistryBlobClient blobClient, (SupportedArchitecture Architecture, BinaryData Data) v1, (SupportedArchitecture Architecture, BinaryData Data) v2)
    {
        var indexPath = SaveTestExtensionIndex();
        var v1Path = FileHelper.SaveResultFile(TestContext, "v1.bin", v1.Data.ToString());
        var v2Path = FileHelper.SaveResultFile(TestContext, "v2.bin", v2.Data.ToString());
        var publishV1 = await Bicep(settings, "publish-extension", indexPath, $"--bin-{v1.Architecture.Name}", v1Path, "--target", Target);
        publishV1.Should().Succeed();
        var manifestV1 = GetManifest(blobClient);
        var publishV2 = await Bicep(settings, "publish-extension", indexPath, "--contract", "v2", $"--bin-{v2.Architecture.Name}", v2Path, "--target", Target, "--force");
        publishV2.Should().Succeed();
        var manifestV2 = GetManifest(blobClient);

        // One artifact may carry both protocols; Bicep can't publish one directly, so combine the two manifests.
        var mixed = new OciManifest(manifestV1.SchemaVersion, manifestV1.MediaType, manifestV1.ArtifactType, manifestV1.Config,
            manifestV1.Layers.Add(manifestV2.Layers[1]), manifestV1.Annotations);
        await blobClient.SetManifestAsync(BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(mixed, OciManifestSerializationContext.Default.OciManifest)), Version);
    }

    private static void WriteArchive(string path, params (string Name, BinaryData Data)[] binaries)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionMode.Compress);
        using var archive = new TarWriter(gzip);
        archive.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "types.tgz") { DataStream = ExtensionResourceTypeHelper.GetTestTypesTgz().ToStream() });
        foreach (var (name, data) in binaries)
        {
            archive.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = data.ToStream() });
        }
    }

    private static Dictionary<string, string> ReadArchiveBinaries(string path)
    {
        using var file = File.OpenRead(path);
        using var archive = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(archive);
        var entries = new Dictionary<string, string>();
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.DataStream is { } data && entry.Name.EndsWith(".bin", StringComparison.Ordinal))
            {
                using var contents = new StreamReader(data, leaveOpen: true);
                entries.Add(entry.Name, contents.ReadToEnd());
            }
        }

        return entries;
    }

    [TestMethod]
    public async Task Publishing_a_v2_package_should_not_advertise_local_deploy_even_when_requested()
    {
        var (clientFactory, blobClient) = CreateMockRegistry();
        var services = new ServiceBuilder()
            .WithFeatureOverrides(new(TestContext, RegistryEnabled: true))
            .WithContainerRegistryClientFactory(clientFactory);
        var linuxX64 = SupportedArchitectures.All.Single(x => x.Name == "linux-x64");
        var package = new ExtensionArtifactPackage(ExtensionResourceTypeHelper.GetTestTypesTgz(), [new ExtensionBinary(linuxX64, BinaryData.FromString("linux-x64 binary"))])
        {
            BinaryLayerVersion = ExtensionBinaryLayerVersion.V2,
        };

        await RegistryHelper.PublishExtensionToRegistryAsync(services.Build(), Target, package);

        var manifest = GetManifest(blobClient);
        using (new AssertionScope())
        {
            GetConfig(blobClient, manifest).EnumerateObject().Should().BeEmpty("restore only reads v1 binary layers");
            manifest.Layers.Select(x => x.MediaType).Should().Equal(TypesLayerMediaType, V2LinuxX64BinaryMediaType);
        }
    }

    private (IContainerRegistryClientFactory clientFactory, FakeRegistryBlobClient blobClient) CreateMockRegistry()
    {
        var clientFactory = RegistryHelper.CreateMockRegistryClient(new RepoDescriptor(Registry, RepositoryPath, ["tag"]));
        var blobClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, new Uri($"https://{Registry}"), RepositoryPath);

        return (clientFactory, blobClient);
    }

    private (InvocationSettings settings, FakeRegistryBlobClient blobClient) CreateRegistrySettings(IDirectoryHandle? cacheRoot = null)
    {
        var (clientFactory, blobClient) = CreateMockRegistry();
        var features = new FeatureProviderOverrides(cacheRoot ?? FileHelper.GetCacheRootDirectory(TestContext), RegistryEnabled: true);
        var settings = new InvocationSettings(features, clientFactory, BicepTestConstants.TemplateSpecClientFactory);

        return (settings, blobClient);
    }

    private string SaveTestExtensionIndex()
    {
        var outputDirectory = FileHelper.SaveEmbeddedResourcesWithPathPrefix(
            TestContext,
            typeof(PublishExtensionContractTests).Assembly,
            "Files/PublishExtensionCommandTests/TestExtension");

        return Path.Combine(outputDirectory, "index.json");
    }

    private static OciManifest GetManifest(FakeRegistryBlobClient blobClient)
        => blobClient.ManifestObjects[blobClient.ManifestTags[Version]];

    private static JsonElement GetConfig(FakeRegistryBlobClient blobClient, OciManifest manifest)
        => JsonDocument.Parse(blobClient.Blobs[manifest.Config.Digest].ToString()).RootElement;
}
