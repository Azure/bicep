// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using Azure.Bicep.Types.Az;
using Bicep.Core;
using Bicep.Core.Analyzers.Interfaces;
using Bicep.Core.Analyzers.Linter;
using Bicep.Core.Analyzers.Linter.ApiVersions;
using Bicep.Core.Artifacts.Catalog;
using Bicep.Core.Artifacts.Catalog.Brm;
using Bicep.Core.Artifacts.Catalog.PrivateRegistries;
using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.AzureApi;
using Bicep.Core.Configuration;
using Bicep.Core.Documentation;
using Bicep.Core.Features;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.Oci.Oras;
using Bicep.Core.RegistryClients.TemplateSpecs;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.TypeSystem.Providers;
using Bicep.Core.TypeSystem.Providers.Az;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Environment = Bicep.Core.Utils.Environment;

namespace Microsoft.Extensions.DependencyInjection;

public static class BicepCoreServiceCollectionExtensions
{
    public static IServiceCollection AddBicepCore(this IServiceCollection services)
    {
        services.TryAddSingleton<INamespaceProvider, NamespaceProvider>();
        services.TryAddSingleton<AzResourceTypeProvider>(_ => AzResourceTypeProvider.Instance);
        services.TryAddSingleton<AzApiVersionProvider>();
        services.TryAddSingleton<IResourceTypeProviderFactory, ResourceTypeProviderFactory>();
        services.TryAddSingleton<IContainerRegistryClientFactory, ContainerRegistryClientFactory>();
        services.TryAddSingleton<AzureContainerRegistryManager>();
        services.TryAddSingleton<DockerCredentialProvider>();
        services.TryAddSingleton<OrasOciRegistryTransport>();
        services.TryAddSingleton<IOciRegistryTransportFactory, OciRegistryTransportFactory>();
        services.AddHttpClient(OrasOciRegistryTransport.RegistryHttpClient)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { MaxAutomaticRedirections = 10 });
        services.AddHttpClient(OrasOciRegistryTransport.AuthenticationHttpClient)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.TryAddSingleton<ITemplateSpecClientFactory, TemplateSpecClientFactory>();
        services.TryAddSingleton<IArmClientProvider, ArmClientProvider>();
        services.TryAddSingleton<IRemoteArtifactContextFactory, RemoteArtifactContextFactory>();
        services.TryAddSingleton<LocalPathResolver>();
        services.TryAddSingleton<IArtifactReferenceFactory, ArtifactReferenceFactory>();
        services.TryAddSingleton<ArtifactRedirectMatcher>();
        services.TryAddSingleton(sp => ArtifactReferenceResolver.Create(
            sp.GetRequiredService<IArtifactReferenceFactory>(),
            sp.GetRequiredService<ArtifactRedirectMatcher>(),
            sp.GetRequiredService<IFileExplorer>(),
            sp.GetRequiredService<IBicepConfigurationManager>()));
        services.TryAddSingleton<IRemoteArtifactRestorer, RemoteArtifactRestorer>();
        services.TryAddSingleton<RegistryConfiguration>(serviceProvider =>
        {
            var environment = serviceProvider.GetRequiredService<IEnvironment>();
            var additionalTrustedRegistries = RegistryConfiguration.ParseTrustedRegistries(environment.GetVariable(BicepEnvironmentVariables.TrustedRegistries));
            return new RegistryConfiguration(PermitUntrustedRegistries: false, additionalTrustedRegistries);
        });
        services.TryAddSingleton<CloudConfigurationTrustPolicy>(serviceProvider =>
        {
            var environment = serviceProvider.GetRequiredService<IEnvironment>();
            return CloudConfigurationTrustPolicy.FromEnvironmentValue(environment.GetVariable(BicepEnvironmentVariables.TrustedClouds));
        });
        services.TryAddSingleton<BicepEnvironmentSettings>(serviceProvider =>
            BicepEnvironmentSettings.FromEnvironment(serviceProvider.GetRequiredService<IEnvironment>()));
        services.TryAddSingleton(sp => new OciArtifactRegistry(
            sp.GetRequiredService<RegistryConfiguration>(),
            sp.GetRequiredService<IOciRegistryTransportFactory>(),
            sp.GetService<ILogger<OciArtifactRegistry>>() ?? NullLogger<OciArtifactRegistry>.Instance));
        services.TryAddSingleton<TemplateSpecArtifactRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRemoteArtifactRegistry, OciArtifactRegistry>(sp => sp.GetRequiredService<OciArtifactRegistry>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRemoteArtifactRegistry, TemplateSpecArtifactRegistry>(sp => sp.GetRequiredService<TemplateSpecArtifactRegistry>()));
        services.TryAddSingleton<ITokenCredentialFactory, TokenCredentialFactory>();
        services.TryAddSingleton<IEnvironment, Environment>();
        services.AddBicepFileSystem();
        services.TryAddSingleton<IAuxiliaryFileCache, AuxiliaryFileCache>();
        services.TryAddSingleton<ExplicitConfigurationContext>();
        services.TryAddSingleton<BicepConfigurationManager>();
        services.TryAddSingleton<IBicepConfigurationManager>(sp => sp.GetRequiredService<BicepConfigurationManager>());
        services.TryAddSingleton<IBicepAnalyzer, LinterAnalyzer>();
        services.TryAddSingleton<IFeatureProviderFactory, FeatureProviderFactory>();
        services.TryAddSingleton(CompilerVersionCheckOptions.Default);
        services.TryAddSingleton<ILinterRulesProvider, LinterRulesProvider>();
        services.TryAddSingleton<ISourceFileFactory, SourceFileFactory>();
        services.TryAddSingleton<IBicepDocumentationGenerator, BicepDocumentationGenerator>();
        services.AddBicepRegistryCatalogServices();
        services.TryAddSingleton<BicepCompiler>();

        return services;
    }

    public static IServiceCollection AddBicepRegistryCatalogServices(this IServiceCollection services)
    {
        services.TryAddSingleton<IBrmMetadataProvider, BrmMetadataProvider>();
        services.TryAddSingleton<IRegistryModuleCatalog, RegistryModuleCatalog>();
        services.TryAddSingleton<IPrivateAcrModuleMetadataProviderFactory, PrivateAcrModuleMetadataProviderFactory>();

        // using type based registration for Http clients so dependencies can be injected automatically
        // without manually constructing up the graph, see https://learn.microsoft.com/en-us/dotnet/core/extensions/httpclient-factory#typed-clients
        services
            .AddHttpClient<IBrmIndexHttpClient, BrmIndexHttpClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            });

        return services;
    }
}
