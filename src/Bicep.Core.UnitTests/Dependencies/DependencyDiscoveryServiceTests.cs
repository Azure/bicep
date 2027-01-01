// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Artifacts.Codecs;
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
public class DependencyDiscoveryServiceTests
{
    private static readonly IOUri RepoRoot = IOUri.FromFilePath("/repo/");

    [TestMethod]
    public async Task DiscoverAsync_AvmStyleProject_DiscoversAllSupportedAndUnsupportedReferencesAndCliPin()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "bicep": {
                    "version": "0.33.1"
                  },
                  "moduleAliases": {
                    "br": {
                      "public": {
                        "registry": "mcr.microsoft.com",
                        "modulePath": "bicep"
                      }
                    }
                  },
                  "extensions": {
                    "microsoftGraphV1": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview"
                  },
                  "implicitExtensions": [
                    "microsoftGraphV1"
                  ]
                }
                """,
            ["/repo/main.bicep"] = """
                import { helper } from 'br/public:avm/utl/types/avm-common-types:0.5.0'
                extension 'br:mcr.microsoft.com/bicep/extensions/kubernetes/v1:1.0.0'

                module localNet './modules/network.bicep' = {
                  name: 'net'
                }

                module stg 'br/public:avm/res/storage/storage-account:0.6.0' = {
                  name: 'stg'
                }

                module latestMod 'br:mcr.microsoft.com/bicep/avm/res/key-vault/vault:latest' = {
                  name: 'kv'
                }

                module digestMod 'br:mcr.microsoft.com/bicep/avm/res/web/site@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef' = {
                  name: 'web'
                }

                module tsMod 'ts:00000000-0000-0000-0000-000000000000/myRg/mySpec:1.0.0' = {
                  name: 'ts'
                }

                test myTest 'br/public:avm/res/storage/storage-account:0.6.0' = {}
                """,
            ["/repo/modules/network.bicep"] = """
                module vnet 'br/public:avm/res/network/virtual-network:0.5.1' = {
                  name: 'vnet'
                }
                """,
            ["/repo/main.bicepparam"] = """
                using 'br/public:avm/res/storage/storage-account:0.6.1'
                """,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/avm/res/storage/storage-account"] =
            [
                new("0.6.0", DateTimeOffset.Parse("2025-01-01T00:00:00Z")),
                new("0.6.1", DateTimeOffset.Parse("2025-01-15T00:00:00Z")),
                new("0.14.3", DateTimeOffset.Parse("2025-03-01T00:00:00Z")),
            ],
            ["mcr.microsoft.com/bicep/avm/res/network/virtual-network"] = [new("0.5.1"), new("0.6.0")],
            ["mcr.microsoft.com/bicep/avm/utl/types/avm-common-types"] = [new("0.5.0"), new("0.6.0")],
            ["mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0"] = [new("0.1.8-preview"), new("0.1.9-preview")],
            ["mcr.microsoft.com/bicep/extensions/kubernetes/v1"] = [new("1.0.0"), new("1.1.0")],
        });
        var cliProvider = CreateCliProvider(["0.33.1", "0.33.93", "0.34.44"]);

        var service = CreateService(files, artifactProvider.Object, cliProvider.Object);
        var result = await service.DiscoverAsync(
            new DependencyDiscoveryRequest(
                EntryPointUris: [IOUri.FromFilePath("/repo/main.bicep"), IOUri.FromFilePath("/repo/main.bicepparam")],
                WorkingDirectoryUri: RepoRoot,
                KindFilter: DependencyKindFilter.All,
                ExcludePatterns: []),
            CancellationToken.None);

        result.Errors.Should().BeEmpty();

        // Storage account module referenced from main.bicep (checked), main.bicepparam (checked), and test block (unsupported).
        var storageDep = result.Dependencies.Should().ContainSingle(d =>
            d.Kind == DependencyKind.Artifact &&
            d.Type == ArtifactDependencyType.Module &&
            d.Name == "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account").Subject;
        storageDep.Versions.Select(v => v.Version).Should().Equal("0.6.0", "0.6.1", "0.14.3");
        storageDep.Versions.Select(v => v.Target).Should().Equal(
            "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0",
            "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.1",
            "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.3");
        storageDep.Occurrences.Should().HaveCount(3);
        storageDep.Occurrences.Should().ContainSingle(o =>
            o.Location.File == "main.bicep" &&
            o.Location.Line == 8 &&
            o.Location.Column == 12 &&
            o.Reference == "br/public:avm/res/storage/storage-account:0.6.0" &&
            o.Version == "0.6.0" &&
            o.Status == DependencyOccurrenceStatus.Checked);
        storageDep.Occurrences.Should().ContainSingle(o =>
            o.Location.File == "main.bicepparam" &&
            o.Version == "0.6.1" &&
            o.Status == DependencyOccurrenceStatus.Checked);
        storageDep.Occurrences.Should().ContainSingle(o =>
            o.Location.File == "main.bicep" &&
            o.Status == DependencyOccurrenceStatus.Unsupported &&
            o.Reason == DependencyUnsupportedReasons.ReferenceKindNotSupported);

        // Local child module network.bicep was followed.
        result.Dependencies.Should().ContainSingle(d =>
            d.Name == "br:mcr.microsoft.com/bicep/avm/res/network/virtual-network" &&
            d.Occurrences.Single().Location.File == "modules/network.bicep");

        // Compile-time import from OCI.
        result.Dependencies.Should().ContainSingle(d =>
            d.Name == "br:mcr.microsoft.com/bicep/avm/utl/types/avm-common-types" &&
            d.Occurrences.Single().Version == "0.5.0");

        // Implicit extension attributed to bicepconfig.json (deduplicated across files).
        var graphExt = result.Dependencies.Should().ContainSingle(d =>
            d.Type == ArtifactDependencyType.Extension &&
            d.Name == "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0").Subject;
        var graphOcc = graphExt.Occurrences.Should().ContainSingle().Subject;
        graphOcc.Location.File.Should().Be("bicepconfig.json");
        graphOcc.Version.Should().Be("0.1.8-preview");
        graphOcc.Status.Should().Be(DependencyOccurrenceStatus.Checked);

        // Inline extension in main.bicep.
        result.Dependencies.Should().ContainSingle(d =>
            d.Type == ArtifactDependencyType.Extension &&
            d.Name == "br:mcr.microsoft.com/bicep/extensions/kubernetes/v1" &&
            d.Occurrences.Single().Location.File == "main.bicep");

        // Unsupported references: non-comparable tag, digest, template spec.
        result.Dependencies.Should().ContainSingle(d =>
            d.Name == "br:mcr.microsoft.com/bicep/avm/res/key-vault/vault" &&
            d.Occurrences.Single().Status == DependencyOccurrenceStatus.Unsupported &&
            d.Occurrences.Single().Reason == DependencyUnsupportedReasons.NonComparableTag);
        result.Dependencies.Should().ContainSingle(d =>
            d.Name == "br:mcr.microsoft.com/bicep/avm/res/web/site" &&
            d.Occurrences.Single().Status == DependencyOccurrenceStatus.Unsupported &&
            d.Occurrences.Single().Reason == DependencyUnsupportedReasons.DigestReference);
        result.Dependencies.Should().ContainSingle(d =>
            d.Name == "ts:00000000-0000-0000-0000-000000000000/myRg/mySpec" &&
            d.Occurrences.Single().Status == DependencyOccurrenceStatus.Unsupported &&
            d.Occurrences.Single().Reason == DependencyUnsupportedReasons.TemplateSpec);

        // CLI dependency entry.
        var cliDep = result.Dependencies.Should().ContainSingle(d => d.Kind == DependencyKind.Compiler && d.Name == "bicep").Subject;
        cliDep.Type.Should().BeNull();
        cliDep.Versions.Select(v => v.Version).Should().Equal("0.33.1", "0.33.93", "0.34.44");
        cliDep.Versions.Select(v => v.Target).Should().Equal("0.33.1", "0.33.93", "0.34.44");
        cliDep.Occurrences.Should().ContainSingle(o =>
            o.Location.File == "bicepconfig.json" &&
            o.Version == "0.33.1" &&
            o.Status == DependencyOccurrenceStatus.Checked);
    }

    [TestMethod]
    public async Task DiscoverAsync_ExcludedSiblingModule_SkipsRegistryLookup()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "module shared '../shared/mod.bicep' = { name: 'shared' }",
            ["/shared/mod.bicep"] = "module app 'br:contoso.azurecr.io/modules/app:1.0.0' = { name: 'app' }",
        };

        var result = await DiscoverAsync(files, CreateArtifactProvider([]).Object, CreateCliProvider([]).Object, excludePatterns: ["../shared/**"]);

        result.Errors.Should().BeEmpty();
        result.Dependencies.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DiscoverAsync_ExcludedFile_IsStillTraversedForChildModules_ButNotReported()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/tests/e2e/main.test.bicep"] = """
                module tested '../../main.bicep' = {
                  name: 'tested'
                }

                module testHelper 'br:mcr.microsoft.com/bicep/test-helper:1.0.0' = {
                  name: 'helper'
                }
                """,
            ["/repo/main.bicep"] = """
                module stg 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {
                  name: 'stg'
                }
                """,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/avm/res/storage/storage-account"] = [new("0.6.0"), new("0.7.0")],
        });
        var cliProvider = CreateCliProvider(["0.33.93"]);

        var service = CreateService(files, artifactProvider.Object, cliProvider.Object);
        var result = await service.DiscoverAsync(
            new DependencyDiscoveryRequest(
                EntryPointUris: [IOUri.FromFilePath("/repo/tests/e2e/main.test.bicep")],
                WorkingDirectoryUri: RepoRoot,
                KindFilter: DependencyKindFilter.All,
                ExcludePatterns: ["tests/**"]),
            CancellationToken.None);

        result.Errors.Should().BeEmpty();
        result.Dependencies.Select(d => d.Name).Should().Equal("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account");
    }

    [TestMethod]
    public async Task DiscoverAsync_ExcludedIntermediateAndLeafModules_ContinuesTraversalWithoutQueryingExcludedSites()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = """
                module mid './mid/intermediate.bicep' = { name: 'mid' }
                module rootMod 'br:mcr.microsoft.com/bicep/root-mod:1.0.0' = { name: 'r' }
                """,
            ["/repo/mid/intermediate.bicep"] = """
                module leaf '../leaf/leaf.bicep' = { name: 'leaf' }
                module midMod 'br:mcr.microsoft.com/bicep/mid-mod:1.0.0' = { name: 'm' }
                """,
            ["/repo/leaf/leaf.bicep"] = """
                module leafMod 'br:mcr.microsoft.com/bicep/leaf-mod:1.0.0' = { name: 'l' }
                """,
        };

        var excludeMidProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/root-mod"] = [new("1.0.0")],
            ["mcr.microsoft.com/bicep/leaf-mod"] = [new("1.0.0")],
        });
        var excludeMidResult = await DiscoverAsync(files, excludeMidProvider.Object, CreateCliProvider(["0.33.93"]).Object, excludePatterns: ["mid/**"]);
        excludeMidResult.Errors.Should().BeEmpty();
        excludeMidResult.Dependencies.Select(d => d.Name).Should().Equal(
            "br:mcr.microsoft.com/bicep/leaf-mod",
            "br:mcr.microsoft.com/bicep/root-mod");

        var excludeLeafProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/root-mod"] = [new("1.0.0")],
            ["mcr.microsoft.com/bicep/mid-mod"] = [new("1.0.0")],
        });
        var excludeLeafResult = await DiscoverAsync(files, excludeLeafProvider.Object, CreateCliProvider(["0.33.93"]).Object, excludePatterns: ["leaf/**"]);
        excludeLeafResult.Errors.Should().BeEmpty();
        excludeLeafResult.Dependencies.Select(d => d.Name).Should().Equal(
            "br:mcr.microsoft.com/bicep/mid-mod",
            "br:mcr.microsoft.com/bicep/root-mod");
    }

    [TestMethod]
    public async Task DiscoverAsync_ExcludedConfig_SkipsRegistryAndCdnLookups()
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

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            excludePatterns: ["bicepconfig.json"]);

        result.Errors.Should().BeEmpty();
        result.Dependencies.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DiscoverAsync_CliVersionRange_ReportsUnsupportedOccurrenceWithoutCdnLookup()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "bicep": {
                    "version": ">=0.33.0, <0.34.0"
                  }
                }
                """,
            ["/repo/main.bicep"] = "param p string = 'ok'",
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            StrictMock.Of<ICliReleaseProvider>().Object);

        result.Errors.Should().BeEmpty();
        var cliDep = result.Dependencies.Should().ContainSingle(d => d.Kind == DependencyKind.Compiler).Subject;
        cliDep.Versions.Should().BeEmpty();
        var occ = cliDep.Occurrences.Should().ContainSingle().Subject;
        occ.Status.Should().Be(DependencyOccurrenceStatus.Unsupported);
        occ.Reason.Should().Be(DependencyUnsupportedReasons.VersionRange);
        occ.Reference.Should().Be(">=0.33.0, <0.34.0");
        occ.Version.Should().BeNull();
    }

    [TestMethod]
    public async Task DiscoverAsync_CliReleases_OmitsPrereleasesAndBuildMetadata()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "bicep": { "version": "0.33.1" } }""",
            ["/repo/main.bicep"] = "param a string = 'a'",
        };

        var result = await DiscoverAsync(
            files,
            CreateArtifactProvider([]).Object,
            CreateCliProvider(["0.33.1", "0.34.0-preview.1", "0.35.0+build"]).Object);

        result.Errors.Should().BeEmpty();
        result.Dependencies.Single().Versions.Select(v => v.Version).Should().Equal("0.33.1");
    }

    [TestMethod]
    public async Task DiscoverAsync_DifferentExactPins_ChecksBothEvenWhenMissingFromFeed()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/app1/bicepconfig.json"] = """{ "bicep": { "version": "0.33.1" } }""",
            ["/repo/app1/main.bicep"] = "param a string = 'a'",
            ["/repo/app2/bicepconfig.json"] = """{ "bicep": { "version": "0.34.44" } }""",
            ["/repo/app2/main.bicep"] = "param b string = 'b'",
        };

        var cliProvider = CreateCliProvider(["0.35.1"]);
        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            cliProvider.Object,
            entryPoints: ["/repo/app2/main.bicep", "/repo/app1/main.bicep"]);

        result.Errors.Should().BeEmpty();
        var cliDep = result.Dependencies.Should().ContainSingle().Subject;
        cliDep.Occurrences.Select(o => o.Version).Should().Equal("0.33.1", "0.34.44");
        cliDep.Occurrences.Should().OnlyContain(o => o.Status == DependencyOccurrenceStatus.Checked);
        cliProvider.Verify(p => p.ListReleasesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public void ScanWorkspace_InvalidTrustedClouds_ReportsFallbackThatHidesVersionPin()
    {
        var scanner = CreateBuilder(new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "",
            ["/repo/other.bicep"] = "",
            ["/repo/bicepconfig.json"] = """
                {
                  "bicep": { "version": "0.33.1" },
                  "cacheRootDirectory": "ignored",
                  "cloud": {
                    "currentProfile": "Custom",
                    "profiles": {
                      "Custom": {
                        "resourceManagerEndpoint": "https://management.example.invalid",
                        "activeDirectoryAuthority": "https://login.example.invalid"
                      }
                    }
                  }
                }
                """,
        }).WithEnvironmentVariables((BicepEnvironmentVariables.TrustedClouds, "{ not json"))
            .Build().Construct<WorkspaceDependencyScanner>();

        var scan = scanner.ScanWorkspace(
            [IOUri.FromFilePath("/repo/main.bicep"), IOUri.FromFilePath("/repo/other.bicep")], RepoRoot, []);

        scan.CliPinSites.Should().BeEmpty();
        var error = scan.ConfigAndLoadErrors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DependencyErrorCodes.ConfigReadFailed);
        error.Message.Should().Contain(BicepEnvironmentVariables.TrustedClouds);
        error.Location.Should().BeNull();
    }

    [TestMethod]
    public void ScanWorkspace_ConfigDirectoryLookupFails_ReportsConfigReadFailed()
    {
        var uri = IOUri.FromFilePath("/repo/main.bicep");
        var explorer = StrictMock.Of<IFileExplorer>();
        var directory = StrictMock.Of<IDirectoryHandle>();
        directory.SetupGet(x => x.Uri).Returns(RepoRoot);
        directory.Setup(x => x.GetFile(LanguageConstants.BicepConfigurationFileName)).Throws(new IOException("Lookup failed."));
        explorer.Setup(x => x.GetFile(uri).GetParent()).Returns(directory.Object);
        var manager = BicepTestConstants.CreateConfigurationManager(explorer.Object);
        var scanner = CreateBuilder(new Dictionary<string, string> { ["/repo/main.bicep"] = "" })
            .WithRegistration(services => services.WithConfigurationManager(manager))
            .Build().Construct<WorkspaceDependencyScanner>();

        var scan = scanner.ScanWorkspace([uri], RepoRoot, []);

        var error = scan.ConfigAndLoadErrors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DependencyErrorCodes.ConfigReadFailed);
        error.Message.Should().Contain("Lookup failed");
    }

    [TestMethod]
    public void ScanWorkspace_IgnoredSettingAndMissingConfig_DoNotFailDiscovery()
    {
        var scanner = CreateBuilder(new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "",
            ["/repo/app/main.bicep"] = "",
            ["/repo/app/bicepconfig.json"] = """{ "cacheRootDirectory": "ignored", "bicep": { "version": "0.33.1" } }""",
        }).Build().Construct<WorkspaceDependencyScanner>();

        var scan = scanner.ScanWorkspace(
            [IOUri.FromFilePath("/repo/main.bicep"), IOUri.FromFilePath("/repo/app/main.bicep")], RepoRoot, []);

        scan.ConfigAndLoadErrors.Should().BeEmpty();
        scan.CliPinSites.Should().ContainSingle().Which.RawConstraint.Should().Be("0.33.1");
    }

    [TestMethod]
    public async Task DiscoverAsync_InvalidBicepVersion_ReportsErrorWithoutCdnLookup()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "bicep": { "version": "not-a-version" } }""",
            ["/repo/main.bicep"] = "param a string = 'a'",
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            StrictMock.Of<ICliReleaseProvider>().Object);

        result.Errors.Should().ContainSingle().Which.Code.Should().Be(DependencyErrorCodes.BicepVersionInvalid);
    }

    [TestMethod]
    public async Task DiscoverAsync_RegistryAuthFailure_MarksOccurrenceErrorAndPopulatesErrors()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = """
                module priv 'br:private.azurecr.io/modules/app:1.0.0' = {
                  name: 'priv'
                }
                """,
        };

        var artifactProvider = StrictMock.Of<IArtifactVersionProvider>();
        artifactProvider
            .Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "private.azurecr.io",
                "modules/app",
                It.IsAny<bool>(),
                "1.0.0",
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()))
            .ReturnsAsync(new ArtifactVersionLookupResult(
                [],
                new DependencyError(DependencyErrorCodes.RegistryAuthFailed, "Authentication failed.")));

        var cliProvider = CreateCliProvider(["0.33.1"]);
        var service = CreateService(files, artifactProvider.Object, cliProvider.Object);
        var result = await service.DiscoverAsync(
            new DependencyDiscoveryRequest(
                EntryPointUris: [IOUri.FromFilePath("/repo/main.bicep")],
                WorkingDirectoryUri: RepoRoot,
                KindFilter: DependencyKindFilter.Artifact,
                ExcludePatterns: []),
            CancellationToken.None);

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.RegistryAuthFailed);
        var dep = result.Dependencies.Should().ContainSingle(d => d.Name == "br:private.azurecr.io/modules/app").Subject;
        dep.Occurrences.Should().ContainSingle(o => o.Status == DependencyOccurrenceStatus.Error);
    }

    [TestMethod]
    public async Task DiscoverAsync_KindFilterArtifacts_SkipsCdnLookupWithExactPin()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "bicep": { "version": "0.33.1" } }""",
            ["/repo/main.bicep"] = """
                module stg 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {
                  name: 'stg'
                }
                """,
        };

        var artifactProvider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/avm/res/storage/storage-account"] = [new("0.6.0"), new("0.7.0")],
        });

        var result = await DiscoverAsync(
            files,
            artifactProvider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            kindFilter: DependencyKindFilter.Artifact);

        result.Errors.Should().BeEmpty();
        result.Dependencies.Select(d => d.Name).Should().Equal("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account");
    }

    [TestMethod]
    public async Task DiscoverAsync_KindFilterCli_SkipsArtifactProviderAndReturnsOnlyCliDependency()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "bicep": { "version": "0.33.1" } }""",
            ["/repo/main.bicep"] = """
                module stg 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {
                  name: 'stg'
                }
                """,
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            CreateCliProvider(["0.33.1", "0.34.44"]).Object,
            kindFilter: DependencyKindFilter.Compiler);

        result.Errors.Should().BeEmpty();
        var cliDep = result.Dependencies.Should().ContainSingle().Subject;
        cliDep.Kind.Should().Be(DependencyKind.Compiler);
        cliDep.Name.Should().Be("bicep");
    }

    [TestMethod]
    public async Task DiscoverAsync_CliReleaseLookupFailure_MarksOnlyExactPinsError()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/app1/bicepconfig.json"] = """{ "bicep": { "version": "0.33.1" } }""",
            ["/repo/app1/main.bicep"] = "param a string = 'ok'",
            ["/repo/app2/bicepconfig.json"] = """{ "bicep": { "version": ">=0.33.0, <0.34.0" } }""",
            ["/repo/app2/main.bicep"] = "param b string = 'ok'",
        };

        var cliProvider = StrictMock.Of<ICliReleaseProvider>();
        cliProvider
            .Setup(p => p.ListReleasesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CliReleaseLookupResult(
                [],
                new DependencyError(DependencyErrorCodes.CompilerReleaseLookupFailed, "CDN unavailable")));

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            cliProvider.Object,
            entryPoints: ["/repo/app1/main.bicep", "/repo/app2/main.bicep"],
            kindFilter: DependencyKindFilter.Compiler);

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.CompilerReleaseLookupFailed);

        var cliDep = result.Dependencies.Should().ContainSingle(d => d.Kind == DependencyKind.Compiler).Subject;
        cliDep.Versions.Should().BeEmpty();
        cliDep.Occurrences.Should().ContainSingle(o =>
            o.Location.File == "app1/bicepconfig.json" && o.Status == DependencyOccurrenceStatus.Error);
        cliDep.Occurrences.Should().ContainSingle(o =>
            o.Location.File == "app2/bicepconfig.json" &&
            o.Status == DependencyOccurrenceStatus.Unsupported &&
            o.Reason == DependencyUnsupportedReasons.VersionRange);
    }

    [TestMethod]
    public async Task DiscoverAsync_UnsupportedOccurrences_PreserveVersionWhenPresentAndOmitWhenAbsent()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """{ "bicep": { "version": ">=0.33.0" } }""",
            ["/repo/main.bicep"] = """
                module nonSemVer 'br:contoso.azurecr.io/modules/app:latest' = {
                  name: 'nonSemVer'
                }
                module vPrefixed 'br:contoso.azurecr.io/modules/vprefixed:v1.0.0' = {
                  name: 'vPrefixed'
                }
                module byDigest 'br:contoso.azurecr.io/modules/pinned@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef' = {
                  name: 'byDigest'
                }
                module tsMod 'ts:00000000-0000-0000-0000-000000000000/rg-shared/my-spec:1.0' = {
                  name: 'tsMod'
                }
                test storageTest 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {}
                """,
        };

        // Strict mock with zero setups proves unsupported-only groups trigger no registry lookups.
        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            CreateCliProvider(["0.33.1", "0.34.44"]).Object);

        result.Errors.Should().BeEmpty();

        var latestOcc = result.Dependencies.Single(d => d.Name == "br:contoso.azurecr.io/modules/app").Occurrences.Single();
        latestOcc.Status.Should().Be(DependencyOccurrenceStatus.Unsupported);
        latestOcc.Reason.Should().Be(DependencyUnsupportedReasons.NonComparableTag);
        latestOcc.Version.Should().Be("latest");

        var vPrefixedOcc = result.Dependencies.Single(d => d.Name == "br:contoso.azurecr.io/modules/vprefixed").Occurrences.Single();
        vPrefixedOcc.Status.Should().Be(DependencyOccurrenceStatus.Unsupported);
        vPrefixedOcc.Reason.Should().Be(DependencyUnsupportedReasons.NonComparableTag);
        vPrefixedOcc.Version.Should().Be("v1.0.0");

        var digestOcc = result.Dependencies.Single(d => d.Name == "br:contoso.azurecr.io/modules/pinned").Occurrences.Single();
        digestOcc.Status.Should().Be(DependencyOccurrenceStatus.Unsupported);
        digestOcc.Reason.Should().Be(DependencyUnsupportedReasons.DigestReference);
        digestOcc.Version.Should().BeNull();

        var tsOcc = result.Dependencies.Single(d => d.Name == "ts:00000000-0000-0000-0000-000000000000/rg-shared/my-spec").Occurrences.Single();
        tsOcc.Status.Should().Be(DependencyOccurrenceStatus.Unsupported);
        tsOcc.Reason.Should().Be(DependencyUnsupportedReasons.TemplateSpec);
        tsOcc.Version.Should().Be("1.0");

        var testOcc = result.Dependencies.Single(d => d.Name == "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account").Occurrences.Single();
        testOcc.Status.Should().Be(DependencyOccurrenceStatus.Unsupported);
        testOcc.Reason.Should().Be(DependencyUnsupportedReasons.ReferenceKindNotSupported);
        testOcc.Version.Should().Be("0.6.0");

        var cliOcc = result.Dependencies.Single(d => d.Kind == DependencyKind.Compiler).Occurrences.Single();
        cliOcc.Status.Should().Be(DependencyOccurrenceStatus.Unsupported);
        cliOcc.Reason.Should().Be(DependencyUnsupportedReasons.VersionRange);
        cliOcc.Version.Should().BeNull();
    }

    [TestMethod]
    public async Task DiscoverAsync_IncompleteGraph_MissingLocalModuleAndMalformedRemoteRefs_ReportErrorsWithoutFabricatedVersions()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = """
                module missingLocal './missing.bicep' = {
                  name: 'missingLocal'
                }
                module badAlias 'br/missing:foo/bar:1.0.0' = {
                  name: 'badAlias'
                }
                module noTagScheme 'br:contoso.azurecr.io' = {
                  name: 'noTagScheme'
                }
                module noTagAlias 'br/missing:foo' = {
                  name: 'noTagAlias'
                }
                """,
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            CreateCliProvider(["0.33.1"]).Object);

        result.Errors.Should().HaveCount(4);
        result.Errors.Select(e => e.Location?.Line).Should().BeEquivalentTo([1, 4, 7, 10]);

        // Local missing module belongs only in errors[], not dependencies[].
        result.Dependencies.Select(d => d.Name).Should().Equal(
            "br/missing:foo",
            "br/missing:foo/bar",
            "br:contoso.azurecr.io");

        var badAliasOcc = result.Dependencies.Single(d => d.Name == "br/missing:foo/bar").Occurrences.Single();
        badAliasOcc.Status.Should().Be(DependencyOccurrenceStatus.Error);
        badAliasOcc.Reference.Should().Be("br/missing:foo/bar:1.0.0");
        badAliasOcc.Version.Should().Be("1.0.0");

        var noTagSchemeOcc = result.Dependencies.Single(d => d.Name == "br:contoso.azurecr.io").Occurrences.Single();
        noTagSchemeOcc.Status.Should().Be(DependencyOccurrenceStatus.Error);
        noTagSchemeOcc.Version.Should().BeNull();

        var noTagAliasOcc = result.Dependencies.Single(d => d.Name == "br/missing:foo").Occurrences.Single();
        noTagAliasOcc.Status.Should().Be(DependencyOccurrenceStatus.Error);
        noTagAliasOcc.Version.Should().BeNull();
    }

    [TestMethod]
    [DataRow("=0.33.1", "0.33.1")]
    [DataRow("0.33", "0.33.0")]
    public async Task DiscoverAsync_ExactCliPinVariants_NormalizesOccurrenceVersion(string rawPin, string expectedVersion)
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = $$"""{ "bicep": { "version": "{{rawPin}}" } }""",
            ["/repo/main.bicep"] = "param a string = 'a'",
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            CreateCliProvider(["0.33.0", "0.33.1", "0.34.44"]).Object,
            kindFilter: DependencyKindFilter.Compiler);

        result.Errors.Should().BeEmpty();
        var occ = result.Dependencies.Single(d => d.Kind == DependencyKind.Compiler).Occurrences.Single();
        occ.Reference.Should().Be(rawPin);
        occ.Version.Should().Be(expectedVersion);
    }

    [TestMethod]
    public async Task DiscoverAsync_CustomAliasAndDirectReference_DeduplicatesToSingleDependencyAndLookup()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "moduleAliases": {
                    "br": {
                      "corp": {
                        "registry": "corp.azurecr.io",
                        "modulePath": "platform"
                      }
                    }
                  }
                }
                """,
            ["/repo/main.bicep"] = """
                module viaAlias 'br/corp:net/vnet:1.0.0' = { name: 'a' }
                module viaDirect 'br:corp.azurecr.io/platform/net/vnet:1.1.0' = { name: 'b' }
                """,
        };

        var provider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["corp.azurecr.io/platform/net/vnet"] = [new("1.0.0"), new("1.1.0"), new("1.2.0")],
        });

        var result = await DiscoverAsync(files, provider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        result.Errors.Should().BeEmpty();
        var dep = result.Dependencies.Should().ContainSingle().Subject;
        dep.Name.Should().Be("br:corp.azurecr.io/platform/net/vnet");
        dep.Occurrences.Select(o => o.Reference).Should().Equal(
            "br/corp:net/vnet:1.0.0",
            "br:corp.azurecr.io/platform/net/vnet:1.1.0");
        provider.Verify(
            x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "corp.azurecr.io",
                "platform/net/vnet",
                It.IsAny<bool>(),
                "1.0.0",
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()),
            Times.Once);
    }

    [TestMethod]
    public async Task DiscoverAsync_MultipleComparablePins_PassesLowestNonExcludedMinVersionAndOrdersDeterministically()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/tests/excluded.bicep"] = """
                module oldExcluded 'br:mcr.microsoft.com/bicep/app:0.1.0' = { name: 'old' }
                module root '../main.bicep' = { name: 'root' }
                """,
            ["/repo/main.bicep"] = """
                module newer 'br:mcr.microsoft.com/bicep/app:0.10.0' = { name: 'newer' }
                module latest 'br:mcr.microsoft.com/bicep/app:latest' = { name: 'latest' }
                module child './child.bicep' = { name: 'child' }
                """,
            ["/repo/child.bicep"] = """
                module older 'br:mcr.microsoft.com/bicep/app:0.9.0' = { name: 'older' }
                """,
        };

        string? capturedMinVersion = null;
        var provider = StrictMock.Of<IArtifactVersionProvider>();
        provider
            .Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "mcr.microsoft.com",
                "bicep/app",
                It.IsAny<bool>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()))
            .Callback((CloudConfiguration _, string _, string _, bool _, string? minVersion, CancellationToken _, bool _, bool _) =>
                capturedMinVersion = minVersion)
            .ReturnsAsync(new ArtifactVersionLookupResult([new("0.9.0"), new("0.10.0"), new("0.11.0")]));

        var result = await DiscoverAsync(
            files,
            provider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: ["/repo/tests/excluded.bicep"],
            excludePatterns: ["tests/**"]);

        result.Errors.Should().BeEmpty();
        capturedMinVersion.Should().Be("0.9.0");
        var dep = result.Dependencies.Should().ContainSingle().Subject;
        dep.Occurrences.Select(o => (o.Location.File, o.Version, o.Status)).Should().Equal(
            ("child.bicep", "0.9.0", DependencyOccurrenceStatus.Checked),
            ("main.bicep", "0.10.0", DependencyOccurrenceStatus.Checked),
            ("main.bicep", "latest", DependencyOccurrenceStatus.Unsupported));
    }

    [TestMethod]
    public async Task DiscoverAsync_LocalBicepParamEntryPoint_FollowsLocalBicepFile()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicepparam"] = """
                using './main.bicep'
                """,
            ["/repo/main.bicep"] = """
                module stg 'br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.6.0' = {
                  name: 'stg'
                }
                """,
        };

        var provider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/avm/res/storage/storage-account"] = [new("0.6.0"), new("0.7.0")],
        });

        var result = await DiscoverAsync(
            files,
            provider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: ["/repo/main.bicepparam"]);

        result.Errors.Should().BeEmpty();
        var dep = result.Dependencies.Should().ContainSingle().Subject;
        dep.Name.Should().Be("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account");
        dep.Occurrences.Should().ContainSingle().Subject.Location.File.Should().Be("main.bicep");
    }

    [TestMethod]
    public async Task DiscoverAsync_ExplicitConfigExtensionAcrossMultipleFiles_DeduplicatesToParentConfigLocation()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "extensions": {
                    "myGraph": "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:0.1.8-preview"
                  }
                }
                """,
            ["/repo/app1/main.bicep"] = "extension myGraph",
            ["/repo/app2/main.bicep"] = "extension myGraph",
        };

        var provider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0"] = [new("0.1.8-preview"), new("0.1.9-preview")],
        });

        var result = await DiscoverAsync(
            files,
            provider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: ["/repo/app1/main.bicep", "/repo/app2/main.bicep"]);

        result.Errors.Should().BeEmpty();
        var dep = result.Dependencies.Should().ContainSingle().Subject;
        dep.Type.Should().Be(ArtifactDependencyType.Extension);
        var occ = dep.Occurrences.Should().ContainSingle().Subject;
        occ.Location.Should().Be(new DependencyLocation("bicepconfig.json", 3, 16));
        occ.Version.Should().Be("0.1.8-preview");
    }

    [TestMethod]
    public void ScanWorkspace_RetainsOriginalConfigTextForInheritedPinsAndExtensions()
    {
        const string pinConfig = """
            {
              // Keep the exact spelling and comments for the update check.
              "bicep": { "version": "0.33.1" }
            }
            """;
        const string extensionConfig = """
            {
              "extends": "./base.json",
              "extensions": {
                "one": "br:corp.azurecr.io/one:1.0.0",
                "two": "br:corp.azurecr.io/two:2.0.0"
              }
            }
            """;
        var scanner = CreateBuilder(new Dictionary<string, string>
        {
            ["/repo/base.json"] = pinConfig,
            ["/repo/bicepconfig.json"] = extensionConfig,
            ["/repo/main.bicep"] = "extension one\nextension two",
            ["/repo/other.bicep"] = "extension one",
        }).Build().Construct<WorkspaceDependencyScanner>();

        var scan = scanner.ScanWorkspace(
            [IOUri.FromFilePath("/repo/main.bicep"), IOUri.FromFilePath("/repo/other.bicep")], RepoRoot, []);

        scan.ConfigAndLoadErrors.Should().BeEmpty();
        scan.ConfigContents.Should().HaveCount(2);
        scan.ConfigContents[scan.CliPinSites.Single().ConfigFileUri].Should().Be(pinConfig);
        scan.ArtifactSites.Should().HaveCount(2).And.OnlyContain(site => scan.ConfigContents[site.FileUri] == extensionConfig);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void ScanWorkspace_ConflictingInheritedExtensionAliases_BlockBothTargets(bool reverse, bool implicitUse)
    {
        var scanner = CreateSharedExtensionScanner("other.azurecr.io", implicitUse);
        var first = IOUri.FromFilePath("/repo/app1/main.bicep");
        var second = IOUri.FromFilePath("/repo/app2/main.bicep");

        var repeated = IOUri.FromFilePath("/repo/app1/other.bicep");
        var scan = scanner.ScanWorkspace(reverse ? [second, first, repeated] : [first, second, repeated], RepoRoot, []);

        var error = scan.ConfigAndLoadErrors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DependencyErrorCodes.AmbiguousDependency);
        error.Location.Should().Be(new DependencyLocation("shared.json", 3, 28));
        error.Message.Should().Contain("company::graph:1.0.0");
        scan.ArtifactSites.Should().BeEmpty();
    }

    [TestMethod]
    public async Task ScanWorkspace_LocalRedirectAndRemoteUse_BlockEditingTheSharedExtension()
    {
        var redirected = IOUri.FromFilePath("/repo/app/main.bicep");
        var remote = IOUri.FromFilePath("/repo/main.bicep");
        var scanner = new ServiceBuilder().WithMockFileSystem(new Dictionary<string, BinaryData>
        {
            ["/repo/app/graph.tgz"] = await LocalExtensionArtifactCodec.Encode(new(ExtensionResourceTypeHelper.GetTestTypesTgz(), [])),
            ["/repo/bicepconfig.json"] = new("""
                {
                  "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
                  "extensions": { "graph": "oci:corp.azurecr.io/graph:1.0.0" }
                }
                """),
            ["/repo/app/bicepconfig.json"] = new("""
                {
                  "extends": "../bicepconfig.json",
                  "artifacts": { "redirects": { "oci:corp.azurecr.io/graph:1.0.0": "./graph.tgz" } }
                }
                """),
            ["/repo/app/main.bicep"] = new("extension graph"),
            ["/repo/main.bicep"] = new("extension graph"),
        }).Build().Construct<WorkspaceDependencyScanner>();

        var localOnly = scanner.ScanWorkspace([redirected], RepoRoot, []);
        localOnly.ConfigAndLoadErrors.Should().BeEmpty();
        localOnly.ArtifactSites.Should().BeEmpty();

        var shared = scanner.ScanWorkspace([redirected, remote], RepoRoot, []);
        shared.ConfigAndLoadErrors.Should().ContainSingle().Which.Code.Should().Be(DependencyErrorCodes.AmbiguousDependency);
        shared.ArtifactSites.Should().BeEmpty();
    }

    [TestMethod]
    public void ScanWorkspace_EquivalentInheritedExtensionAliases_KeepOneEditableSite()
    {
        var scanner = CreateSharedExtensionScanner("CORP.azurecr.io");

        var scan = scanner.ScanWorkspace(
            [IOUri.FromFilePath("/repo/app1/main.bicep"), IOUri.FromFilePath("/repo/app2/main.bicep")], RepoRoot, []);

        scan.ConfigAndLoadErrors.Should().BeEmpty();
        scan.ArtifactSites.Should().ContainSingle().Which.CanReplaceTag.Should().BeTrue();
    }

    private static WorkspaceDependencyScanner CreateSharedExtensionScanner(string secondRegistry, bool implicitUse = false)
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/shared.json"] = """
                {
                  "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
                  "extensions": { "graph": "company::graph:1.0.0" }
                }
                """,
            ["/repo/base.json"] = """{ "extends": "./shared.json" }""",
            ["/repo/app1/bicepconfig.json"] = ProjectConfig("corp.azurecr.io"),
            ["/repo/app2/bicepconfig.json"] = ProjectConfig(secondRegistry, implicitUse),
            ["/repo/app1/main.bicep"] = "extension graph",
            ["/repo/app1/other.bicep"] = "extension graph",
            ["/repo/app2/main.bicep"] = implicitUse ? "" : "extension graph",
        };
        return CreateBuilder(files).Build().Construct<WorkspaceDependencyScanner>();

        static string ProjectConfig(string registry, bool implicitUse = false) => $$"""
            {
              "extends": "../base.json",
              "implicitExtensions": {{(implicitUse ? """["graph"]""" : "[]")}},
              "artifacts": { "aliases": { "company": { "type": "oci", "registry": "{{registry}}" } } }
            }
            """;
    }

    [TestMethod]
    public async Task DiscoverAsync_BrokenConfigBackedExtensions_AppearInDependenciesWithErrorStatus()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = """
                {
                  "extensions": {
                    "badExplicit": "br:invalid..registry/ext:1.0.0",
                    "badImplicit": "br:invalid..registry/implicit:2.0.0"
                  },
                  "implicitExtensions": ["badImplicit"]
                }
                """,
            ["/repo/main.bicep"] = "extension badExplicit",
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            StrictMock.Of<ICliReleaseProvider>().Object);

        result.Errors.Should().HaveCount(2);
        result.Dependencies.Select(d => d.Name).Should().Equal(
            "br:invalid..registry/ext",
            "br:invalid..registry/implicit");

        var explicitOcc = result.Dependencies.Single(d => d.Name == "br:invalid..registry/ext").Occurrences.Single();
        explicitOcc.Status.Should().Be(DependencyOccurrenceStatus.Error);
        explicitOcc.Location.Should().Be(new DependencyLocation("bicepconfig.json", 3, 20));
        explicitOcc.Version.Should().Be("1.0.0");

        var implicitOcc = result.Dependencies.Single(d => d.Name == "br:invalid..registry/implicit").Occurrences.Single();
        implicitOcc.Status.Should().Be(DependencyOccurrenceStatus.Error);
        implicitOcc.Location.Should().Be(new DependencyLocation("bicepconfig.json", 4, 20));
        implicitOcc.Version.Should().Be("2.0.0");
    }

    [TestMethod]
    public async Task DiscoverAsync_MixedRegistryLookupFailure_MarksOnlyCheckedOccurrencesErrorAndKeepsHealthyRepos()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = """
                module failingChecked 'br:broken.azurecr.io/modules/app:1.0.0' = { name: 'a' }
                module failingUnsupported 'br:broken.azurecr.io/modules/app:latest' = { name: 'b' }
                module healthy 'br:mcr.microsoft.com/bicep/healthy:1.0.0' = { name: 'c' }
                """,
        };

        var provider = StrictMock.Of<IArtifactVersionProvider>();
        provider
            .Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "broken.azurecr.io",
                "modules/app",
                It.IsAny<bool>(),
                "1.0.0",
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()))
            .ReturnsAsync(new ArtifactVersionLookupResult(
                [],
                new DependencyError(DependencyErrorCodes.RegistryLookupFailed, "503 Service Unavailable")));
        provider
            .Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "mcr.microsoft.com",
                "bicep/healthy",
                It.IsAny<bool>(),
                "1.0.0",
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()))
            .ReturnsAsync(new ArtifactVersionLookupResult([new("1.0.0"), new("1.1.0")]));

        var result = await DiscoverAsync(files, provider.Object, StrictMock.Of<ICliReleaseProvider>().Object);

        var error = result.Errors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DependencyErrorCodes.RegistryLookupFailed);
        error.Location.Should().Be(new DependencyLocation("main.bicep", 1, 23));

        var brokenDep = result.Dependencies.Single(d => d.Name == "br:broken.azurecr.io/modules/app");
        brokenDep.Versions.Should().BeEmpty();
        brokenDep.Occurrences.Should().ContainSingle(o => o.Version == "1.0.0" && o.Status == DependencyOccurrenceStatus.Error);
        brokenDep.Occurrences.Should().ContainSingle(o =>
            o.Version == "latest" &&
            o.Status == DependencyOccurrenceStatus.Unsupported &&
            o.Reason == DependencyUnsupportedReasons.NonComparableTag);

        var healthyDep = result.Dependencies.Single(d => d.Name == "br:mcr.microsoft.com/bicep/healthy");
        healthyDep.Versions.Select(v => v.Version).Should().Equal("1.0.0", "1.1.0");
        healthyDep.Occurrences.Should().ContainSingle().Subject.Status.Should().Be(DependencyOccurrenceStatus.Checked);
    }

    [TestMethod]
    public async Task DiscoverAsync_MalformedBicepConfig_DeduplicatesConfigReadFailedAndSkipsCdnLookup()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicepconfig.json"] = "{ not valid json",
            ["/repo/app1.bicep"] = "param a string = 'a'",
            ["/repo/app2.bicep"] = "param b string = 'b'",
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: ["/repo/app1.bicep", "/repo/app2.bicep"]);

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.ConfigReadFailed && e.Location!.File == "bicepconfig.json");
    }

    [TestMethod]
    public async Task DiscoverAsync_MalformedBicepConfigInBicepVersionNamedDirectory_ReportsConfigReadFailed()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/bicep.version/bicepconfig.json"] = "{ not valid json",
            ["/repo/bicep.version/main.bicep"] = "param a string = 'a'",
        };

        var result = await DiscoverAsync(
            files,
            StrictMock.Of<IArtifactVersionProvider>().Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: ["/repo/bicep.version/main.bicep"]);

        result.Errors.Should().ContainSingle(e => e.Code == DependencyErrorCodes.ConfigReadFailed && e.Location!.File == "bicep.version/bicepconfig.json");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DiscoverAsync_IncludePublishedAt_PropagatesToProviderAndPreservesTimestamps(bool includePublishedAt)
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "module stg 'br:mcr.microsoft.com/bicep/app:1.0.0' = { name: 'stg' }",
        };

        var expectedTime = DateTimeOffset.Parse("2025-05-01T12:00:00Z");
        var provider = StrictMock.Of<IArtifactVersionProvider>();
        provider
            .Setup(x => x.ListVersionsAsync(
                It.IsAny<CloudConfiguration>(),
                "mcr.microsoft.com",
                "bicep/app",
                It.IsAny<bool>(),
                includePublishedAt ? "1.0.0" : null,
                It.IsAny<CancellationToken>(),
                includePublishedAt))
            .ReturnsAsync(new ArtifactVersionLookupResult([new("1.0.0", includePublishedAt ? expectedTime : null)]));

        var result = await DiscoverAsync(
            files,
            provider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            includePublishedAt: includePublishedAt);

        result.Errors.Should().BeEmpty();
        var version = result.Dependencies.Should().ContainSingle().Subject.Versions.Should().ContainSingle().Subject;
        version.PublishedAt.Should().Be(includePublishedAt ? expectedTime : null);
    }

    [TestMethod]
    public async Task DiscoverAsync_SharedLocalModuleAndDuplicateEntryPoints_ReportsEachDeclarationOnce()
    {
        var files = new Dictionary<string, string>
        {
            ["/repo/a.bicep"] = "module shared './shared.bicep' = { name: 's' }",
            ["/repo/b.bicep"] = "module shared './shared.bicep' = { name: 's' }",
            ["/repo/shared.bicep"] = "module stg 'br:mcr.microsoft.com/bicep/app:1.0.0' = { name: 'stg' }",
        };

        var provider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/app"] = [new("1.0.0")],
        });

        var result = await DiscoverAsync(
            files,
            provider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: ["/repo/a.bicep", "/repo/a.bicep", "/repo/b.bicep"]);

        result.Errors.Should().BeEmpty();
        result.Dependencies.Should().ContainSingle().Subject.Occurrences.Should().ContainSingle()
            .Subject.Location.File.Should().Be("shared.bicep");
    }

    [TestMethod]
    public async Task DiscoverAsync_EmptyOrMissingEntryPoints_HandlesGracefully()
    {
        var emptyResult = await DiscoverAsync(
            new Dictionary<string, string>(),
            StrictMock.Of<IArtifactVersionProvider>().Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: []);

        emptyResult.Errors.Should().BeEmpty();
        emptyResult.Dependencies.Should().BeEmpty();

        var files = new Dictionary<string, string>
        {
            ["/repo/main.bicep"] = "module stg 'br:mcr.microsoft.com/bicep/app:1.0.0' = { name: 'stg' }",
        };
        var provider = CreateArtifactProvider(new Dictionary<string, ImmutableArray<ArtifactVersionInfo>>
        {
            ["mcr.microsoft.com/bicep/app"] = [new("1.0.0")],
        });

        var partialResult = await DiscoverAsync(
            files,
            provider.Object,
            StrictMock.Of<ICliReleaseProvider>().Object,
            entryPoints: ["/repo/main.bicep", "/repo/does-not-exist.bicep"]);

        partialResult.Dependencies.Select(d => d.Name).Should().Equal("br:mcr.microsoft.com/bicep/app");
        partialResult.Errors.Should().ContainSingle(e => e.Location != null && e.Location.File == "does-not-exist.bicep");
    }

    private static Task<DependencyDiscoveryResult> DiscoverAsync(
        IDictionary<string, string> files,
        IArtifactVersionProvider artifactVersionProvider,
        ICliReleaseProvider cliReleaseProvider,
        IEnumerable<string>? entryPoints = null,
        DependencyKindFilter kindFilter = DependencyKindFilter.All,
        IEnumerable<string>? excludePatterns = null,
        bool includePublishedAt = true)
    {
        var service = CreateService(files, artifactVersionProvider, cliReleaseProvider);
        var uris = (entryPoints ?? ["/repo/main.bicep"]).Select(IOUri.FromFilePath).ToImmutableArray();
        return service.DiscoverAsync(
            new DependencyDiscoveryRequest(
                EntryPointUris: uris,
                WorkingDirectoryUri: RepoRoot,
                KindFilter: kindFilter,
                ExcludePatterns: [.. excludePatterns ?? []],
                IncludePublishedAt: includePublishedAt),
            CancellationToken.None);
    }

    private static ServiceBuilder CreateBuilder(IDictionary<string, string> files)
    {
        var fileExplorer = new InMemoryFileExplorer();
        foreach (var (path, content) in files)
        {
            fileExplorer.GetFile(IOUri.FromFilePath(path)).EnsureExists().WriteAllText(content);
        }

        return new ServiceBuilder().WithFileExplorer(fileExplorer);
    }

    private static DependencyDiscoveryService CreateService(
        IDictionary<string, string> files,
        IArtifactVersionProvider artifactVersionProvider,
        ICliReleaseProvider cliReleaseProvider)
    {
        var builder = CreateBuilder(files)
            .WithRegistration(s =>
            {
                s.AddSingleton(artifactVersionProvider);
                s.AddSingleton(cliReleaseProvider);
            });

        return builder.Build().Construct<DependencyDiscoveryService>();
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
                    It.IsAny<bool>()))
                .ReturnsAsync(new ArtifactVersionLookupResult(versions));
        }

        return mock;
    }

    private static Mock<ICliReleaseProvider> CreateCliProvider(IEnumerable<string> versions)
    {
        var releases = versions.Select(v => new CliReleaseInfo(v)).ToImmutableArray();
        var mock = StrictMock.Of<ICliReleaseProvider>();
        mock.Setup(x => x.ListReleasesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CliReleaseLookupResult(releases));
        return mock;
    }
}
