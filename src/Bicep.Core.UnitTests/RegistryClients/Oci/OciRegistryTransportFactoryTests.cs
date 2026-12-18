// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Net.Http;
using Azure;
using Azure.Containers.ContainerRegistry;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.AzureApi;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.Oci.Oras;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.InMemory;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using RichardSzalay.MockHttp;

namespace Bicep.Core.UnitTests.RegistryClients.Oci;

[TestClass]
public class OciRegistryTransportFactoryTests
{
    [TestMethod]
    [DataRow("example.azurecr.io")]
    [DataRow("example.azurecr.cn")]
    [DataRow("example.azurecr.us")]
    [DataRow("example.azurecr.de")]
    [DataRow("example.azurecr.gov")]
    [DataRow("EXAMPLE.azurecr.io:443")]
    public void IsAzureRegistry_ReturnsTrue_ForAcrHosts(string host)
    {
        OciRegistryTransportFactory.IsAzureRegistry(host).Should().BeTrue();
    }

    [TestMethod]
    [DataRow("ghcr.io")]
    [DataRow("localhost:5000")]
    [DataRow("docker.io")]
    [DataRow("mcr.microsoft.com")]
    [DataRow("mcr.azure.cn")]
    [DataRow("example.azurecr.io.attacker.example")]
    public void IsAzureRegistry_ReturnsFalse_ForOtherHosts(string host)
    {
        OciRegistryTransportFactory.IsAzureRegistry(host).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("example.azurecr.io", false)]
    [DataRow("example.azurecr.io", true)]
    [DataRow("mcr.microsoft.com", false)]
    [DataRow("mcr.microsoft.com", true)]
    [DataRow("ghcr.io", false)]
    [DataRow("ghcr.io", true)]
    [DataRow("localhost:5000", false)]
    [DataRow("localhost:5000", true)]
    public void GetTransport_SelectsExclusivelyByFeatureFlag(string registry, bool useOrasSdk)
    {
        var (factory, transport, azure) = CreateFactory();
        var expected = useOrasSdk ? (IOciRegistryTransport)transport : azure;
        factory.GetTransport(registry, useOrasSdk).Should().BeSameAs(expected);
    }

    [TestMethod]
    [DataRow("example.azurecr.io", false)]
    [DataRow("example.azurecr.io", true)]
    [DataRow("mcr.microsoft.com", false)]
    [DataRow("mcr.microsoft.com", true)]
    [DataRow("ghcr.io", false)]
    [DataRow("ghcr.io", true)]
    public async Task CreateSession_SelectsExclusivelyByFeatureFlag(string registry, bool useOrasSdk)
    {
        var (factory, _, _) = CreateFactory();
        var reference = CreateReference(registry, useOrasSdk);
        await using var session = factory.CreateSession(reference.Context.Cloud, reference.Registry, reference.Repository, reference.UseOrasSdk);
        session.Should().BeOfType(useOrasSdk ? typeof(OrasRegistrySession) : typeof(AcrRegistrySession));
    }

    [TestMethod]
    public void GetTransport_UsesAcrSdkWhenExplicitlyDisabled()
    {
        var (factory, _, azure) = CreateFactory();
        factory.GetTransport("example.azurecr.io", useOrasSdk: false).Should().BeSameAs(azure);
    }

