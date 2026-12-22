// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Bicep.Core.FileSystem;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.TemplateSpecs;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Features;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.Utils;
using Bicep.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using static Bicep.Core.UnitTests.Utils.RegistryHelper;

namespace Bicep.Core.Samples
{
    public static class DataSetsExtensions
    {
        public static IEnumerable<object[]> ToDynamicTestData(this IEnumerable<DataSet> source) => source.Select(ToDynamicTestData);

        public static object[] ToDynamicTestData(this DataSet ds) => [ds];

        public static bool HasCrLfNewlines(this DataSet dataSet)
            => dataSet.Name.EndsWith("_CRLF", StringComparison.Ordinal);

        public static string SaveFilesToTestDirectory(this DataSet dataSet, TestContext testContext)
            => FileHelper.SaveEmbeddedResourcesWithPathPrefix(testContext, typeof(DataSet).Assembly, dataSet.GetStreamPrefix());

        public static async Task<(Compilation compilation, string outputDirectory, Uri fileUri)> SetupPrerequisitesAndCreateCompilation(
            this DataSet dataSet,
            TestContext testContext,
            FeatureProviderOverrides? features = null)
        {
            features ??= new();
            FileHelper.GetCacheRootDirectory(testContext).EnsureExists();

            var outputDirectory = dataSet.SaveFilesToTestDirectory(testContext);
            var artifactManager = new TestExternalArtifactManager(TestCompiler.ForMockFileSystemCompilation().WithFeatureOverrides<FeatureProviderOverrides, OverriddenFeatureProviderFactory>(features));
            await dataSet.PublishAllDataSetArtifacts(artifactManager, publishSource: true);

            var compiler = new ServiceBuilder()
                .WithArtifactCache(testContext)
                .WithFeatureOverrides(features)
                .WithRegistration(s => s.WithAnalyzersCodesToDisableConfiguration(BicepTestConstants.TestAnalyzersToSkip))
                .WithTestArtifactManager(artifactManager)
                .Build()
                .GetCompiler();

            var fileUri = PathHelper.FilePathToFileUrl(Path.Combine(outputDirectory, DataSet.TestFileMain));
            var compilation = await compiler.CreateCompilation(fileUri.ToIOUri());

            return (compilation, outputDirectory, fileUri);
        }

        public static async Task PublishAllDataSetArtifacts(this DataSet dataSet, TestExternalArtifactManager manager, bool publishSource = true)
        {
            manager.UpsertTemplateSpecs(dataSet.TemplateSpecs.Select(kvp => MockRegistry.ConvertExternalModuleInfoToMockTemplateSpecData(kvp.Value)));
            await manager.PublishRegistryModules(dataSet.RegistryModules.Select(m => new TestExternalArtifactManager.RegistryModulePublishArguments(m.Value.Metadata.Target, m.Value.ModuleSource, publishSource)));
            await manager.PublishExtensions(MockRegistry.CreateDefaultMockExtensions());
        }

        public static IContainerRegistryClientFactory CreateMockRegistryClients(
            this DataSet dataSet,
            params RepoDescriptor[] additionalClients)
            => CreateMockRegistryClients(dataSet.RegistryModules, additionalClients);

        public static IContainerRegistryClientFactory CreateMockRegistryClients(
            ImmutableDictionary<string, DataSet.ExternalModuleInfo> registryModules,
            params RepoDescriptor[] additionalClients)
        {
            var services = ServiceBuilder.Create(s => s.WithDisabledAnalyzersConfiguration()
                .AddSingleton(BicepTestConstants.ClientFactory)
                .AddSingleton(BicepTestConstants.TemplateSpecClientFactory));

            var referenceFactory = services.Construct<IArtifactReferenceFactory>();
            var sourceFileFactory = services.Construct<ISourceFileFactory>();
            var referencingUri = BicepTestConstants.DummyBicepFile.FileHandle.Uri;

            var clients = new List<RepoDescriptor>();

            foreach (var (moduleName, publishInfo) in registryModules)
            {
                var target = publishInfo.Metadata.Target;

                if (!referenceFactory.TryCreateModuleReference(referencingUri, target).IsSuccess(out var @ref) || @ref is not OciArtifactReference targetReference)
                {
                    throw new InvalidOperationException($"Module '{moduleName}' has an invalid target reference '{target}'. Specify a reference to an OCI artifact.");
                }

                clients.Add(new(targetReference.Registry, targetReference.Repository, ["tag"]));
            }

            return RegistryHelper.CreateMockRegistryClient([.. clients, .. additionalClients]);
        }

