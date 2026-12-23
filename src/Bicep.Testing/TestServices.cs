// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Abstractions;
using Bicep.Core;
using Bicep.Core.Analyzers.Interfaces;
using Bicep.Core.Analyzers.Linter;
using Bicep.Core.AzureApi;
using Bicep.Core.Configuration;
using Bicep.Core.Features;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.TemplateSpecs;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.TypeSystem.Providers;
using Bicep.Core.TypeSystem.Types;
using Bicep.Core.Utils;
using Bicep.Decompiler;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using Bicep.Testing.Fakes;
using Bicep.Testing.Fakes.TypeSystem;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bicep.Testing
{
    public class TestServices
    {
        private const string MockRegistries =
            "mockregistry.io,registry.contoso.io,example.com,localhost,fake,mcr.private.com," +
            "mock-registry-one.invalid,mock-registry-two.invalid,port.invalid,ipv4.invalid,ipv4-port.invalid,ipv6.invalid,ipv6-port.invalid";

        public static readonly RegistryTrustPolicy TestRegistryTrustPolicy = CreateRegistryTrustPolicy(MockRegistries);

        public static RegistryTrustPolicy CreateRegistryTrustPolicy(string registries) =>
            new(new BicepEnvironmentSettings(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.TrustedRegistries, registries)), new InMemoryFileExplorer()));

        private readonly IServiceCollection services;
        private IServiceProvider serviceProvider = null!;
        private bool dirty;

        public TestServices()
        {
            // Don't register the file IO types. We are abusing the real file system for tests which
            // causes a lot of TestResults garbages. Tests should be more explicit about the file IO types they use.
            this.services = new ServiceCollection()
                .AddSingleton<IEnvironment>(FakeEnvironment.Default)
                .AddSingleton(BicepVersionInfo.Development)
                .AddBicepCore()
                .AddBicepDecompiler()
                .AddSingleton(TestRegistryTrustPolicy)
                .AddSingleton<IActiveSourceFileSet, ActiveSourceFileSet>();
            this.dirty = true;
        }

        public TestServices AddSingleton<TService>(TService implementationInstance)
            where TService : class
        {
            this.services.AddSingleton<TService>(implementationInstance);
            this.dirty = true;

            return this;
        }

        public TestServices RemoveAll<TService>()
            where TService : class
        {
            this.services.RemoveAll<TService>();

            this.dirty = true;

            return this;
        }

        public TestServices ReplaceSingleton<TService>(TService implementationInstance)
            where TService : class =>
            this.RemoveAll<TService>().AddSingleton(implementationInstance);

        public TestServices AddSingleton<TInterface, TImpl>()
            where TInterface : class
            where TImpl : class, TInterface
        {
            this.services.AddSingleton<TInterface, TImpl>();
            this.dirty = true;

            return this;
        }

        public TestServices AddFileSystem(IFileSystem fileSystem) => this.AddSingleton(fileSystem);

        public TestServices AddFileExplorer(IFileExplorer fileExplorer) => this.AddSingleton(fileExplorer);

        public TestServices AddContainerRegistryClientFactory(IContainerRegistryClientFactory containerRegistryClientFactory) => this.AddSingleton(containerRegistryClientFactory);

        public TestServices AddTemplateSpecClientFactory(ITemplateSpecClientFactory templateSpecClientFactory) => this.AddSingleton(templateSpecClientFactory);

        public TestServices AddExternalArtifactManager(TestExternalArtifactManager artifactManager)
        {
            artifactManager.Register(this);

            return this;
        }

        public TestServices AddResourceTypeProviderFactory(IResourceTypeProviderFactory resourceTypeProviderFactory) => this.AddSingleton(resourceTypeProviderFactory);

        public TestServices AddAzureResourceTypeLoader(IResourceTypeLoader resourceTypeLoader) => this.AddResourceTypeProviderFactory(FakeResourceTypeProviderFactory.ForAzureResourceTypeLoader(resourceTypeLoader));

        public TestServices AddAzureResourceTypes(IEnumerable<ResourceTypeComponents> resourceTypes) => this.AddResourceTypeProviderFactory(FakeResourceTypeProviderFactory.ForAzureResourceTypes(resourceTypes));

        public T Get<T>() where T : notnull
        {
            if (this.dirty)
            {
                this.serviceProvider = this.services.BuildServiceProvider();
                this.dirty = false;
            }


            return this.serviceProvider.GetRequiredService<T>();
        }
    }
}
