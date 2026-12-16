// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using Azure;
using Bicep.Core.Configuration;
using Bicep.Core.Dependencies;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.UnitTests.Mock;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace Bicep.Core.UnitTests.Dependencies;

[TestClass]
public class OciArtifactVersionProviderTests
{
    [TestMethod]
    public async Task ListVersionsAsync_NonAcrRegistry_UsesOrasAndOnlyResolvesManifestsAtOrAboveMinVersion()
    {
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var transport = StrictMock.Of<IOciRegistryTransport>();
        var session = StrictMock.Of<IRegistrySession>();
        var factory = StrictMock.Of<IOciRegistryTransportFactory>();

        transport.Setup(x => x.GetRepositoryTagsAsync(cloud, "mcr.microsoft.com", "bicep/avm/res/storage/storage-account", It.IsAny<CancellationToken>()))
            .ReturnsAsync(["latest", "0.5.0", "0.6.0", "0.6.1", "v0.7.0", "0.10.0"]);

        var resolvedTags = new ConcurrentBag<string>();
        session.Setup(x => x.ResolveAsync(It.IsAny<IOciArtifactReference>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IOciArtifactReference r, CancellationToken _) =>
            {
                resolvedTags.Add(r.Tag!);
                var created = r.Tag switch
                {
                    "0.6.0" => "2025-01-01T00:00:00Z",
                    "0.6.1" => "2025-02-01T00:00:00Z",
                    "0.10.0" => "2025-03-01T00:00:00Z",
                    _ => null,
                };
                ImmutableDictionary<string, string> annotations = created is null
                    ? []
                    : ImmutableDictionary<string, string>.Empty.Add(OciAnnotationKeys.OciOpenContainerImageCreatedAnnotation, created);
                var manifest = new OciManifest(2, null, null, new OciDescriptor("application/json", "sha256:abc", 2, null), [], annotations);
                return ("sha256:manifest", manifest);
            });
        session.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        // Even with useOrasSdk=false, non-ACR registry mcr.microsoft.com must use ORAS (true).
        factory.Setup(x => x.GetTransport("mcr.microsoft.com", true)).Returns(transport.Object);
        factory.Setup(x => x.CreateSession(cloud, "mcr.microsoft.com", "bicep/avm/res/storage/storage-account", true)).Returns(session.Object);

        var provider = new OciArtifactVersionProvider(factory.Object);
        var result = await provider.ListVersionsAsync(
            cloud,
            "mcr.microsoft.com",
            "bicep/avm/res/storage/storage-account",
            useOrasSdk: false,
            minComparableVersion: "0.6.0",
            CancellationToken.None);

        result.Error.Should().BeNull();
        result.Versions.Select(v => v.Version).Should().Equal("0.5.0", "0.6.0", "0.6.1", "0.10.0");
        result.Versions[0].PublishedAt.Should().BeNull();
        result.Versions[1].PublishedAt.Should().Be(DateTimeOffset.Parse("2025-01-01T00:00:00Z"));
        result.Versions[2].PublishedAt.Should().Be(DateTimeOffset.Parse("2025-02-01T00:00:00Z"));
        result.Versions[3].PublishedAt.Should().Be(DateTimeOffset.Parse("2025-03-01T00:00:00Z"));
        resolvedTags.Should().BeEquivalentTo(["0.6.0", "0.6.1", "0.10.0"]);
    }

