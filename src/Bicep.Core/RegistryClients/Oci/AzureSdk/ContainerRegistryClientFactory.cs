// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Containers.ContainerRegistry;
using Azure.Core;
using Bicep.Core.Artifacts;
using Bicep.Core.AzureApi;
using Bicep.Core.Configuration;
using Bicep.Core.Tracing;

namespace Bicep.Core.RegistryClients.Oci.AzureSdk
{
    public class ContainerRegistryClientFactory : IContainerRegistryClientFactory
    {
        private readonly ITokenCredentialFactory credentialFactory;
        private readonly RegistryTrustPolicy registryTrustPolicy;

        public ContainerRegistryClientFactory(RegistryTrustPolicy registryTrustPolicy, ITokenCredentialFactory credentialFactory)
        {
            this.registryTrustPolicy = registryTrustPolicy;
            this.credentialFactory = credentialFactory;
        }

        public ContainerRegistryContentClient CreateAuthenticatedBlobClient(IBicepCloudConfiguration cloud, Uri registryUri, string repository)
        {
            var credential = CreateRegistryCredential(cloud, registryUri);
            return new(registryUri, repository, credential, CreateClientOptions(cloud));
        }

        public ContainerRegistryContentClient CreateAnonymousBlobClient(IBicepCloudConfiguration cloud, Uri registryUri, string repository)
        {
            ThrowIfRegistryNotTrusted(registryUri);

            var options = CreateClientOptions(cloud);
            return new(registryUri, repository, options);
        }

        public ContainerRegistryClient CreateAuthenticatedContainerClient(IBicepCloudConfiguration cloud, Uri registryUri)
        {
            var credential = CreateRegistryCredential(cloud, registryUri);
            return new(registryUri, credential, CreateClientOptions(cloud));
        }

        public ContainerRegistryClient CreateAnonymousContainerClient(IBicepCloudConfiguration cloud, Uri registryUri)
        {
            ThrowIfRegistryNotTrusted(registryUri);

            var options = CreateClientOptions(cloud);
            return new(registryUri, options);
        }

        private TokenCredential CreateRegistryCredential(IBicepCloudConfiguration cloud, Uri registryUri)
        {
            ThrowIfRegistryNotTrusted(registryUri);

            if (!registryTrustPolicy.CanUseAzureCredentials(registryUri.Host))
            {
                throw new ArtifactException($"Azure authentication is not supported for '{registryUri.Host}'. For Azure Container Registry (ACR), use the registry's login server. For a non-ACR registry or an ACR custom domain that supports Docker authentication, enable the 'ociEnabled' experimental feature and use Docker credentials.");
            }

            return credentialFactory.CreateChain(cloud.CredentialPrecedence, cloud.CredentialOptions, cloud.ActiveDirectoryAuthorityUri);
        }

        private static ContainerRegistryClientOptions CreateClientOptions(IBicepCloudConfiguration cloud)
        {
            var options = new ContainerRegistryClientOptions();
            options.Diagnostics.ApplySharedContainerRegistrySettings();
            options.Audience = new ContainerRegistryAudience(cloud.ResourceManagerAudience);
            return options;
        }

        private void ThrowIfRegistryNotTrusted(Uri registryUri)
        {
            // This should have been already checked to raise an informative error message,
            // but also check here to ensure it's not possible to violate this security requirement.

            if (!registryTrustPolicy.IsRegistryTrusted(registryUri.Host))
            {
                throw new InvalidOperationException($"Registry {registryUri.Host} is not trusted. Cannot create authenticated client.");
            }
        }
    }
}
