// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Abstractions;
using Azure.Bicep.Types.Az;
using Azure.Containers.ContainerRegistry;
using Bicep.Core.Analyzers.Linter;
using Bicep.Core.Analyzers.Linter.Rules;
using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.AzureApi;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Features;
using Bicep.Core.FileSystem;
using Bicep.Core.Json;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.TemplateSpecs;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Providers;
using Bicep.Core.TypeSystem.Providers.Az;
using Bicep.Core.UnitTests.Features;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.Utils;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.FileSystem;
using Bicep.IO.InMemory;
using Bicep.Testing;
using Bicep.Testing.Extensions;
using Bicep.Testing.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.WindowsAzure.ResourceStack.Common.Extensions;
using Moq;
using OnDiskFileSystem = System.IO.Abstractions.FileSystem;

namespace Bicep.Core.UnitTests
{
    public static class BicepTestConstants
    {
        public const string BicepRegistryFolderName = "br";

        public const string GeneratorTemplateHashPath = "metadata._generator.templateHash";

        public static readonly IFileSystem FileSystem = new OnDiskFileSystem();

        public static readonly IFileExplorer FileExplorer = new FileSystemFileExplorer(FileSystem);

        public static readonly FeatureProviderOverrides FeatureOverrides = new();

        public static readonly IEnvironment EmptyEnvironment = FakeEnvironment.Default;

        public static readonly BicepEnvironmentSettings EmptyEnvironmentSettings = new(EmptyEnvironment, FileExplorer);

        public static readonly CloudTrustPolicy TestCloudTrustPolicy = new(EmptyEnvironmentSettings);

        public static readonly RegistryTrustPolicy TestRegistryTrustPolicy = TestServices.TestRegistryTrustPolicy;

        public static readonly RegistryTrustPolicy BuiltInRegistryTrustPolicy = new(EmptyEnvironmentSettings);

        public static readonly BicepConfigurationManager ConfigurationManager = CreateFilesystemConfigurationManager();

        public static readonly IFeatureProviderFactory FeatureProviderFactory = new OverriddenFeatureProviderFactory(CreateFeatureProviderFactory(ConfigurationManager, FileExplorer), FeatureOverrides);

        public static readonly IAuxiliaryFileCache AuxiliaryFileCache = new AuxiliaryFileCache();

        public static readonly LocalPathResolver LocalPathResolver = new(FileExplorer, ConfigurationManager, FeatureProviderFactory);

        // Without registries: source files only resolve auxiliary files through it, which are always local.
        public static readonly ArtifactReferenceResolver ReferenceResolver = ArtifactReferenceResolver.Create(
            new ArtifactReferenceFactory([], ConfigurationManager, FeatureProviderFactory, new RemoteArtifactContextFactory(ConfigurationManager, FeatureProviderFactory, BicepTestConstants.EmptyEnvironmentSettings), LocalPathResolver),
            new ArtifactRedirectMatcher(ConfigurationManager, FeatureProviderFactory, FileExplorer),
            FileExplorer,
            ConfigurationManager);

        public static readonly ISourceFileFactory SourceFileFactory = new SourceFileFactory(ConfigurationManager, FeatureProviderFactory, AuxiliaryFileCache, FileExplorer, ReferenceResolver, LocalPathResolver);

        public static readonly BicepFile DummyBicepFile = CreateDummyBicepFile();

        public static readonly AzResourceTypeProvider AzResourceTypeProvider = new(new AzResourceTypeLoader(new AzTypeLoader()));

        public static readonly IResourceTypeProviderFactory ResourceTypeProviderFactory = new ResourceTypeProviderFactory(AzResourceTypeProvider);

        public static readonly IContainerRegistryClientFactory ClientFactory = StrictMock.Of<IContainerRegistryClientFactory>().Object;

        public static readonly ITemplateSpecClientFactory TemplateSpecClientFactory = StrictMock.Of<ITemplateSpecClientFactory>().Object;

        // Rules that are currently skipped due to configuration for ProgramsShouldProduceExpectedDiagnostics
        public static readonly string[] TestAnalyzersToSkip = [UseRecentApiVersionRule.Code, UseRecentModuleVersionsRule.Code, NoHardcodedLocationRule.Code, ExplicitValuesForLocationParamsRule.Code, NoLocationExprOutsideParamsRule.Code, NoModuleNameRule.Code, NoHardcodedOutputsRule.Code, UseDescriptionParametersRule.Code, UseDescriptionVarsRule.Code, UseDescriptionOutputRule.Code, UseDescriptionTypeRule.Code, UseDescriptionTypePropertyRule.Code];

