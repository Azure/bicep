// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Net.Http;
using Azure;
using Azure.Containers.ContainerRegistry;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.AzureApi;
using Bicep.Core.Configuration;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.Oci.Oras;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.InMemory;
using Bicep.Testing;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using RichardSzalay.MockHttp;

namespace Bicep.Core.UnitTests.RegistryClients.Oci;

[TestClass]
public class OciRegistryTransportFactoryTests
{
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
    [DataRow("ghcr.io")]
    [DataRow("registry.contoso.example")]
    public void CreateAuthenticatedClients_TrustedNonAcrHost_RejectsBeforeCreatingCredentials(string host)
    {
        using var services = new ServiceCollection()
            .AddSingleton(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.TrustedRegistries, "registry.contoso.example")))
            .AddBicepCore()
            .BuildServiceProvider();
        var credentials = StrictMock.Of<ITokenCredentialFactory>();
        var factory = new ContainerRegistryClientFactory(services.GetRequiredService<RegistryTrustPolicy>(), credentials.Object);
        var cloud = BicepTestConstants.BuiltInConfiguration.Cloud;
        var uri = new Uri($"https://{host}");

        var createBlob = () => factory.CreateAuthenticatedBlobClient(cloud, uri, "modules/foo");
        var createContainer = () => factory.CreateAuthenticatedContainerClient(cloud, uri);

        createBlob.Should().Throw<ArtifactException>().WithMessage($"*{host}*");
        createContainer.Should().Throw<ArtifactException>().WithMessage($"*{host}*");
        credentials.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task PullArtifactAsync_NonAcrAnonymousAccessDenied_PreservesOriginalFailure()
    {
        var sdk = StrictMock.Of<IContainerRegistryClientFactory>();
        var blob = StrictMock.Of<ContainerRegistryContentClient>();
        var reference = CreateReference("ghcr.io", false);
        var cloud = reference.Context.Cloud;
        var failure = new RequestFailedException(403, "Access denied");
        blob.Setup(x => x.GetManifestAsync("v1", It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        sdk.Setup(x => x.CreateAnonymousBlobClient(cloud, new Uri("https://ghcr.io"), "modules/foo")).Returns(blob.Object);
        var manager = new AzureContainerRegistryManager(sdk.Object, BicepTestConstants.BuiltInRegistryTrustPolicy);

        var action = () => manager.PullArtifactAsync(cloud, reference);

        (await action.Should().ThrowAsync<RequestFailedException>()).Which.Should().BeSameAs(failure);
        blob.Verify(x => x.GetManifestAsync("v1", It.IsAny<CancellationToken>()), Times.Once);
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
        var factory = new OciRegistryTransportFactory(oras, new AzureContainerRegistryManager(sdk.Object, BicepTestConstants.BuiltInRegistryTrustPolicy));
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
            BicepTestConstants.BuiltInRegistryTrustPolicy,
            new DockerCredentialProvider(TestEnvironment.Default, new InMemoryFileExplorer()),
            StrictMock.Of<ITokenCredentialFactory>().Object, clients.Object);
        var factory = new OciRegistryTransportFactory(oras, new AzureContainerRegistryManager(sdk.Object, BicepTestConstants.BuiltInRegistryTrustPolicy));
        var reference = CreateReference("example.azurecr.io", true);
        await using var session = factory.CreateSession(reference.Context.Cloud, reference.Registry, reference.Repository, reference.UseOrasSdk);

        var action = () => session.PullAsync(reference, CancellationToken.None);

        await action.Should().ThrowAsync<ArtifactException>().WithMessage("*does not exist*");
        sdk.VerifyNoOtherCalls();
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
            BicepTestConstants.BuiltInRegistryTrustPolicy,
            docker,
            StrictMock.Of<ITokenCredentialFactory>().Object,
            StrictMock.Of<IHttpClientFactory>().Object);
        var azure = new AzureContainerRegistryManager(StrictMock.Of<IContainerRegistryClientFactory>().Object, BicepTestConstants.BuiltInRegistryTrustPolicy);
        return (new OciRegistryTransportFactory(transport, azure), transport, azure);
    }
}