    [TestMethod]
    public async Task ListVersionsAsync_AuthFailure_ReturnsRegistryAuthFailedError()
    {
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var transport = StrictMock.Of<IOciRegistryTransport>();
        var factory = StrictMock.Of<IOciRegistryTransportFactory>();

        transport.Setup(x => x.GetRepositoryTagsAsync(cloud, "private.azurecr.io", "modules/app", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(401, "Unauthorized"));
        factory.Setup(x => x.GetTransport("private.azurecr.io", false)).Returns(transport.Object);

        var provider = new OciArtifactVersionProvider(factory.Object);
        var result = await provider.ListVersionsAsync(
            cloud,
            "private.azurecr.io",
            "modules/app",
            useOrasSdk: false,
            minComparableVersion: "1.0.0",
            CancellationToken.None);

        result.Versions.Should().BeEmpty();
        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be(DependencyErrorCodes.RegistryAuthFailed);
    }

    [TestMethod]
    public async Task ListVersionsAsync_ManifestResolveFailure_LeavesPublishedAtNullWithoutFailing()
    {
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var transport = StrictMock.Of<IOciRegistryTransport>();
        var session = StrictMock.Of<IRegistrySession>();
        var factory = StrictMock.Of<IOciRegistryTransportFactory>();

        transport.Setup(x => x.GetRepositoryTagsAsync(cloud, "mcr.microsoft.com", "bicep/ext", It.IsAny<CancellationToken>()))
            .ReturnsAsync(["0.1.8-preview", "0.1.9-preview"]);
        session.Setup(x => x.ResolveAsync(It.IsAny<IOciArtifactReference>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("transient error"));
        session.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        factory.Setup(x => x.GetTransport("mcr.microsoft.com", true)).Returns(transport.Object);
        factory.Setup(x => x.CreateSession(cloud, "mcr.microsoft.com", "bicep/ext", true)).Returns(session.Object);

        var provider = new OciArtifactVersionProvider(factory.Object);
        var result = await provider.ListVersionsAsync(
            cloud,
            "mcr.microsoft.com",
            "bicep/ext",
            useOrasSdk: true,
            minComparableVersion: "0.1.8-preview",
            CancellationToken.None);

        result.Error.Should().BeNull();
        result.Versions.Select(v => v.Version).Should().Equal("0.1.8-preview", "0.1.9-preview");
        result.Versions.Should().OnlyContain(v => v.PublishedAt == null);
    }

    [TestMethod]
    public async Task ListVersionsAsync_ManifestResolveAuthFailure_ReturnsRegistryAuthFailedError()
    {
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var transport = StrictMock.Of<IOciRegistryTransport>();
        var session = StrictMock.Of<IRegistrySession>();
        var factory = StrictMock.Of<IOciRegistryTransportFactory>();

        transport.Setup(x => x.GetRepositoryTagsAsync(cloud, "private.azurecr.io", "modules/app", It.IsAny<CancellationToken>()))
            .ReturnsAsync(["1.0.0", "1.1.0"]);
        session.Setup(x => x.ResolveAsync(It.IsAny<IOciArtifactReference>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(403, "Forbidden"));
        session.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        factory.Setup(x => x.GetTransport("private.azurecr.io", false)).Returns(transport.Object);
        factory.Setup(x => x.CreateSession(cloud, "private.azurecr.io", "modules/app", false)).Returns(session.Object);

        var provider = new OciArtifactVersionProvider(factory.Object);
        var result = await provider.ListVersionsAsync(
            cloud,
            "private.azurecr.io",
            "modules/app",
            useOrasSdk: false,
            minComparableVersion: "1.0.0",
            CancellationToken.None);

        result.Versions.Should().BeEmpty();
        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be(DependencyErrorCodes.RegistryAuthFailed);
    }

    [TestMethod]
    public async Task ListVersionsAsync_IncludePublishedAtFalse_SkipsManifestResolution()
    {
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var transport = StrictMock.Of<IOciRegistryTransport>();
        var factory = StrictMock.Of<IOciRegistryTransportFactory>();

        transport.Setup(x => x.GetRepositoryTagsAsync(cloud, "mcr.microsoft.com", "bicep/avm/res/storage/storage-account", It.IsAny<CancellationToken>()))
            .ReturnsAsync(["0.5.0", "0.6.0", "latest"]);
        factory.Setup(x => x.GetTransport("mcr.microsoft.com", true)).Returns(transport.Object);

        var provider = new OciArtifactVersionProvider(factory.Object);
        var result = await provider.ListVersionsAsync(
            cloud,
            "mcr.microsoft.com",
            "bicep/avm/res/storage/storage-account",
            useOrasSdk: false,
            minComparableVersion: "0.6.0",
            CancellationToken.None,
            includePublishedAt: false);

        result.Error.Should().BeNull();
        result.Versions.Select(v => v.Version).Should().Equal("0.5.0", "0.6.0");
        result.Versions.Should().OnlyContain(v => v.PublishedAt == null);
    }

    [TestMethod]
    public async Task ListVersionsAsync_IncludeNonComparableTags_ReturnsAllDistinctTagsWithoutManifestResolution()
    {
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var transport = StrictMock.Of<IOciRegistryTransport>();
        var factory = StrictMock.Of<IOciRegistryTransportFactory>();

        transport.Setup(x => x.GetRepositoryTagsAsync(cloud, "mcr.microsoft.com", "bicep/avm/res/storage/storage-account", It.IsAny<CancellationToken>()))
            .ReturnsAsync(["0.6.0", "latest", "v1.2.3", "latest"]);
        factory.Setup(x => x.GetTransport("mcr.microsoft.com", true)).Returns(transport.Object);

        var provider = new OciArtifactVersionProvider(factory.Object);
        var result = await provider.ListVersionsAsync(
            cloud,
            "mcr.microsoft.com",
            "bicep/avm/res/storage/storage-account",
            useOrasSdk: false,
            minComparableVersion: "latest",
            CancellationToken.None,
            includePublishedAt: false,
            includeNonComparableTags: true);

        result.Error.Should().BeNull();
        result.Versions.Select(v => v.Version).Should().Equal("0.6.0", "latest", "v1.2.3");
        result.Versions.Should().OnlyContain(v => v.PublishedAt == null);
    }

    [TestMethod]
    public async Task ListVersionsAsync_NonAuthTagListFailure_ReturnsRegistryLookupFailedError()
    {
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var transport = StrictMock.Of<IOciRegistryTransport>();
        var factory = StrictMock.Of<IOciRegistryTransportFactory>();

        transport.Setup(x => x.GetRepositoryTagsAsync(cloud, "private.azurecr.io", "modules/app", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(500, "Internal Server Error"));
        factory.Setup(x => x.GetTransport("private.azurecr.io", false)).Returns(transport.Object);

        var provider = new OciArtifactVersionProvider(factory.Object);
        var result = await provider.ListVersionsAsync(
            cloud,
            "private.azurecr.io",
            "modules/app",
            useOrasSdk: false,
            minComparableVersion: "1.0.0",
            CancellationToken.None);

        result.Versions.Should().BeEmpty();
        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be(DependencyErrorCodes.RegistryLookupFailed);
    }
}