        public static readonly IBicepConfiguration BuiltInConfiguration = TestConfigurations.BuiltInWithStableAnalyzers;

        public static readonly IBicepConfigurationManager BuiltInOnlyConfigurationManager = BuiltInConfiguration.WithStaticConfiguration();

        public static readonly IFeatureProvider Features = new OverriddenFeatureProvider(new FeatureProvider(BuiltInConfiguration), FeatureOverrides);

        public static readonly OciArtifactContext OciArtifactContext = OciArtifactContext.Create(BuiltInConfiguration, Features, BicepTestConstants.EmptyEnvironmentSettings.ArtifactCacheDirectory.Unwrap());

        public static IArtifactReferenceFactory CreateArtifactReferenceFactory(IBicepConfiguration configuration)
        {
            var configurationManager = configuration.WithStaticConfiguration();
            var featureProviderFactory = new OverriddenFeatureProviderFactory(CreateFeatureProviderFactory(configurationManager, FileExplorer), FeatureOverrides);

            return new ArtifactReferenceFactory(
                CreateRegistries(),
                configurationManager,
                featureProviderFactory,
                new RemoteArtifactContextFactory(configurationManager, featureProviderFactory, BicepTestConstants.EmptyEnvironmentSettings),
                new LocalPathResolver(FileExplorer, configurationManager, featureProviderFactory));
        }

        public static readonly INamespaceProvider NamespaceProvider = new NamespaceProvider(ResourceTypeProviderFactory);

        public static readonly IServiceProvider EmptyServiceProvider = new Mock<IServiceProvider>(MockBehavior.Loose).Object;

        public static IRemoteArtifactRegistry[] CreateRegistries()
        {
            var transportFactory = new ServiceBuilder()
                .WithContainerRegistryClientFactory(ClientFactory)
                .Build().Construct<IOciRegistryTransportFactory>();
            return [
                new OciArtifactRegistry(TestRegistryTrustPolicy, transportFactory, NullLogger<OciArtifactRegistry>.Instance),
                new TemplateSpecArtifactRegistry(TemplateSpecClientFactory),
            ];
        }

