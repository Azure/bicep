// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Abstractions.TestingHelpers;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Features;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.SourceGraph;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.RegistryClients.Oci.AzureSdk;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.FileSystem;
using Bicep.IO.InMemory;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.WindowsAzure.ResourceStack.Common.Memory;
using Moq;

namespace Bicep.Core.UnitTests.Utils
{
    public static class OciRegistryHelper
    {
        public static OciArtifactReference CreateModuleReferenceMock(BicepSourceFile referencingFile, string registry, string repository, string? digest, string? tag, IDirectoryHandle? cacheRoot = null)
            => new(OciArtifactContext.Create(referencingFile.LoadConfiguration(), referencingFile.LoadFeatures(), cacheRoot ?? BicepTestConstants.EmptyEnvironmentSettings.ArtifactCacheDirectory.Unwrap()), ArtifactType.Module, registry, repository, tag, digest);

        public static OciArtifactReference ParseModuleReference(string moduleId /* with or without br: */, Uri? parentModuleUri = null)
        {
            if (ArtifactAddress.Parse(moduleId) is ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.Br, Body: var body })
            {
                moduleId = body;
            }
            OciArtifactReference.TryParse(OciArtifactContext.Create(BicepTestConstants.DummyBicepFile.LoadConfiguration(), BicepTestConstants.DummyBicepFile.LoadFeatures(), BicepTestConstants.EmptyEnvironmentSettings.ArtifactCacheDirectory.Unwrap()), ArtifactType.Module, null, ArtifactSchemes.Br, moduleId).IsSuccess(out var moduleReference).Should().BeTrue();
            return moduleReference!;
        }

        public static OciArtifactReference CreateModuleReference(string registry, string repository, string? tag, string? digest, Uri? parentModuleUri = null)
        {
            return ParseModuleReference($"{registry}/{repository}" + (tag is null ? $"@{digest}" : $":{tag}"), parentModuleUri);
        }

        public static void SaveManifestFileToModuleRegistryCache(
            TestContext testContext,
            string registry,
            string repository,
            string manifestFileContents,
            string testOutputPath,
            string? digest,
            string? tag)
        {
            string? manifestFileRelativePath = null;

            if (digest is not null)
            {
                manifestFileRelativePath = Path.Combine("br", registry, repository.Replace("/", "$"), digest.Replace(":", "#"));
            }
            else if (tag is not null)
            {
                manifestFileRelativePath = Path.Combine("br", registry, repository.Replace("/", "$"), tag + "$");
            }

            if (!string.IsNullOrWhiteSpace(manifestFileRelativePath))
            {
                FileHelper.SaveResultFile(testContext, Path.Join(manifestFileRelativePath, "manifest"), manifestFileContents, testOutputPath);
            }
        }

        // create a new (real) OciArtifactRegistry instance with an empty on-disk cache that can push and pull modules
        public static (OciArtifactRegistry, FakeRegistryBlobClient) CreateModuleRegistry()
        {
            IContainerRegistryClientFactory ClientFactory = StrictMock.Of<IContainerRegistryClientFactory>().Object;

            var blobClient = new FakeRegistryBlobClient();
            var clientFactory = StrictMock.Of<IContainerRegistryClientFactory>();
            clientFactory
                .Setup(m => m.CreateAnonymousBlobClient(It.IsAny<CloudConfiguration>(), It.IsAny<Uri>(), It.IsAny<string>()))
                .Returns(blobClient);
            clientFactory
                .Setup(m => m.CreateAuthenticatedBlobClient(It.IsAny<CloudConfiguration>(), It.IsAny<Uri>(), It.IsAny<string>()))
                .Returns(blobClient);

            var transportFactory = new ServiceBuilder()
                .WithContainerRegistryClientFactory(clientFactory.Object)
                .Build().Construct<IOciRegistryTransportFactory>();
            var registry = new OciArtifactRegistry(
                BicepTestConstants.TestRegistryTrustPolicy,
                transportFactory,
                NullLogger<OciArtifactRegistry>.Instance);

            return (registry, blobClient);
        }

        public static async Task<(FakeRegistryBlobClient, Mock<IContainerRegistryClientFactory>)> PublishArtifactLayersToMockClient(string registry, Uri registryUri, string repository, string? mediaType, string? artifactType, string? configContents, IEnumerable<(string mediaType, string contents)> layers)
        {
            var client = new FakeRegistryBlobClient();

            var clientFactory = StrictMock.Of<IContainerRegistryClientFactory>();
            clientFactory.Setup(m => m.CreateAuthenticatedBlobClient(It.IsAny<CloudConfiguration>(), registryUri, repository)).Returns(client);
            clientFactory.Setup(m => m.CreateAnonymousBlobClient(It.IsAny<CloudConfiguration>(), registryUri, repository)).Returns(client);

            var containerRegistryManager = new AzureContainerRegistryManager(clientFactory.Object, BicepTestConstants.TestRegistryTrustPolicy);
            var configuration = BicepConfiguration.BuiltIn;

            var moduleReference = CreateModuleReference(registry, repository, "v1", null);
            var payload = OciArtifactPayload.Create(
                artifactType,
                new(BicepMediaTypes.BicepModuleConfigV1, BinaryData.FromString(configContents ?? string.Empty)),
                layers.Select(layer => new OciBlob(layer.mediaType, BinaryData.FromString(layer.contents))),
                annotations: [],
                mediaType);
            await containerRegistryManager.PushArtifactAsync(configuration.Cloud, moduleReference, payload);

            return (client, clientFactory);
        }

    }
}
