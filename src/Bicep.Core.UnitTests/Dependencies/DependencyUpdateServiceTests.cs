// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Dependencies;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace Bicep.Core.UnitTests.Dependencies;

[TestClass]
public class DependencyUpdateServiceTests
{
    private static readonly IOUri RepoRoot = IOUri.FromFilePath("/repo/");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UpdateAsync_ReplacesSourceAndConfigAtomicallyPreservingUtf8BomChoice(bool withBom)
    {
        const string source = "module app 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'app' }";
        const string config = """{ "bicep": { "version": "0.33.1" } }""";
        var encoding = new UTF8Encoding(withBom);
        var root = FileHelper.GetUniqueTestOutputPath(TestContext);
        var mainPath = FileHelper.SaveResultFile(TestContext, "main.bicep", source, root, encoding);
        var configPath = FileHelper.SaveResultFile(TestContext, "bicepconfig.json", config, root, encoding);
        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["contoso.azurecr.io/modules/app"] = [new("1.1.0")],
        });
        var service = new ServiceBuilder()
            .WithFileExplorer(BicepTestConstants.FileExplorer)
            .WithRegistration(s =>
            {
                s.AddSingleton(artifactProvider.Object);
                s.AddSingleton(CreateCliProvider(["0.34.44"]).Object);
            })
            .Build().Construct<DependencyUpdateService>();

        var request = new DependencyUpdateRequest(
            EntryPointUris: [IOUri.FromFilePath(mainPath)],
            WorkingDirectoryUri: IOUri.FromFilePath(root + Path.DirectorySeparatorChar),
            Target: new ArtifactDependencyUpdateTarget("br:contoso.azurecr.io/modules/app:1.1.0"),
            FromVersion: null,
            ExcludePatterns: []);
        using var originalSource = new StreamReader(File.Open(mainPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        using var originalConfig = new StreamReader(File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var artifact = await service.UpdateAsync(request, CancellationToken.None);
        var cli = await service.UpdateAsync(request with { Target = new CliDependencyUpdateTarget("0.34.44") }, CancellationToken.None);

        artifact.Errors.Should().BeEmpty();
        cli.Errors.Should().BeEmpty();
        originalSource.ReadToEnd().Should().Be(source);
        originalConfig.ReadToEnd().Should().Be(config);
        File.ReadAllBytes(mainPath).Should().Equal(encoding.GetPreamble().Concat(encoding.GetBytes(source.Replace("1.0.0", "1.1.0"))));
        File.ReadAllBytes(configPath).Should().Equal(encoding.GetPreamble().Concat(encoding.GetBytes(config.Replace("0.33.1", "0.34.44"))));
    }

    [TestMethod]
    public async Task UpdateAsync_ArtifactAcrossMultipleFiles_PreservesOriginalSpellingCommentsAndLineEndings_AndSkipsAlreadyNewer()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "moduleAliases": {
                    "br": {
                      "public": {
                        "registry": "mcr.microsoft.com",
                        "modulePath": "bicep"
                      }
                    }
                  }
                }
                """,
            ["/repo/main.bicep"] =
                "// Header comment: br/public:avm/res/storage/storage-account:0.6.0\r\n" +
                "module stgAlias 'br/public:avm/res/storage/storage-account:0.6.0' = {\r\n" +
                "  name: 'stg1'\r\n" +
                "}\r\n" +
                "module stgFull 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.1' = {\r\n" +
                "  name: 'stg2'\r\n" +
                "}\r\n" +
                "module stgAlreadyNewer 'br/public:avm/res/storage/storage-account:0.15.0' = {\r\n" +
                "  name: 'stg3'\r\n" +
                "}\r\n" +
                "var note = 'br/public:avm/res/storage/storage-account:0.6.0'\r\n",
            ["/repo/main.bicepparam"] = "using 'br/public:avm/res/storage/storage-account:0.6.0'",
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/avm/res/storage/storage-account"] =
            [
                new("0.6.0"), new("0.6.1"), new("0.14.3"), new("0.15.0"),
            ],
        });

        var (service, fileExplorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var result = await UpdateAsync(
            service,
            ["/repo/main.bicep", "/repo/main.bicepparam"],
            "br/public:avm/res/storage/storage-account:0.14.3");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("main.bicep", "main.bicepparam");
        result.Changes.Should().Equal(
            new DependencyUpdateChange("main.bicep", "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account", "0.6.0", "0.14.3", 2, 17),
            new DependencyUpdateChange("main.bicep", "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account", "0.6.1", "0.14.3", 5, 16),
            new DependencyUpdateChange("main.bicepparam", "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account", "0.6.0", "0.14.3", 1, 7));

        fileExplorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(
            "// Header comment: br/public:avm/res/storage/storage-account:0.6.0\r\n" +
            "module stgAlias 'br/public:avm/res/storage/storage-account:0.14.3' = {\r\n" +
            "  name: 'stg1'\r\n" +
            "}\r\n" +
            "module stgFull 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.3' = {\r\n" +
            "  name: 'stg2'\r\n" +
            "}\r\n" +
            "module stgAlreadyNewer 'br/public:avm/res/storage/storage-account:0.15.0' = {\r\n" +
            "  name: 'stg3'\r\n" +
            "}\r\n" +
            "var note = 'br/public:avm/res/storage/storage-account:0.6.0'\r\n");

        fileExplorer.GetFile(IOUri.FromFilePath("/repo/main.bicepparam")).ReadAllText().Should().Be(
            "using 'br/public:avm/res/storage/storage-account:0.14.3'");

        // Single registry lookup across multiple matching files, with includePublishedAt: false, includeNonComparableTags: true.
        artifactProvider.Verify(
            x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "mcr.microsoft.com",
                "bicep/avm/res/storage/storage-account",
                It.IsAny<bool>(),
                "0.14.3",
                It.IsAny<CancellationToken>(),
                false,
                true),
            Times.Once);
    }

    [TestMethod]
    public async Task UpdateAsync_WithFromFilter_OnlyUpdatesExactMatchingCurrentVersion()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = """
                module stg1 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {
                  name: 'stg1'
                }
                module stg2 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.1' = {
                  name: 'stg2'
                }
                """,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/avm/res/storage/storage-account"] = [new("0.6.0"), new("0.6.1"), new("0.14.3")],
        });

        var (service, fileExplorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var result = await UpdateAsync(
            service,
            ["/repo/main.bicep"],
            "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.3",
            fromVersion: "0.6.0");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("main.bicep");
        result.Changes.Should().Equal(
            new DependencyUpdateChange("main.bicep", "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account", "0.6.0", "0.14.3", 1, 13));

        fileExplorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be("""
            module stg1 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.3' = {
              name: 'stg1'
            }
            module stg2 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.1' = {
              name: 'stg2'
            }
            """);
    }

    [TestMethod]
    public async Task UpdateAsync_BicepConfigExtensionAndCliPin_PreservesJsoncCommentsAndVerifyEachStep()
    {
        var originalConfig = """
            {
              // Pin CLI and Graph extension
              "bicep": {
                "version": "0.33.1"
              },
              "extensions": {
                "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview"
              },
              "implicitExtensions": [
                "microsoftGraphV1"
              ]
            }
            """;
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = originalConfig,
            ["/repo/main.bicep"] = "param p string = 'ok'",
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0"] = [new("0.1.8-preview"), new("0.2.0-preview")],
        });
        var cliProvider = CreateCliProvider(["0.33.1", "0.34.44"]);

        var (service, fileExplorer) = CreateService(files, artifactProvider.Object, cliProvider.Object);

        var extResult = await UpdateAsync(
            service,
            ["/repo/main.bicep"],
            "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0-preview");

        extResult.Errors.Should().BeEmpty();
        extResult.ChangedFiles.Should().Equal("bicepconfig.json");
        extResult.Changes.Should().Equal(
            new DependencyUpdateChange("bicepconfig.json", "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0", "0.1.8-preview", "0.2.0-preview", 7, 25));

        fileExplorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be("""
            {
              // Pin CLI and Graph extension
              "bicep": {
                "version": "0.33.1"
              },
              "extensions": {
                "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0-preview"
              },
              "implicitExtensions": [
                "microsoftGraphV1"
              ]
            }
            """);

        var cliResult = await UpdateAsync(service, ["/repo/main.bicep"], "bicep@0.34.44");

        cliResult.Errors.Should().BeEmpty();
        cliResult.ChangedFiles.Should().Equal("bicepconfig.json");
        cliResult.Changes.Should().Equal(
            new DependencyUpdateChange("bicepconfig.json", "bicep", "0.33.1", "0.34.44", 4, 16));

        fileExplorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be("""
            {
              // Pin CLI and Graph extension
              "bicep": {
                "version": "0.34.44"
              },
              "extensions": {
                "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0-preview"
              },
              "implicitExtensions": [
                "microsoftGraphV1"
              ]
            }
            """);
    }

    [TestMethod]
    public async Task UpdateAsync_SequentialReuseOnSameService_InvalidatesConfigCacheAndPreventsDowngrade()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "bicep": { "version": "0.33.1" },
                  "extensions": {
                    "graph": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview"
                  },
                  "implicitExtensions": ["graph"]
                }
                """,
            ["/repo/main.bicep"] = "param p string = 'ok'",
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0"] = [new("0.1.8-preview"), new("0.2.0-preview"), new("0.3.0-preview")],
        });
        var cliProvider = CreateCliProvider(["0.33.1", "0.34.44", "0.35.0"]);

        var (service, fileExplorer) = CreateService(files, artifactProvider.Object, cliProvider.Object);

        // 1. Update CLI pin to 0.35.0, then request an older target 0.34.44 on the same service instance.
        var cliFirst = await UpdateAsync(service, ["/repo/main.bicep"], "bicep@0.35.0");
        cliFirst.Errors.Should().BeEmpty();
        cliFirst.Changes.Should().Equal(new DependencyUpdateChange("bicepconfig.json", "bicep", "0.33.1", "0.35.0", 2, 25));

        var cliDowngrade = await UpdateAsync(service, ["/repo/main.bicep"], "bicep@0.34.44");
        cliDowngrade.ChangedFiles.Should().BeEmpty();
        cliDowngrade.Changes.Should().BeEmpty();
        cliDowngrade.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.NoMatchingOccurrences);
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Contain("\"version\": \"0.35.0\"");

        // 2. Update config-backed extension to 0.3.0-preview, then request 0.2.0-preview on the same service instance.
        var extFirst = await UpdateAsync(service, ["/repo/main.bicep"], "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.3.0-preview");
        extFirst.Errors.Should().BeEmpty();

        var extDowngrade = await UpdateAsync(service, ["/repo/main.bicep"], "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0-preview");
        extDowngrade.ChangedFiles.Should().BeEmpty();
        extDowngrade.Changes.Should().BeEmpty();
        extDowngrade.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.NoMatchingOccurrences);
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Contain(":0.3.0-preview\"");
    }

    [TestMethod]
    [DataRow("br:corp.azurecr.io/graph:2.0.0")]
    [DataRow("bicep@0.34.44")]
    public async Task UpdateAsync_ConfigKeyRenamedDuringLookup_RejectsUnchangedLiteralAtSameOffset(string target)
    {
        const string original = """
            {
              "extensions": { "graph": "br:corp.azurecr.io/graph:1.0.0" },
              "bicep": { "version": "0.33.1" }
            }
            """;
        var renamed = original.Replace("\"graph\"", "\"other\"");
        var artifacts = StrictMock.Of<IArtifactVersionProvider>();
        var releases = StrictMock.Of<ICliReleaseProvider>();
        var (service, explorer) = CreateService(new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "extension graph",
            ["/repo/bicepconfig.json"] = original,
        }, artifacts.Object, releases.Object);
        var config = explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json"));
        artifacts.Setup(x => x.ListVersionsAsync(It.IsAny<CloudConfiguration>(), "corp.azurecr.io", "graph",
                It.IsAny<bool>(), "2.0.0", It.IsAny<CancellationToken>(), false, true))
            .Callback(() => config.WriteAllText(renamed))
            .ReturnsAsync(new ArtifactVersionLookupResult([new("2.0.0")]));
        releases.Setup(x => x.ListReleasesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => config.WriteAllText(renamed))
            .ReturnsAsync(new CliReleaseLookupResult([new("0.34.44")]));

        var result = await UpdateAsync(service, ["/repo/main.bicep"], target);

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.ConfigReadFailed && e.Location!.File == "bicepconfig.json");
        result.ChangedFiles.Should().BeEmpty();
        config.ReadAllText().Should().Be(renamed);
    }

    [TestMethod]
    [DataRow("corp.azurecr.io")]
    [DataRow("other.azurecr.io")]
    public async Task UpdateAsync_SharedExtensionResolvesDifferently_RejectsEitherRegistryBeforeLookup(string registry)
    {
        const string shared = """
            {
              "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
              "extensions": { "graph": "company::graph:1.0.0" }
            }
            """;
        var files = new Dictionary<string, string> { ["/repo/shared.json"] = shared };
        foreach (var host in new[] { "corp.azurecr.io", "other.azurecr.io" })
        {
            files[$"/repo/{host}/main.bicep"] = "extension graph";
            files[$"/repo/{host}/bicepconfig.json"] = $$"""
                {
                  "extends": "../shared.json",
                  "artifacts": { "aliases": { "company": { "type": "oci", "registry": "{{host}}" } } }
                }
                """;
        }

        var (service, explorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var result = await UpdateAsync(service, ["/repo/corp.azurecr.io/main.bicep", "/repo/other.azurecr.io/main.bicep"], $"br:{registry}/graph:2.0.0");

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.AmbiguousDependency);
        result.ChangedFiles.Should().BeEmpty();
        explorer.GetFile(IOUri.FromFilePath("/repo/shared.json")).ReadAllText().Should().Be(shared);
    }

    [TestMethod]
    public async Task UpdateAsync_TargetRedirectedToLocalModule_DoesNotRewriteRemoteReference()
    {
        const string original = "module app 'br:corp.azurecr.io/app:1.0.0' = { name: 'app' }";
        var (service, explorer) = CreateService(new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = original,
            ["/repo/local.bicep"] = "",
            ["/repo/bicepconfig.json"] = """
                {
                  "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
                  "artifacts": { "redirects": { "br:corp.azurecr.io/app:2.0.0": "./local.bicep" } }
                }
                """,
        }, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:corp.azurecr.io/app:2.0.0");

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.InvalidInput);
        result.ChangedFiles.Should().BeEmpty();
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(original);
    }

    [TestMethod]
    public async Task UpdateAsync_CliReleaseFallbackFails_PropagatesLookupErrorWithoutWriting()
    {
        const string original = """{ "bicep": { "version": "0.30.0" } }""";
        var error = new DependencyError(DependencyErrorCodes.CompilerReleaseLookupFailed, "503 Service Unavailable");
        var releases = CreateCliProvider(["0.34.44"]);
        releases.Setup(x => x.ReleaseExistsAsync("0.31.92", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CliReleaseExistenceResult(false, error));
        var (service, explorer) = CreateService(new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "",
            ["/repo/bicepconfig.json"] = original,
        }, StrictMock.Of<IArtifactVersionProvider>().Object, releases.Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "bicep@0.31.92");

        result.Errors.Should().Equal(error);
        result.ChangedFiles.Should().BeEmpty();
        explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be(original);
    }

    [TestMethod]
    public async Task UpdateAsync_SameLengthDependencySubstitutionDuringLookup_RefusesStaleEditAndPreservesExternalChange()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "module m 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'm' }",
        };
        var externallyModified = "module m 'br:contoso.azurecr.io/modules/api:1.0.0' = { name: 'm' }";

        InMemoryFileExplorer? explorerRef = null;
        var artifactProvider = StrictMock.Of<IArtifactVersionProvider>();
        artifactProvider.Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "contoso.azurecr.io",
                "modules/app",
                It.IsAny<bool>(),
                "2.0.0",
                It.IsAny<CancellationToken>(),
                false,
                true))
            .ReturnsAsync(() =>
            {
                explorerRef!.GetFile(IOUri.FromFilePath("/repo/main.bicep")).WriteAllText(externallyModified);
                return new ArtifactVersionLookupResult([new("1.0.0"), new("2.0.0")]);
            });

        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);
        explorerRef = explorer;

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0");

        result.ChangedFiles.Should().BeEmpty();
        result.Changes.Should().BeEmpty();
        result.Errors.Should().ContainSingle(e =>
            e.Code == DependencyErrorCodes.InvalidInput &&
            e.Location == new DependencyLocation("main.bicep", 1, 10));
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(externallyModified);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task UpdateAsync_SecondFileFails_ReportsOnlyCompletedWrites(bool cli, bool failRead)
    {
        const string config = """{ "bicep": { "version": "1.0.0" } }""";
        const string source = """
            module a 'br:corp.azurecr.io/app:1.0.0' = { name: 'a' }
            module b 'br:corp.azurecr.io/app:1.0.0' = { name: 'b' }
            """;
        var files = new InMemoryFileExplorer();
        foreach (var folder in new[] { "a", "b", "c" })
        {
            files.GetFile(IOUri.FromFilePath($"/repo/{folder}/main.bicep")).WriteAllText(source);
            files.GetFile(IOUri.FromFilePath($"/repo/{folder}/bicepconfig.json")).WriteAllText(config);
        }

        var name = cli ? "bicepconfig.json" : "main.bicep";
        var original = cli ? config : source;
        var failingUri = IOUri.FromFilePath($"/repo/b/{name}");
        var failing = StrictMock.Of<IFileHandle>();
        if (failRead)
        {
            failing.Setup(x => x.OpenRead()).Throws(new IOException("Read failed."));
        }
        else
        {
            failing.Setup(x => x.OpenRead()).Returns(() => files.GetFile(failingUri).OpenRead());
            failing.Setup(x => x.ReplaceContentsAsync(It.IsAny<Func<Stream, CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new UnauthorizedAccessException("Write denied."));
        }

        var edits = StrictMock.Of<IFileExplorer>();
        edits.Setup(x => x.GetFile(It.IsAny<IOUri>())).Returns((IOUri uri) => uri == failingUri ? failing.Object : files.GetFile(uri));
        var services = new ServiceBuilder().WithFileExplorer(files).Build();
        var service = new DependencyUpdateService(
            edits.Object,
            services.Construct<ArtifactReferenceResolver>(),
            services.Construct<WorkspaceDependencyScanner>(),
            CreateArtifactProvider(new() { ["corp.azurecr.io/app"] = [new("2.0.0")] }).Object,
            CreateCliProvider(["2.0.0"]).Object,
            services.Construct<IBicepConfigurationManager>());

        var result = await UpdateAsync(service, ["/repo/a/main.bicep", "/repo/b/main.bicep", "/repo/c/main.bicep"],
            cli ? "bicep@2.0.0" : "br:corp.azurecr.io/app:2.0.0");

        var error = result.Errors.Should().ContainSingle().Which;
        error.Code.Should().Be(failRead ? "file-read-failed" : "file-write-failed");
        (error.Location?.File).Should().Be($"b/{name}");
        error.Message.Should().Contain(failRead ? "Read failed." : "Write denied.");
        string[] expectedFiles = failRead ? [] : [$"a/{name}"];
        result.ChangedFiles.Should().Equal(expectedFiles);
        result.Changes.Select(change => change.File).Should().Equal(Enumerable.Repeat($"a/{name}", failRead ? 0 : cli ? 1 : 2));
        files.GetFile(IOUri.FromFilePath($"/repo/a/{name}")).ReadAllText().Should().Be(failRead ? original : original.Replace("1.0.0", "2.0.0"));
        files.GetFile(failingUri).ReadAllText().Should().Be(original);
        files.GetFile(IOUri.FromFilePath($"/repo/c/{name}")).ReadAllText().Should().Be(original);
    }

    [TestMethod]
    public async Task UpdateAsync_LaterFileFailsVerificationAfterEarlierFilePlanned_WritesNeitherFile()
    {
        var originalA = "module m 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'm' }";
        var originalB = "module m 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'm' }";
        var modifiedB = "module m 'br:contoso.azurecr.io/modules/app:1.1.0' = { name: 'm' }";
        var files = new Dictionary<string, string>
        {
            ["/repo/a.bicep"] = originalA,
            ["/repo/b.bicep"] = originalB,
        };

        InMemoryFileExplorer? explorerRef = null;
        var artifactProvider = StrictMock.Of<IArtifactVersionProvider>();
        artifactProvider.Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "contoso.azurecr.io",
                "modules/app",
                It.IsAny<bool>(),
                "2.0.0",
                It.IsAny<CancellationToken>(),
                false,
                true))
            .ReturnsAsync(() =>
            {
                explorerRef!.GetFile(IOUri.FromFilePath("/repo/b.bicep")).WriteAllText(modifiedB);
                return new ArtifactVersionLookupResult([new("1.0.0"), new("2.0.0")]);
            });

        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);
        explorerRef = explorer;

        var result = await UpdateAsync(service, ["/repo/a.bicep", "/repo/b.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0");

        result.ChangedFiles.Should().BeEmpty();
        result.Changes.Should().BeEmpty();
        result.Errors.Should().ContainSingle(e =>
            e.Code == DependencyErrorCodes.InvalidInput &&
            e.Location == new DependencyLocation("b.bicep", 1, 10));
        explorer.GetFile(IOUri.FromFilePath("/repo/a.bicep")).ReadAllText().Should().Be(originalA);
        explorer.GetFile(IOUri.FromFilePath("/repo/b.bicep")).ReadAllText().Should().Be(modifiedB);
    }

    [TestMethod]
    public async Task UpdateAsync_TripleQuotedModuleLiteral_UpdatesTagPreservingDelimiters()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "module m '''br:contoso.azurecr.io/modules/app:1.0.0''' = { name: 'm' }",
        };
        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["contoso.azurecr.io/modules/app"] = [new("1.0.0"), new("2.0.0")],
        });

        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("main.bicep");
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText()
            .Should().Be("module m '''br:contoso.azurecr.io/modules/app:2.0.0''' = { name: 'm' }");
    }

    [TestMethod]
    public async Task UpdateAsync_EscapedVersionInModuleLiteral_ReturnsAccurateErrorWithoutWriting()
    {
        var original = @"module m 'br:contoso.azurecr.io/modules/app:\u{31}.0.0' = { name: 'm' }";
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = original,
        };
        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["contoso.azurecr.io/modules/app"] = [new("1.0.0"), new("2.0.0")],
        });

        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0");

        result.ChangedFiles.Should().BeEmpty();
        result.Errors.Should().ContainSingle(e =>
            e.Code == DependencyErrorCodes.InvalidInput &&
            e.Message.Contains("unescaped ':1.0.0' suffix", StringComparison.Ordinal) &&
            !e.Message.Contains("changed since scanning", StringComparison.Ordinal));
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(original);
    }

    [TestMethod]
    public async Task UpdateAsync_ProviderLookupFailures_PropagateExactErrorAndWriteNothing()
    {
        var originalMain = "module m 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'm' }";
        var originalConfig = """{ "bicep": { "version": "0.33.1" } }""";
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = originalConfig,
            ["/repo/main.bicep"] = originalMain,
        };

        var authError = new DependencyError(DependencyErrorCodes.RegistryAuthFailed, "401 Unauthorized");
        var artifactProvider = StrictMock.Of<IArtifactVersionProvider>();
        artifactProvider.Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "contoso.azurecr.io",
                "modules/app",
                It.IsAny<bool>(),
                "2.0.0",
                It.IsAny<CancellationToken>(),
                false,
                true))
            .ReturnsAsync(new ArtifactVersionLookupResult([], authError));

        var cdnError = new DependencyError(DependencyErrorCodes.CompilerReleaseLookupFailed, "503 Service Unavailable");
        var cliProvider = StrictMock.Of<ICliReleaseProvider>();
        cliProvider.Setup(x => x.ListReleasesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CliReleaseLookupResult([], cdnError));

        var (service, explorer) = CreateService(files, artifactProvider.Object, cliProvider.Object);

        var artResult = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0");
        artResult.ChangedFiles.Should().BeEmpty();
        artResult.Changes.Should().BeEmpty();
        artResult.Errors.Should().Equal(authError);

        // StrictMock ensures ReleaseExistsAsync is NOT called when ListReleasesAsync already returned an error.
        var cliResult = await UpdateAsync(service, ["/repo/main.bicep"], "bicep@0.34.44");
        cliResult.ChangedFiles.Should().BeEmpty();
        cliResult.Changes.Should().BeEmpty();
        cliResult.Errors.Should().Equal(cdnError);

        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(originalMain);
        explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be(originalConfig);
    }

    [TestMethod]
    public async Task UpdateAsync_TargetVersionNotFound_WritesNothing()
    {
        var originalMain = """
            module stg 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {
              name: 'stg'
            }
            """;
        var files = new Dictionary<string, string> { ["/repo/main.bicep"] = originalMain };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/avm/res/storage/storage-account"] = [new("0.6.0"), new("0.7.0")],
        });

        var (service, fileExplorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:9.9.9");

        result.ChangedFiles.Should().BeEmpty();
        result.Changes.Should().BeEmpty();
        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.TargetVersionNotFound);
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(originalMain);
    }

    [TestMethod]
    [DataRow("bicep@0.35.0-alpha.1", DependencyErrorCodes.InvalidInput)]
    [DataRow("bicep@latest", DependencyErrorCodes.InvalidInput)]
    [DataRow("bicep@0.34", DependencyErrorCodes.InvalidInput)]
    [DataRow("bicep@>=0.50.0", DependencyErrorCodes.InvalidInput)]
    [DataRow("bicep@0.50.0+build", DependencyErrorCodes.InvalidInput)]
    [DataRow("mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.7.0", DependencyErrorCodes.InvalidInput)]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account", DependencyErrorCodes.InvalidInput)]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:", DependencyErrorCodes.InvalidInput)]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", DependencyErrorCodes.InvalidInput)]
    [DataRow("ts:00000000-0000-0000-0000-000000000000/rg/spec:1.0.0", DependencyErrorCodes.InvalidInput)]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:latest", DependencyErrorCodes.NonComparableTag)]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:v1.2.3", DependencyErrorCodes.NonComparableTag)]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:1.2", DependencyErrorCodes.NonComparableTag)]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:01.2.3", DependencyErrorCodes.NonComparableTag)]
    public async Task UpdateAsync_InvalidOrNonComparableTarget_ReturnsExpectedErrorWithoutProviderCalls(string target, string expectedCode)
    {
        var originalMain = "module stg 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = { name: 'stg' }";
        var originalConfig = """{ "bicep": { "version": "0.33.1" } }""";
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = originalConfig,
            ["/repo/main.bicep"] = originalMain,
        };

        // Strict mocks with zero setups prove no network call occurs during preflight validation.
        var (service, fileExplorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var result = await UpdateAsync(service, ["/repo/main.bicep"], target);

        result.ChangedFiles.Should().BeEmpty();
        result.Changes.Should().BeEmpty();
        result.Errors.Should().ContainSingle(e => e.Code == expectedCode);
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(originalMain);
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be(originalConfig);
    }

    [TestMethod]
    public async Task UpdateAsync_CliRangePin_ReturnsNonExactCompilerPinWithLocation_AndFromIsolatesExactPin()
    {
        var originalRangeConfig = """{ "bicep": { "version": ">=0.33.0, <0.35.0" } }""";
        var originalExactConfig = """{ "bicep": { "version": "0.33.1" } }""";
        var files = new Dictionary<string, string>
        {
            ["/repo/app1/bicepconfig.json"] = originalExactConfig,
            ["/repo/app1/main.bicep"] = "param a string = 'a'",
            ["/repo/app2/bicepconfig.json"] = originalRangeConfig,
            ["/repo/app2/main.bicep"] = "param b string = 'b'",
        };

        var cliProvider = CreateCliProvider(["0.33.1", "0.34.44"]);
        var (service, fileExplorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, cliProvider.Object);

        // Without --from, the range pin blocks the update.
        var blocked = await UpdateAsync(service, ["/repo/app1/main.bicep", "/repo/app2/main.bicep"], "bicep@0.34.44");
        blocked.ChangedFiles.Should().BeEmpty();
        blocked.Changes.Should().BeEmpty();
        blocked.Errors.Should().ContainSingle(e =>
            e.Code == DependencyErrorCodes.NonExactCompilerPin &&
            e.Location == new DependencyLocation("app2/bicepconfig.json", 1, 25));
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/app1/bicepconfig.json")).ReadAllText().Should().Be(originalExactConfig);
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/app2/bicepconfig.json")).ReadAllText().Should().Be(originalRangeConfig);

        // With --from 0.33.1, the unrelated range in app2 is filtered out and app1 updates cleanly.
        var isolated = await UpdateAsync(service, ["/repo/app1/main.bicep", "/repo/app2/main.bicep"], "bicep@0.34.44", fromVersion: "0.33.1");
        isolated.Errors.Should().BeEmpty();
        isolated.ChangedFiles.Should().Equal("app1/bicepconfig.json");
        isolated.Changes.Should().Equal(new DependencyUpdateChange("app1/bicepconfig.json", "bicep", "0.33.1", "0.34.44", 1, 25));
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/app1/bicepconfig.json")).ReadAllText().Should().Be("""{ "bicep": { "version": "0.34.44" } }""");
        fileExplorer.GetFile(IOUri.FromFilePath("/repo/app2/bicepconfig.json")).ReadAllText().Should().Be(originalRangeConfig);
    }

    [TestMethod]
    public async Task UpdateAsync_MultipleCliConfigsInOneRequest_DeduplicatesSharedConfigAndUpdatesEligibleOnly()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/app1/bicepconfig.json"] = """{ "bicep": { "version": "0.33.1" } }""",
            ["/repo/app1/a.bicep"] = "param a string = 'a'",
            ["/repo/app1/b.bicep"] = "param b string = 'b'",
            ["/repo/app2/bicepconfig.json"] = """{ "bicep": { "version": "0.34.44" } }""",
            ["/repo/app2/main.bicep"] = "param c string = 'c'",
            ["/repo/app3/bicepconfig.json"] = """{ "bicep": { "version": "=0.32.0" } }""",
            ["/repo/app3/main.bicep"] = "param d string = 'd'",
        };

        var cliProvider = CreateCliProvider(["0.32.0", "0.33.1", "0.34.44"]);
        var (service, explorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, cliProvider.Object);

        var result = await UpdateAsync(
            service,
            ["/repo/app3/main.bicep", "/repo/app1/b.bicep", "/repo/app1/a.bicep", "/repo/app2/main.bicep"],
            "bicep@0.34.44");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("app1/bicepconfig.json", "app3/bicepconfig.json");
        result.Changes.Should().Equal(
            new DependencyUpdateChange("app1/bicepconfig.json", "bicep", "0.33.1", "0.34.44", 1, 25),
            new DependencyUpdateChange("app3/bicepconfig.json", "bicep", "0.32.0", "0.34.44", 1, 25));

        explorer.GetFile(IOUri.FromFilePath("/repo/app1/bicepconfig.json")).ReadAllText().Should().Be("""{ "bicep": { "version": "0.34.44" } }""");
        explorer.GetFile(IOUri.FromFilePath("/repo/app2/bicepconfig.json")).ReadAllText().Should().Be("""{ "bicep": { "version": "0.34.44" } }""");
        explorer.GetFile(IOUri.FromFilePath("/repo/app3/bicepconfig.json")).ReadAllText().Should().Be("""{ "bicep": { "version": "0.34.44" } }""");
    }

    [TestMethod]
    [DataRow(true, null)]
    [DataRow(false, DependencyErrorCodes.TargetVersionNotFound)]
    public async Task UpdateAsync_CliReleaseFallbackCheck_HandlesFoundAndMissingOlderRelease(bool existsViaFallback, string? expectedErrorCode)
    {
        var originalConfig = """{ "bicep": { "version": "0.30.0" } }""";
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = originalConfig,
            ["/repo/main.bicep"] = "param p string = 'ok'",
        };

        var cliProvider = CreateCliProvider(
            ["0.34.44"],
            extraExistingVersions: existsViaFallback ? ["0.31.92"] : [],
            allowFallbackCheck: true);
        var (service, explorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, cliProvider.Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "bicep@0.31.92");

        cliProvider.Verify(x => x.ReleaseExistsAsync("0.31.92", It.IsAny<CancellationToken>()), Times.Once);

        if (expectedErrorCode is null)
        {
            result.Errors.Should().BeEmpty();
            result.ChangedFiles.Should().Equal("bicepconfig.json");
            explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be("""{ "bicep": { "version": "0.31.92" } }""");
        }
        else
        {
            result.ChangedFiles.Should().BeEmpty();
            result.Errors.Should().ContainSingle(e => e.Code == expectedErrorCode);
            explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be(originalConfig);
        }
    }

    [TestMethod]
    public async Task UpdateAsync_AmbiguousAliasAcrossConfigs_FailsWhenBothIncluded_AndSucceedsWhenOneExcluded()
    {
        var app1Config = """
            {
              "moduleAliases": {
                "br": {
                  "corp": { "registry": "reg1.azurecr.io", "modulePath": "mods" }
                }
              }
            }
            """;
        var app2Config = """
            {
              "moduleAliases": {
                "br": {
                  "corp": { "registry": "reg2.azurecr.io", "modulePath": "mods" }
                }
              }
            }
            """;
        var app1Main = "module m 'br/corp:app:1.0.0' = { name: 'm' }";
        var app2Main = "module m 'br/corp:app:1.0.0' = { name: 'm' }";
        var files = new Dictionary<string, string>
        {
            ["/repo/app1/bicepconfig.json"] = app1Config,
            ["/repo/app1/main.bicep"] = app1Main,
            ["/repo/app2/bicepconfig.json"] = app2Config,
            ["/repo/app2/main.bicep"] = app2Main,
        };

        // 1. Both included -> ambiguous-dependency, zero writes, zero provider calls.
        var (service1, explorer1) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var ambiguous = await UpdateAsync(service1, ["/repo/app1/main.bicep", "/repo/app2/main.bicep"], "br/corp:app:2.0.0");

        ambiguous.ChangedFiles.Should().BeEmpty();
        ambiguous.Changes.Should().BeEmpty();
        ambiguous.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.AmbiguousDependency);
        explorer1.GetFile(IOUri.FromFilePath("/repo/app1/main.bicep")).ReadAllText().Should().Be(app1Main);
        explorer1.GetFile(IOUri.FromFilePath("/repo/app2/main.bicep")).ReadAllText().Should().Be(app2Main);

        // 2. Excluding app2/** disambiguates the alias to reg1.azurecr.io and updates app1 only.
        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["reg1.azurecr.io/mods/app"] = [new("1.0.0"), new("2.0.0")],
        });
        var (service2, explorer2) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var disambiguated = await UpdateAsync(
            service2,
            ["/repo/app1/main.bicep", "/repo/app2/main.bicep"],
            "br/corp:app:2.0.0",
            excludePatterns: ["app2/**"]);

        disambiguated.Errors.Should().BeEmpty();
        disambiguated.ChangedFiles.Should().Equal("app1/main.bicep");
        explorer2.GetFile(IOUri.FromFilePath("/repo/app1/main.bicep")).ReadAllText().Should().Be("module m 'br/corp:app:2.0.0' = { name: 'm' }");
        explorer2.GetFile(IOUri.FromFilePath("/repo/app2/main.bicep")).ReadAllText().Should().Be(app2Main);
    }

    [TestMethod]
    public async Task UpdateAsync_TransitiveLocalModuleConflictingAlias_ResolvesTargetFromEntryPointOnly()
    {
        var entryConfig = """
            {
              "moduleAliases": {
                "br": {
                  "corp": {
                    "registry": "reg1.azurecr.io",
                    "modulePath": "mods"
                  }
                }
              }
            }
            """;
        var childConfig = """
            {
              "moduleAliases": {
                "br": {
                  "corp": {
                    "registry": "reg2.azurecr.io",
                    "modulePath": "mods"
                  }
                }
              }
            }
            """;
        var entryMain = """
            module local './child/child.bicep' = { name: 'local' }
            module m 'br/corp:app:1.0.0' = { name: 'm' }
            """;
        var childMain = "module m 'br/corp:app:1.0.0' = { name: 'm' }";
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = entryConfig,
            ["/repo/main.bicep"] = entryMain,
            ["/repo/child/bicepconfig.json"] = childConfig,
            ["/repo/child/child.bicep"] = childMain,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["reg1.azurecr.io/mods/app"] = [new("1.0.0"), new("2.0.0")],
        });
        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br/corp:app:2.0.0");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("main.bicep");
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Contain("br/corp:app:2.0.0");
        explorer.GetFile(IOUri.FromFilePath("/repo/child/child.bicep")).ReadAllText().Should().Be(childMain);
    }

    [TestMethod]
    public async Task UpdateAsync_ExcludedParentStillTraversesToIncludedChild_AndExcludedLatestDoesNotBlock()
    {
        var excludedParent = """
            module child '../shared/child.bicep' = {
              name: 'child'
            }
            module latest 'br:contoso.azurecr.io/modules/app:latest' = {
              name: 'latest'
            }
            """;
        var files = new Dictionary<string, string>
        {
            ["/repo/tests/main.test.bicep"] = excludedParent,
            ["/repo/shared/child.bicep"] = "module app 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'app' }",
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["contoso.azurecr.io/modules/app"] = [new("1.0.0"), new("2.0.0")],
        });

        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var result = await UpdateAsync(
            service,
            ["/repo/tests/main.test.bicep"],
            "br:contoso.azurecr.io/modules/app:2.0.0",
            excludePatterns: ["tests/**"]);

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("shared/child.bicep");
        explorer.GetFile(IOUri.FromFilePath("/repo/tests/main.test.bicep")).ReadAllText().Should().Be(excludedParent);
        explorer.GetFile(IOUri.FromFilePath("/repo/shared/child.bicep")).ReadAllText().Should().Be("module app 'br:contoso.azurecr.io/modules/app:2.0.0' = { name: 'app' }");
    }

    [TestMethod]
    public async Task UpdateAsync_ExcludedSiblingModule_LeavesFileUnchanged()
    {
        const string shared = "module app 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'app' }";
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "module shared '../shared/mod.bicep' = { name: 'shared' }",
            ["/shared/mod.bicep"] = shared,
        };
        var (service, explorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0", excludePatterns: ["../shared/mod.bicep"]);

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.NoMatchingOccurrences);
        explorer.GetFile(IOUri.FromFilePath("/shared/mod.bicep")).ReadAllText().Should().Be(shared);
    }

    [TestMethod]
    public async Task UpdateAsync_CurrentVersionAndOpaqueTagWithoutFrom_ReportsNoMatchingOccurrences()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = """
                module current 'br:contoso.azurecr.io/modules/app:2.0.0' = { name: 'current' }
                module opaque 'br:contoso.azurecr.io/modules/app:latest' = { name: 'opaque' }
                """,
        };
        var (service, _) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0");

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.NoMatchingOccurrences);
    }

    [TestMethod]
    [DataRow(true, null, null, 0, 0)]
    [DataRow(false, null, DependencyErrorCodes.NonComparableTag, 1, 18)]
    [DataRow(true, "1.0.0", null, 0, 0)]
    public async Task UpdateAsync_NonComparableTagPreflight_Parameterized(
        bool includeSemVerOccurrence,
        string? fromVersion,
        string? expectedErrorCode,
        int expectedErrorLine,
        int expectedErrorColumn)
    {
        var originalMain = includeSemVerOccurrence
            ? """
                module v1 'br:contoso.azurecr.io/modules/app:1.0.0' = {
                  name: 'v1'
                }
                module latestMod 'br:contoso.azurecr.io/modules/app:latest' = {
                  name: 'latestMod'
                }
                """
            : """
                module latestMod 'br:contoso.azurecr.io/modules/app:latest' = {
                  name: 'latestMod'
                }
                """;

        var artifactProvider = expectedErrorCode is null
            ? CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
            {
                ["contoso.azurecr.io/modules/app"] = [new("1.0.0"), new("2.0.0")],
            })
            : StrictMock.Of<IArtifactVersionProvider>();

        var (service, explorer) = CreateService(
            new Dictionary<string, string> { ["/repo/main.bicep"] = originalMain },
            artifactProvider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0", fromVersion: fromVersion);

        if (expectedErrorCode is not null)
        {
            result.ChangedFiles.Should().BeEmpty();
            result.Changes.Should().BeEmpty();
            result.Errors.Should().ContainSingle(e =>
                e.Code == expectedErrorCode &&
                e.Location == new DependencyLocation("main.bicep", expectedErrorLine, expectedErrorColumn));
            explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(originalMain);
        }
        else
        {
            result.Errors.Should().BeEmpty();
            result.ChangedFiles.Should().Equal("main.bicep");
            result.Changes.Should().Equal(new DependencyUpdateChange("main.bicep", "br:contoso.azurecr.io/modules/app", "1.0.0", "2.0.0", 1, 11));
            explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be("""
                module v1 'br:contoso.azurecr.io/modules/app:2.0.0' = {
                  name: 'v1'
                }
                module latestMod 'br:contoso.azurecr.io/modules/app:latest' = {
                  name: 'latestMod'
                }
                """);
        }
    }

    [TestMethod]
    [DataRow("2.0.0", "2.0.0", "1.2.0", true)]
    [DataRow("latest", "latest", "1.2.0", true)]
    [DataRow("1.2.0", "1.2.0", "latest", true)]
    [DataRow("v1.2.0", "v1.2.0", "v1.3.0", true)]
    [DataRow("latest", "latest", "latest", false)]
    public async Task UpdateAsync_WithExplicitFrom_AllowsDowngradesAndOpaqueTagMigrations(
        string currentTag,
        string fromVersion,
        string targetTag,
        bool shouldUpdate)
    {
        var originalMain = $"module m 'br:contoso.azurecr.io/modules/app:{currentTag}' = {{ name: 'm' }}";
        var artifactProvider = shouldUpdate
            ? CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
            {
                ["contoso.azurecr.io/modules/app"] = [new("1.2.0"), new("2.0.0"), new("latest"), new("v1.3.0")],
            })
            : StrictMock.Of<IArtifactVersionProvider>();

        var (service, explorer) = CreateService(
            new Dictionary<string, string> { ["/repo/main.bicep"] = originalMain },
            artifactProvider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(
            service,
            ["/repo/main.bicep"],
            $"br:contoso.azurecr.io/modules/app:{targetTag}",
            fromVersion: fromVersion);

        if (shouldUpdate)
        {
            result.Errors.Should().BeEmpty();
            result.ChangedFiles.Should().Equal("main.bicep");
            result.Changes.Should().Equal(new DependencyUpdateChange("main.bicep", "br:contoso.azurecr.io/modules/app", currentTag, targetTag, 1, 10));
            explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText()
                .Should().Be($"module m 'br:contoso.azurecr.io/modules/app:{targetTag}' = {{ name: 'm' }}");
        }
        else
        {
            result.ChangedFiles.Should().BeEmpty();
            result.Changes.Should().BeEmpty();
            result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.NoMatchingOccurrences);
            explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(originalMain);
        }
    }

    [TestMethod]
    [DataRow("garbage")]
    [DataRow(">=0.33.1")]
    [DataRow("0.33.1-preview")]
    [DataRow("0.33.1+build")]
    public async Task UpdateAsync_InvalidCliFromVersion_ReturnsInvalidInput(string from)
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "bicep": { "version": "0.33.1" } }""",
            ["/repo/main.bicep"] = "",
        };
        var (service, _) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "bicep@0.50.0", fromVersion: from);

        result.Errors.Should().ContainSingle().Which.Code.Should().Be(DependencyErrorCodes.InvalidInput);
        result.ChangedFiles.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("=0.33.1", "0.33.1", "0.34.44", true)]
    [DataRow("=0.33.1", "=0.33.1", "0.34.44", true)]
    [DataRow("0.33", "0.33", "0.34.44", true)]
    [DataRow("0.33", "0.33.0", "0.34.44", true)]
    [DataRow("0.34.44", null, "0.34.44", false)]
    [DataRow("0.34.44", "0.34.44", "0.34.44", false)]
    [DataRow("0.35.0", null, "0.34.44", false)]
    [DataRow("0.35.0", "0.35.0", "0.34.44", true)]
    [DataRow("0.33.1", "0.32.0", "0.34.44", false)]
    public async Task UpdateAsync_CliPinMatchingAndNoOpCases_Parameterized(
        string rawConstraint,
        string? fromVersion,
        string targetVersion,
        bool shouldUpdate)
    {
        var originalConfig = $$"""{ "bicep": { "version": "{{rawConstraint}}" } }""";
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = originalConfig,
            ["/repo/main.bicep"] = "param a string = 'a'",
        };

        var cliProvider = shouldUpdate
            ? CreateCliProvider(["0.33.0", "0.33.1", "0.34.44"])
            : StrictMock.Of<ICliReleaseProvider>();
        var (service, explorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, cliProvider.Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], $"bicep@{targetVersion}", fromVersion: fromVersion);

        if (shouldUpdate)
        {
            result.Errors.Should().BeEmpty();
            result.ChangedFiles.Should().Equal("bicepconfig.json");
            explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be($$"""{ "bicep": { "version": "{{targetVersion}}" } }""");
        }
        else
        {
            result.ChangedFiles.Should().BeEmpty();
            result.Changes.Should().BeEmpty();
            result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.NoMatchingOccurrences);
            explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be(originalConfig);
        }
    }

    [TestMethod]
    public async Task UpdateAsync_IncompleteGraph_RefusesToWriteWithExactErrorLocation()
    {
        var originalMain = """
            module missing './missing.bicep' = {
              name: 'missing'
            }
            module stg 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {
              name: 'stg'
            }
            """;
        var files = new Dictionary<string, string> { ["/repo/main.bicep"] = originalMain };

        var (service, explorer) = CreateService(files, StrictMock.Of<IArtifactVersionProvider>().Object, StrictMock.Of<ICliReleaseProvider>().Object);
        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.7.0");

        result.ChangedFiles.Should().BeEmpty();
        result.Changes.Should().BeEmpty();
        result.Errors.Should().ContainSingle(e =>
            e.Code == DependencyErrorCodes.InvalidInput &&
            e.Location == new DependencyLocation("main.bicep", 1, 16));
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be(originalMain);
    }

    [TestMethod]
    [DataRow("br:contoso.azurecr.io/bicep/modules/storage:1.2.0")]
    [DataRow("br:CONTOSO.AZURECR.IO/bicep/modules/storage:1.2.0")]
    [DataRow("oci:contoso.azurecr.io/bicep/modules/storage:1.2.0")]
    [DataRow("company::storage:1.2.0")]
    public async Task UpdateAsync_EquivalentTargetSpellings_ResolveAndPreserveSourceSpelling(string targetDependency)
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
                  "artifacts": {
                    "aliases": {
                      "company": { "type": "oci", "registry": "contoso.azurecr.io", "repositoryPrefix": "bicep/modules" }
                    }
                  }
                }
                """,
            ["/repo/main.bicep"] = """
                module aliased 'company::storage:1.0.0' = {
                  name: 'aliased'
                }
                module canonical 'br:contoso.azurecr.io/bicep/modules/storage:1.0.0' = {
                  name: 'canonical'
                }
                """,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["contoso.azurecr.io/bicep/modules/storage"] = [new("1.0.0"), new("1.2.0")],
        });
        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], targetDependency);

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("main.bicep");
        result.Changes.Should().Equal(
            new DependencyUpdateChange("main.bicep", "br:contoso.azurecr.io/bicep/modules/storage", "1.0.0", "1.2.0", 1, 16),
            new DependencyUpdateChange("main.bicep", "br:contoso.azurecr.io/bicep/modules/storage", "1.0.0", "1.2.0", 4, 18));

        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be("""
            module aliased 'company::storage:1.2.0' = {
              name: 'aliased'
            }
            module canonical 'br:contoso.azurecr.io/bicep/modules/storage:1.2.0' = {
              name: 'canonical'
            }
            """);
    }

    [TestMethod]
    public async Task UpdateAsync_RegistryWithPort_UpdatesTargetWithoutConfusingPortAndTag()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "module m 'br:localhost:5000/modules/app:1.0.0' = { name: 'm' }",
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["localhost:5000/modules/app"] = [new("1.0.0"), new("2.0.0")],
        });
        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:localhost:5000/modules/app:2.0.0");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("main.bicep");
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be("module m 'br:localhost:5000/modules/app:2.0.0' = { name: 'm' }");
    }

    [TestMethod]
    public async Task UpdateAsync_ExplicitExtension_SameLineJsonExtensions_AndLengthGrowthShrinkInSameFile()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "extensions": { "graphA": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview", "graphB": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.100-preview" } }""",
            ["/repo/main.bicep"] = """
                extension 'br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview' as directGraph
                extension graphA
                extension graphB
                """,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0"] = [new("0.1.8-preview"), new("0.1.100-preview"), new("0.2.0")],
        });
        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("bicepconfig.json", "main.bicep");
        result.Changes.Should().HaveCount(3);
        result.Changes.Where(c => c.File == "bicepconfig.json").Select(c => c.Column).Distinct().Should().HaveCount(2);

        explorer.GetFile(IOUri.FromFilePath("/repo/bicepconfig.json")).ReadAllText().Should().Be(
            """{ "extensions": { "graphA": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0", "graphB": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0" } }""");
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be("""
            extension 'br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.2.0' as directGraph
            extension graphA
            extension graphB
            """);
    }

    [TestMethod]
    public async Task UpdateAsync_DigestAndTestReferences_AreLeftUntouchedWhileSupportedTaggedModuleUpdates()
    {
        const string digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "experimentalFeaturesEnabled": { "testFramework": true } }""",
            ["/repo/main.bicep"] = $$"""
                module tagged 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'tagged' }
                module pinned 'br:contoso.azurecr.io/modules/app@{{digest}}' = { name: 'pinned' }
                test smoke 'br:contoso.azurecr.io/modules/app:1.0.0' = {}
                """,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["contoso.azurecr.io/modules/app"] = [new("1.0.0"), new("2.0.0")],
        });
        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var result = await UpdateAsync(service, ["/repo/main.bicep"], "br:contoso.azurecr.io/modules/app:2.0.0");

        result.Errors.Should().BeEmpty();
        result.ChangedFiles.Should().Equal("main.bicep");
        result.Changes.Should().Equal(new DependencyUpdateChange("main.bicep", "br:contoso.azurecr.io/modules/app", "1.0.0", "2.0.0", 1, 15));
        explorer.GetFile(IOUri.FromFilePath("/repo/main.bicep")).ReadAllText().Should().Be($$"""
            module tagged 'br:contoso.azurecr.io/modules/app:2.0.0' = { name: 'tagged' }
            module pinned 'br:contoso.azurecr.io/modules/app@{{digest}}' = { name: 'pinned' }
            test smoke 'br:contoso.azurecr.io/modules/app:1.0.0' = {}
            """);
    }

    [TestMethod]
    public async Task UpdateAsync_PrereleaseNumericPrecedence_BicepparamExtends_CompileTimeImport_AndEntryPointOrderInvariance()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "experimentalFeaturesEnabled": { "extendableParamFiles": true } }""",
            ["/repo/shared.bicep"] = """
                import { helper } from 'br:contoso.azurecr.io/modules/app:1.0.0-rc.2'
                module m 'br:contoso.azurecr.io/modules/app:1.0.0-rc.2' = { name: 'm' }
                """,
            ["/repo/a.bicep"] = "module s './shared.bicep' = { name: 's' }",
            ["/repo/b.bicep"] = "module s './shared.bicep' = { name: 's' }",
            ["/repo/base.bicepparam"] = "using 'br:contoso.azurecr.io/modules/app:1.0.0-rc.2'",
            ["/repo/child.bicepparam"] = "extends './base.bicepparam'",
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["contoso.azurecr.io/modules/app"] = [new("1.0.0-rc.2"), new("1.0.0-rc.10"), new("1.0.0")],
        });
        var (service, explorer) = CreateService(files, artifactProvider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        // Pass reversed and duplicate entry points; shared.bicep and base.bicepparam must still update once in deterministic order.
        var step1 = await UpdateAsync(
            service,
            ["/repo/child.bicepparam", "/repo/b.bicep", "/repo/a.bicep", "/repo/a.bicep"],
            "br:contoso.azurecr.io/modules/app:1.0.0-rc.10");

        step1.Errors.Should().BeEmpty();
        step1.ChangedFiles.Should().Equal("base.bicepparam", "shared.bicep");
        step1.Changes.Should().Equal(
            new DependencyUpdateChange("base.bicepparam", "br:contoso.azurecr.io/modules/app", "1.0.0-rc.2", "1.0.0-rc.10", 1, 7),
            new DependencyUpdateChange("shared.bicep", "br:contoso.azurecr.io/modules/app", "1.0.0-rc.2", "1.0.0-rc.10", 1, 24),
            new DependencyUpdateChange("shared.bicep", "br:contoso.azurecr.io/modules/app", "1.0.0-rc.2", "1.0.0-rc.10", 2, 10));

        // Reverse transition rc.10 -> rc.2 is rejected as no-matching-occurrences.
        var reverse = await UpdateAsync(service, ["/repo/a.bicep"], "br:contoso.azurecr.io/modules/app:1.0.0-rc.2");
        reverse.ChangedFiles.Should().BeEmpty();
        reverse.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.NoMatchingOccurrences);

        // Stable release 1.0.0 > 1.0.0-rc.10 succeeds.
        var step2 = await UpdateAsync(service, ["/repo/child.bicepparam", "/repo/a.bicep"], "br:contoso.azurecr.io/modules/app:1.0.0");
        step2.Errors.Should().BeEmpty();
        explorer.GetFile(IOUri.FromFilePath("/repo/base.bicepparam")).ReadAllText().Should().Be("using 'br:contoso.azurecr.io/modules/app:1.0.0'");
        explorer.GetFile(IOUri.FromFilePath("/repo/shared.bicep")).ReadAllText().Should().Be("""
            import { helper } from 'br:contoso.azurecr.io/modules/app:1.0.0'
            module m 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'm' }
            """);
    }

    private static Task<DependencyUpdateResult> UpdateAsync(
        DependencyUpdateService service,
        IEnumerable<string> entryPointPaths,
        string targetDependency,
        string? fromVersion = null,
        IEnumerable<string>? excludePatterns = null,
        CancellationToken cancellationToken = default)
        => service.UpdateAsync(
            new DependencyUpdateRequest(
                EntryPointUris: [.. entryPointPaths.Select(IOUri.FromFilePath)],
                WorkingDirectoryUri: RepoRoot,
                Target: targetDependency.StartsWith("bicep@", StringComparison.Ordinal)
                    ? new CliDependencyUpdateTarget(targetDependency["bicep@".Length..])
                    : new ArtifactDependencyUpdateTarget(targetDependency),
                FromVersion: fromVersion,
                ExcludePatterns: excludePatterns is null ? [] : [.. excludePatterns]),
            cancellationToken);

    private static (DependencyUpdateService Service, InMemoryFileExplorer FileExplorer) CreateService(
        IDictionary<string, string> files,
        IArtifactVersionProvider artifactVersionProvider,
        ICliReleaseProvider cliReleaseProvider)
    {
        var fileExplorer = new InMemoryFileExplorer();
        foreach (var (path, content) in files)
        {
            fileExplorer.GetFile(IOUri.FromFilePath(path)).EnsureExists().WriteAllText(content);
        }

        var services = new ServiceBuilder()
            .WithFileExplorer(fileExplorer)
            .WithRegistration(s =>
            {
                s.AddSingleton(artifactVersionProvider);
                s.AddSingleton(cliReleaseProvider);
            })
            .Build();

        return (services.Construct<DependencyUpdateService>(), fileExplorer);
    }

    private static Mock<IArtifactVersionProvider> CreateArtifactProvider(
        Dictionary<string, ImmutableArray<ArtifactVersionInfo>> versionsByName)
    {
        var mock = StrictMock.Of<IArtifactVersionProvider>();
        foreach (var (key, versions) in versionsByName)
        {
            var slashIndex = key.IndexOf('/');
            var registry = key[..slashIndex];
            var repo = key[(slashIndex + 1)..];
            mock.Setup(x => x.ListVersionsAsync(
                    It.IsAny<CloudConfiguration>(),
                    registry,
                    repo,
                    It.IsAny<bool>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>(),
                    false,
                    true))
                .ReturnsAsync(new ArtifactVersionLookupResult(versions));
        }

        return mock;
    }

    private static Mock<ICliReleaseProvider> CreateCliProvider(
        IEnumerable<string> versions,
        IEnumerable<string>? extraExistingVersions = null,
        bool allowFallbackCheck = false)
    {
        var versionList = versions.ToImmutableArray();
        var releases = versionList.Select(v => new CliReleaseInfo(v)).ToImmutableArray();
        var mock = StrictMock.Of<ICliReleaseProvider>();
        mock.Setup(x => x.ListReleasesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CliReleaseLookupResult(releases));

        if (allowFallbackCheck)
        {
            var versionSet = new HashSet<string>(versionList, StringComparer.Ordinal);
            if (extraExistingVersions is not null)
            {
                versionSet.UnionWith(extraExistingVersions);
            }

            mock.Setup(x => x.ReleaseExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string version, CancellationToken _) => new CliReleaseExistenceResult(versionSet.Contains(version)));
        }

        return mock;
    }
}