        public static CloudTrustPolicy CreateCloudTrustPolicy(string value) =>
            new(new BicepEnvironmentSettings(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.TrustedClouds, value)), FileExplorer));

        public static readonly NamespaceResolver DefaultNamespaceResolver = NamespaceResolver.Create([
            new("az", AzNamespaceType.Create("az", ResourceScope.ResourceGroup, AzResourceTypeProvider, BicepSourceFileKind.BicepFile), null),
            new("sys", SystemNamespaceType.Create("sys", Features, BicepSourceFileKind.BicepFile), null),
        ]);

        // By default turns off only problematic analyzers
        public static readonly LinterAnalyzer LinterAnalyzer = new(EmptyServiceProvider);

        public static IBicepConfiguration GetConfiguration(string contents)
            => BicepConfiguration.Bind(BicepConfiguration.BuiltInConfigurationElement.Merge(JsonElementFactory.CreateElement(contents)));

        public static IBicepConfiguration CreateMockConfiguration(Dictionary<string, object>? customConfigurationData = null, string? configFilePath = null)
        {
            var configurationData = new Dictionary<string, object>
            {
                ["cloud.currentProfile"] = "AzureCloud",
                ["cloud.profiles.AzureCloud.resourceManagerEndpoint"] = "https://example.invalid",
                ["cloud.profiles.AzureCloud.activeDirectoryAuthority"] = "https://example.invalid",
                ["cloud.credentialPrecedence"] = new[] { "AzureCLI", "AzurePowerShell" },
                ["moduleAliases"] = new Dictionary<string, object>(),
                ["moduleAliasesMock"] = new Dictionary<string, object>(),
                ["extensions"] = new Dictionary<string, object>(),
                ["implicitExtensions"] = new[] { "az" },
                ["analyzers"] = new Dictionary<string, object>(),
                ["experimentalFeaturesEnabled"] = new Dictionary<string, bool>(),
                ["formatting"] = new Dictionary<string, bool>(),
            };

            if (customConfigurationData is not null)
            {
                foreach (var (path, value) in customConfigurationData)
                {
                    configurationData[path] = value;
                }
            }

            var element = JsonElementFactory.CreateElement("{}");

            foreach (var (path, value) in configurationData)
            {
                element = element.SetPropertyByPath(path, value);
            }

            IOUri? configFileIdentifier = configFilePath is not null ? new IOUri("file", "", configFilePath) : null;

            return BicepConfiguration.Bind(element, configFileIdentifier);
        }

        public static BicepConfigurationManager CreateFilesystemConfigurationManager()
        {
            var fileExplorer = new FileSystemFileExplorer(new OnDiskFileSystem());
            return CreateConfigurationManager(fileExplorer);
        }

        public static BicepConfigurationManager CreateConfigurationManager(IFileExplorer fileExplorer, CloudTrustPolicy? trustPolicy = null)
            => new(fileExplorer, trustPolicy ?? TestCloudTrustPolicy, new ExplicitConfigurationContext(), EmptyEnvironmentSettings);

        public static FeatureProviderFactory CreateFeatureProviderFactory(IBicepConfigurationManager configurationManager, IFileExplorer fileExplorer)
            => new(configurationManager);

        public static IFeatureProviderFactory CreateFeatureProviderFactory(FeatureProviderOverrides featureOverrides, IBicepConfigurationManager? configurationManager = null)
            => new OverriddenFeatureProviderFactory(CreateFeatureProviderFactory(configurationManager ?? CreateFilesystemConfigurationManager(), FileExplorer), featureOverrides);

        public static BinaryData GetBicepExtensionManifest(UploadRegistryBlobResult layer, UploadRegistryBlobResult config) =>
            BinaryData.FromString($$"""
        {
            "schemaVersion": 2,
            "mediaType": "application/vnd.oci.image.manifest.v1+json",
            "artifactType": "{{BicepMediaTypes.BicepExtensionArtifactType}}",
            "config": {
            "mediaType": "{{BicepMediaTypes.BicepExtensionConfigV1}}",
            "digest": "{{config.Digest}}",
            "size": {{config.SizeInBytes}}
            },
            "layers": [
            {
                "mediaType": "{{BicepMediaTypes.BicepExtensionArtifactLayerV1TarGzip}}",
                "digest": "{{layer.Digest}}",
                "size": {{layer.SizeInBytes}}
            }
            ],
            "annotations": {
            "bicep.serialization.format": "v1",
            "org.opencontainers.image.created": "2023-05-04T16:40:05Z"
            }
        }
        """);

        public static BicepFile CreateDummyBicepFile(IBicepConfiguration? configuration = null, FeatureProviderOverrides? featureOverrides = null)
        {
            var configurationManager = (configuration ?? BicepConfiguration.BuiltIn).WithStaticConfiguration();
            var featureProviderFactory = new OverriddenFeatureProviderFactory(CreateFeatureProviderFactory(configurationManager, FileExplorer), featureOverrides ?? FeatureOverrides);

            return CreateDummyBicepFile(configurationManager, featureProviderFactory);
        }

        public static BicepFile CreateDummyBicepFile(IBicepConfigurationManager configurationManager, IFeatureProviderFactory? featureProviderFactory = null)
        {
            return new(
                DummyFileHandle.Default,
                [],
                SyntaxFactory.EmptyProgram,
                configurationManager,
                featureProviderFactory ?? FeatureProviderFactory,
                BicepTestConstants.AuxiliaryFileCache,
                ReferenceResolver,
                LocalPathResolver,
                EmptyDiagnosticLookup.Instance,
                EmptyDiagnosticLookup.Instance);
        }

        public readonly static string BuiltinAzExtensionVersion = AzNamespaceType.Settings.TemplateExtensionVersion;

        public const string MsGraphVersionV10 = "1.2.3";
        public const string MsGraphVersionBeta = "1.2.3-beta";

        public static string GetMsGraphIndexJson(string version)
        {
            var isBeta = version.EndsWithInsensitively("-beta");

            return
                $$"""
                  {
                    "resources": {},
                    "resourceFunctions": {},
                    "namespaceFunctions": [],
                    "settings": {
                      "name": "MicrosoftGraph{{(isBeta ? "Beta" : "V1.0")}}",
                      "version": "{{version}}",
                      "isSingleton": false
                    }
                  }
                  """;
        }
    }
}
