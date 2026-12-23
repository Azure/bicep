// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Threading;
using Azure;
using Azure.Containers.ContainerRegistry;
using Azure.Identity;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Microsoft.WindowsAzure.ResourceStack.Common.Extensions;
using OciDescriptor = Bicep.Core.RegistryClients.Oci.OciDescriptor;
using OciManifest = Bicep.Core.RegistryClients.Oci.OciManifest;


namespace Bicep.Core.RegistryClients.Oci.AzureSdk
{
    public class AzureContainerRegistryManager : IOciRegistryTransport
    {
        // media types are case-insensitive (they are lowercase by convention only)
        private const StringComparison DigestComparison = StringComparison.Ordinal;

        private readonly IContainerRegistryClientFactory clientFactory;

        // From the spec: "While the algorithm does allow one to implement a wide variety of algorithms, compliant implementations should use sha256."
        // (https://docs.docker.com/registry/spec/api/#content-digests)
        private static readonly string DigestAlgorithmIdentifier = OciDescriptor.AlgorithmIdentifierSha256;

        private const int MaxConcurrentLayerDownloads = 5;

        public AzureContainerRegistryManager(IContainerRegistryClientFactory clientFactory)
        {
            this.clientFactory = clientFactory;
        }

        public async Task<string[]> GetRepositoryNamesAsync(
            IBicepCloudConfiguration cloud,
            string registry,
            int maxResults,
            CancellationToken cancellationToken = default)
        {
            var registryUri = GetRegistryUri(registry);

            // Note: This won't work for MCR
            static async Task<string[]> GetCatalogAsync(ContainerRegistryClient client, int maxResults, CancellationToken cancellationToken)
            {
                List<string> catalog = [];

                await foreach (var repository in client.GetRepositoryNamesAsync(cancellationToken))
                {
                    // CONSIDER: Allow user to configure a filter for repository names
                    //   Question: If the user has a module alias set up in bicepconfig.json that doesn't match
                    //     the filter, should we still show it in the list?
                    //   Question: What if the user specifically presses CTRL+ENTER on a path that doesn't match the filter?

                    if (catalog.Count >= maxResults)
                    {
                        Trace.WriteLine($"Stopping catalog enumeration after reaching {maxResults} repositories.");
                        break;
                    }

                    catalog.Add(repository);
                }

                return [.. catalog];
            }

            try
            {
                // Try authenticated client first.
                Trace.WriteLine($"Attempt to list catalog for registry {registryUri} using authentication.");
                return await GetCatalogInternalAsync(anonymousAccess: false, cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.Status == 401 || exception.Status == 403)
            {
                // Fall back to anonymous client.
                Trace.WriteLine($"Authenticated attempt to list catalog for registry {registryUri} failed, received code {exception.Status}. Falling back to anonymous.");
                return await GetCatalogInternalAsync(anonymousAccess: true, cancellationToken);
            }
            catch (CredentialUnavailableException)
            {
                // Fall back to anonymous client.
                Trace.WriteLine($"Authenticated attempt to pull catalog for registry {registryUri} failed due to missing login step. Falling back to anonymous.");
                return await GetCatalogInternalAsync(anonymousAccess: true, cancellationToken);
            }

            async Task<string[]> GetCatalogInternalAsync(bool anonymousAccess, CancellationToken cancellationToken)
            {
                var client = CreateContainerClient(cloud, registryUri, anonymousAccess);
                return await GetCatalogAsync(client, maxResults, cancellationToken);
            }
        }

        public async Task<IReadOnlyList<string>> GetRepositoryTagsAsync(
            IBicepCloudConfiguration cloud,
            string registry,
            string repository,
            CancellationToken cancellationToken = default)
        {
            var registryUri = GetRegistryUri(registry);

            try
            {
                // Try authenticated client first.
                Trace.WriteLine($"Attempting to list repository tags for module {registryUri}/{repository} using authentication.");
                return await GetTagsInternalAsync(anonymousAccess: false, cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.Status == 401 || exception.Status == 403)
            {
                // Fall back to anonymous client.
                Trace.WriteLine($"Authenticated attempt to list repository tags for module {registryUri}/{repository} failed, received code {exception.Status}. Falling back to anonymous.");
                return await GetTagsInternalAsync(anonymousAccess: true, cancellationToken);
            }
            catch (CredentialUnavailableException)
            {
                // Fall back to anonymous client.
                Trace.WriteLine($"Authenticated attempt to list repository tags for module {registryUri}/{repository} failed due to missing login step. Falling back to anonymous.");
                return await GetTagsInternalAsync(anonymousAccess: true, cancellationToken);
            }

            async Task<IReadOnlyList<string>> GetTagsInternalAsync(bool anonymousAccess, CancellationToken cancellationToken)
            {
                var client = CreateContainerClient(cloud, registryUri, anonymousAccess);

                var tags = new List<string>();
                await foreach (var manifestProps in client.GetRepository(repository).GetAllManifestPropertiesAsync(cancellationToken: cancellationToken))
                {
                    foreach (var tag in manifestProps.Tags)
                    {
                        tags.Add(tag);
                    }
                }

                return [.. tags];
            }
        }

        public async Task<OciArtifactPayload> PullArtifactAsync(
            IBicepCloudConfiguration cloud,
            IOciArtifactAddressComponents artifactReference,
            CancellationToken cancellationToken = default)
            => await ExecuteBlobClientOperationAsync(
                cloud,
                artifactReference,
                (client, ct) => DownloadManifestAndLayersAsync(artifactReference, client, ct),
                cancellationToken);

        public async Task<(string Digest, OciManifest Manifest)> PullManifestAsync(
            IBicepCloudConfiguration cloud,
            IOciArtifactAddressComponents artifactReference,
            CancellationToken cancellationToken = default)
        {
            var (_, digest, manifest) = await ExecuteBlobClientOperationAsync(
                cloud,
                artifactReference,
                (client, ct) => DownloadManifestAsync(artifactReference, client, ct),
                cancellationToken);
            return (digest, manifest);
        }

        // Runs a blob-client pull anonymously first and falls back to an authenticated client on failure.
        // InvalidArtifactException is not retried because it indicates a malformed artifact rather than an auth error.
        // Note: catalog/tag listing above uses the opposite order (authenticated first, then anonymous).
        private async Task<T> ExecuteBlobClientOperationAsync<T>(
            IBicepCloudConfiguration cloud,
            IOciArtifactAddressComponents artifactReference,
            Func<ContainerRegistryContentClient, CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken)
        {
            async Task<T> ExecuteInternalAsync(bool anonymousAccess, CancellationToken ct)
            {
                var client = CreateBlobClient(cloud, artifactReference, anonymousAccess);
                return await operation(client, ct);
            }

            try
            {
                // Try anonymous auth first.
                Trace.WriteLine($"Attempting to pull artifact for module {artifactReference.ArtifactId} with anonymous authentication.");
                return await ExecuteInternalAsync(anonymousAccess: true, cancellationToken);
            }
            catch (InvalidArtifactException invalidArtifactException)
            {
                Trace.WriteLine($"Anonymous authentication failed with invalid artifact exception: {invalidArtifactException.Message}. Not retrying.");
                throw;
            }
            catch (RequestFailedException requestedFailedException) when (requestedFailedException.Status is 401 or 403)
            {
                Trace.WriteLine($"Anonymous authentication failed with status code {requestedFailedException.Status}. Retrying with authenticated client.");
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Anonymous authentication failed with unexpected exception {exception.Message}. Retrying with authenticated client.");
            }

            // Fall back to authenticated client.
            return await ExecuteInternalAsync(anonymousAccess: false, cancellationToken);
        }

        public async Task PushArtifactAsync(
            IBicepCloudConfiguration cloud,
            IOciArtifactReference artifactReference,
            OciArtifactPayload payload,
            CancellationToken cancellationToken = default)
        {
            // push is not supported anonymously
            var blobClient = this.CreateBlobClient(cloud, artifactReference, anonymousAccess: false);

            if (payload.Config is { } config)
            {
                _ = await blobClient.UploadBlobAsync(config, cancellationToken);
            }

            foreach (var layer in payload.Manifest.Layers)
            {
                _ = await blobClient.UploadBlobAsync(payload.GetLayer(layer), cancellationToken);
            }

            /* Sample artifact manifest:
                {
                    "schemaVersion": 2,
                    "artifactType": "application/vnd.ms.bicep.module.artifact",
                    "config": {
                        "mediaType": "application/vnd.ms.bicep.module.config.v1+json",
                        "digest": "sha256:...",
                        "size": 2
                    },
                    "layers": [
                        {
                        "mediaType": "application/vnd.ms.bicep.module.layer.v1+json",
                        "digest": "sha256:...",
                        "size": 2774
                        }
                    ],
                    "annotations": {
                        "org.opencontainers.image.description": "module description"
                        "org.opencontainers.image.documentation": "https://www.contoso.com/moduledocumentation.html"
                    }
                }
             */

            _ = await blobClient.SetManifestAsync(payload.ManifestData, artifactReference.Tag, mediaType: ManifestMediaType.OciImageManifest, cancellationToken: cancellationToken);
        }

        private static Uri GetRegistryUri(IOciArtifactAddressComponents artifactReference) => GetRegistryUri(artifactReference.Registry);
        private static Uri GetRegistryUri(string loginServer) => new($"https://{loginServer}");

        private ContainerRegistryContentClient CreateBlobClient(
            IBicepCloudConfiguration cloud,
            IOciArtifactAddressComponents artifactReference,
            bool anonymousAccess) => anonymousAccess
            ? this.clientFactory.CreateAnonymousBlobClient(cloud, GetRegistryUri(artifactReference), artifactReference.Repository)
            : this.clientFactory.CreateAuthenticatedBlobClient(cloud, GetRegistryUri(artifactReference), artifactReference.Repository);

        private ContainerRegistryClient CreateContainerClient(
            IBicepCloudConfiguration cloud,
            Uri registryUri,
            bool anonymousAccess) => anonymousAccess
            ? this.clientFactory.CreateAnonymousContainerClient(cloud, registryUri)
            : this.clientFactory.CreateAuthenticatedContainerClient(cloud, registryUri);

        private static async Task<(BinaryData Data, string Digest, OciManifest Manifest)> DownloadManifestAsync(IOciArtifactAddressComponents artifactReference, ContainerRegistryContentClient client, CancellationToken cancellationToken)
        {
            GetManifestResult manifestResult;
            try
            {
                // either Tag or Digest is null (enforced by reference parser)
                var tagOrDigest = artifactReference.Tag
                    ?? artifactReference.Digest
                    ?? throw new ArgumentNullException($"The specified artifact reference '{artifactReference.ArtifactId}' has both {nameof(artifactReference.Tag)} and {nameof(artifactReference.Digest)} set to null.");

                manifestResult = await client.GetManifestAsync(tagOrDigest, cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.Status == 404)
            {
                // manifest does not exist
                Trace.WriteLine($"Manifest for module {artifactReference.ArtifactId} could not be found in the registry.");
                throw new OciArtifactRegistryException("The artifact does not exist in the registry.", exception);
            }

            if (manifestResult.Manifest.ToArray().Length == 0)
            {
                throw new InvalidArtifactException("Invalid manifest");
            }

            // the Value is disposable, but we are not calling it because we need to pass the stream outside of this scope (and it will GC correctly)
            using var stream = manifestResult.Manifest.ToStream();

            // BUG: The SDK internally consumed the stream for validation purposes and left position at the end
            stream.Position = 0;
            ValidateManifestResponse(manifestResult);

            var deserializedManifest = OciManifest.FromBinaryData(manifestResult.Manifest) ?? throw new InvalidOperationException("the manifest is not a valid OCI manifest");
            return (manifestResult.Manifest, manifestResult.Digest, deserializedManifest);
        }

        private static async Task<OciArtifactPayload> DownloadManifestAndLayersAsync(IOciArtifactAddressComponents artifactReference, ContainerRegistryContentClient client, CancellationToken cancellationToken)
        {
            var (manifestData, _, deserializedManifest) = await DownloadManifestAsync(artifactReference, client, cancellationToken);
            var blobsByDigest = ImmutableDictionary.CreateBuilder<string, BinaryData>();
            foreach (var (layer, data) in await PullLayersAsync(client, deserializedManifest.Layers))
            {
                blobsByDigest[layer.Digest] = data;
            }

            if (!deserializedManifest.Config.IsEmpty())
            {
                blobsByDigest[deserializedManifest.Config.Digest] = await PullLayerAsync(client, deserializedManifest.Config, cancellationToken);
            }

            return new OciArtifactPayload(manifestData, blobsByDigest.ToImmutable());
        }

        private static async Task<(OciDescriptor Layer, BinaryData Data)[]> PullLayersAsync(ContainerRegistryContentClient client, IEnumerable<OciDescriptor> layers)
        {
            var pulledLayers = new List<(OciDescriptor, BinaryData)>();

            foreach (var batch in layers.Chunk(MaxConcurrentLayerDownloads))
            {
                var pulledBatch = await Task.WhenAll(batch.Select(async layer => (layer, await PullLayerAsync(client, layer))));

                pulledLayers.AddRange(pulledBatch);
            }

            return [.. pulledLayers];
        }

        private static async Task<BinaryData> PullLayerAsync(ContainerRegistryContentClient client, OciDescriptor layer, CancellationToken cancellationToken = default)
        {
            DownloadRegistryBlobResult blobResult;
            try
            {
                blobResult = await client.DownloadBlobContentAsync(layer.Digest, cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.Status == 404)
            {
                throw new InvalidArtifactException($"The manifest refers to a blob that does not exist in the registry (digest \"{layer.Digest}\").", exception);
            }

            ValidateBlobResponse(blobResult, layer);

            return blobResult.Content;
        }

        private static void ValidateBlobResponse(DownloadRegistryBlobResult blobResult, OciDescriptor descriptor)
        {
            var data = blobResult.Content;
            var dataSize = data.ToArray().Length;

            if (descriptor.Size != dataSize)
            {
                throw new InvalidArtifactException($"Expected blob size of {descriptor.Size} bytes but received {dataSize} bytes from the registry.");
            }
            string digestFromContents = OciDescriptor.ComputeDigest(DigestAlgorithmIdentifier, data);

            if (!string.Equals(descriptor.Digest, digestFromContents, StringComparison.Ordinal))
            {
                throw new InvalidArtifactException($"There is a mismatch in the layer digests. Received content digest = {digestFromContents}, Requested digest = {descriptor.Digest}");
            }
        }

        private static void ValidateManifestResponse(GetManifestResult manifest)
        {
            var digestFromRegistry = manifest.Digest;
            string digestFromContent = OciDescriptor.ComputeDigest(DigestAlgorithmIdentifier, manifest.Manifest);

            if (!string.Equals(digestFromRegistry, digestFromContent, DigestComparison))
            {
                throw new OciArtifactRegistryException($"There is a mismatch in the manifest digests. Received content digest = {digestFromContent}, Digest in registry response = {digestFromRegistry}");
            }
        }
    }
}