    [TestMethod]
    public async Task DisabledFlagUsesSdkWithoutCreatingOrasClients()
    {
        var sdk = StrictMock.Of<IContainerRegistryClientFactory>();
        var blob = StrictMock.Of<ContainerRegistryContentClient>();
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var reference = CreateReference("example.azurecr.io", false);
        blob.Setup(x => x.GetManifestAsync("v1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(403, "SDK request"));
        sdk.Setup(x => x.CreateAnonymousBlobClient(cloud, new Uri("https://example.azurecr.io"), "modules/foo")).Returns(blob.Object);
        sdk.Setup(x => x.CreateAuthenticatedBlobClient(cloud, new Uri("https://example.azurecr.io"), "modules/foo")).Returns(blob.Object);
        var (_, oras, _) = CreateFactory();
        var factory = new OciRegistryTransportFactory(oras, new AzureContainerRegistryManager(sdk.Object));
        await using var session = factory.CreateSession(reference.Context.Cloud, reference.Registry, reference.Repository, reference.UseOrasSdk);

        var action = () => session.PullAsync(reference, CancellationToken.None);

        await action.Should().ThrowAsync<RequestFailedException>().WithMessage("SDK request");
        sdk.VerifyAll();
    }

    [TestMethod]
    public async Task EnabledFlagDoesNotFallBackToSdkOnOrasFailure()
    {
        using var http = new MockHttpMessageHandler();
        http.When("*").Respond(HttpStatusCode.NotFound);
        var clients = StrictMock.Of<IHttpClientFactory>();
        clients.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(http, disposeHandler: false));
        var sdk = StrictMock.Of<IContainerRegistryClientFactory>();
        var oras = new OrasOciRegistryTransport(
            new RegistryConfiguration(PermitUntrustedRegistries: false),
            new DockerCredentialProvider(TestEnvironment.Default, new InMemoryFileExplorer()),
            StrictMock.Of<ITokenCredentialFactory>().Object, clients.Object);
        var factory = new OciRegistryTransportFactory(oras, new AzureContainerRegistryManager(sdk.Object));
        var reference = CreateReference("example.azurecr.io", true);
        await using var session = factory.CreateSession(reference.Context.Cloud, reference.Registry, reference.Repository, reference.UseOrasSdk);

        var action = () => session.PullAsync(reference, CancellationToken.None);

        await action.Should().ThrowAsync<ArtifactException>().WithMessage("*does not exist*");
        sdk.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task AcrRegistrySession_ResolveAsync_FetchesManifestWithoutDownloadingLayers()
    {
        var manifestJson = """
            {
              "schemaVersion": 2,
              "mediaType": "application/vnd.oci.image.manifest.v1+json",
              "config": {
                "mediaType": "application/vnd.ms.bicep.module.config.v1+json",
                "digest": "sha256:44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a",
                "size": 2
              },
              "layers": [
                {
                  "mediaType": "application/vnd.ms.bicep.module.layer.v1+json",
                  "digest": "sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                  "size": 0
                }
              ],
              "annotations": {
                "org.opencontainers.image.created": "2026-09-16T08:17:53Z"
              }
            }
            """;
        var manifestData = BinaryData.FromString(manifestJson);
        var digest = Bicep.Core.RegistryClients.Oci.OciDescriptor.ComputeDigest(Bicep.Core.RegistryClients.Oci.OciDescriptor.AlgorithmIdentifierSha256, manifestData);
        var manifestResult = ContainerRegistryModelFactory.GetManifestResult(
            digest: digest,
            mediaType: ManifestMediaType.OciImageManifest.ToString(),
            manifest: manifestData);

        var sdk = StrictMock.Of<IContainerRegistryClientFactory>();
        var blob = StrictMock.Of<ContainerRegistryContentClient>();
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var reference = CreateReference("example.azurecr.io", useOrasSdk: false);
        blob.Setup(x => x.GetManifestAsync("v1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(manifestResult, Moq.Mock.Of<Response>()));
        sdk.Setup(x => x.CreateAnonymousBlobClient(cloud, new Uri("https://example.azurecr.io"), "modules/foo"))
            .Returns(blob.Object);

        var (_, oras, _) = CreateFactory();
        var factory = new OciRegistryTransportFactory(oras, new AzureContainerRegistryManager(sdk.Object));
        await using var session = factory.CreateSession(reference.Context.Cloud, reference.Registry, reference.Repository, reference.UseOrasSdk);

        var (resolvedDigest, resolvedManifest) = await session.ResolveAsync(reference, CancellationToken.None);

        resolvedDigest.Should().Be(digest);
        resolvedManifest.Annotations.Should().ContainKey(OciAnnotationKeys.OciOpenContainerImageCreatedAnnotation)
            .WhoseValue.Should().Be("2026-09-16T08:17:53Z");
        blob.Verify(x => x.DownloadBlobContentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        sdk.VerifyAll();
    }

    private static OciArtifactReference CreateReference(string registry, bool useOrasSdk)
    {
        var context = new OciArtifactContext(BicepTestConstants.BuiltInConfiguration.Cloud, BicepTestConstants.EmptyEnvironmentSettings.ArtifactCacheDirectory.Unwrap(), useOrasSdk);
        return new OciArtifactReference(context, ArtifactType.Module, registry, "modules/foo", "v1", digest: null);
    }

    private static (OciRegistryTransportFactory Factory, OrasOciRegistryTransport Transport, AzureContainerRegistryManager Azure) CreateFactory()
    {
        var docker = new DockerCredentialProvider(TestEnvironment.Default, new InMemoryFileExplorer());
        var transport = new OrasOciRegistryTransport(
            new RegistryConfiguration(PermitUntrustedRegistries: false),
            docker,
            StrictMock.Of<ITokenCredentialFactory>().Object,
            StrictMock.Of<IHttpClientFactory>().Object);
        var azure = new AzureContainerRegistryManager(StrictMock.Of<IContainerRegistryClientFactory>().Object);
        return (new OciRegistryTransportFactory(transport, azure), transport, azure);
    }
}