        public static ITemplateSpecClientFactory CreateEmptyTemplateSpecClientFactory()
            => CreateMockTemplateSpecClientFactory([]);

        public static ITemplateSpecClientFactory CreateMockTemplateSpecClientFactory(this DataSet dataSet, TestContext _)
            => CreateMockTemplateSpecClientFactory(dataSet.TemplateSpecs);

        public static ITemplateSpecClientFactory CreateMockTemplateSpecClientFactory(ImmutableDictionary<string, DataSet.ExternalModuleInfo> templateSpecs)
        {
            var services = ServiceBuilder.Create(s => s.WithDisabledAnalyzersConfiguration()
                .AddSingleton(BicepTestConstants.ClientFactory)
                .AddSingleton(BicepTestConstants.TemplateSpecClientFactory));

            var referenceFactory = services.Construct<IArtifactReferenceFactory>();
            var sourceFileFactory = services.Construct<ISourceFileFactory>();
            var referencingUri = BicepTestConstants.DummyBicepFile.FileHandle.Uri;
            var clientMocksBySubscription = new Dictionary<string, Mock<ITemplateSpecClient>>();

            foreach (var (moduleName, templateSpecInfo) in templateSpecs)
            {
                if (!referenceFactory.TryCreateModuleReference(referencingUri, templateSpecInfo.Metadata.Target).IsSuccess(out var @ref) || @ref is not TemplateSpecArtifactReference reference)
                {
                    throw new InvalidOperationException($"Module '{moduleName}' has an invalid target reference '{templateSpecInfo.Metadata.Target}'. Specify a reference to a template spec.");
                }

                clientMocksBySubscription.TryAdd(reference.SubscriptionId, StrictMock.Of<ITemplateSpecClient>());
                clientMocksBySubscription[reference.SubscriptionId]
                    .Setup(x => x.GetTemplateSpecVersionAsync(reference.TemplateSpecResourceId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new TemplateSpecVersion(templateSpecInfo.ModuleSource));
            }

            var clientFactoryMock = StrictMock.Of<ITemplateSpecClientFactory>();
            clientFactoryMock
                .Setup(x => x.CreateClient(It.IsAny<IBicepCloudConfiguration>(), It.IsAny<string>()))
                .Returns<IBicepCloudConfiguration, string>((_, subscriptionId) =>
                    clientMocksBySubscription.TryGetValue(subscriptionId, out var client)
                        ? client.Object
                        : throw new InvalidOperationException($"No mock client was registered for subscription '{subscriptionId}'."));

            return clientFactoryMock.Object;
        }

        public static async Task PublishModulesToRegistryAsync(this DataSet dataSet, IContainerRegistryClientFactory clientFactory, bool publishSource = true)
            => await PublishModulesToRegistryAsync(dataSet.RegistryModules, clientFactory, publishSource);

        public static async Task PublishModulesToRegistryAsync(ImmutableDictionary<string, DataSet.ExternalModuleInfo> registryModules, IContainerRegistryClientFactory clientFactory, bool publishSource)
        {
            foreach (var (moduleName, publishInfo) in registryModules)
            {
                await RegistryHelper.PublishModuleToRegistryAsync(
                    new ServiceBuilder(),
                    clientFactory,
                    BicepTestConstants.FileSystem,
                    new(publishInfo.Metadata.Target, publishInfo.ModuleSource, WithSource: publishSource, DocumentationUri: null));
            }
        }
    }
}
