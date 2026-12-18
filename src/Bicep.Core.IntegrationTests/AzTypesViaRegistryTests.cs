// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure;
using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.RegistryClients.Oci.AzureSdk;
using Bicep.Core.UnitTests.Utils;
using Bicep.Testing;
using Bicep.Testing.Assertions.Json;
using Bicep.Testing.Mocks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using static Bicep.Core.UnitTests.Utils.RegistryHelper;

namespace Bicep.Core.IntegrationTests
{

    [TestClass]
    public class AzTypesViaRegistryTests
    {
        private static readonly string EmptyIndexJson = """
{
  "resources": {},
  "resourceFunctions": {},
  "namespaceFunctions": [],
  "settings": {
    "name": "AzureResourceManager",
    "version": "1.2.3",
    "isSingleton": true
  }
}
""";


        private static async Task<TestCompiler> CreateCompilerWithExtension(ArtifactRegistryAddress artifactRegistryAddress, BinaryData artifactPayload)
        {
            var clientFactory = RegistryHelper.CreateMockRegistryClient(artifactRegistryAddress.ClientDescriptor());
            var blobClient = clientFactory.CreateAnonymousBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, artifactRegistryAddress.RegistryUri, artifactRegistryAddress.RepositoryPath);

            var configResult = await blobClient.UploadBlobAsync(BinaryData.FromString("{}"));
            var blobResult = await blobClient.UploadBlobAsync(artifactPayload);
            var manifest = BicepTestConstants.GetBicepExtensionManifest(blobResult.Value, configResult.Value);
            await blobClient.SetManifestAsync(manifest, artifactRegistryAddress.ExtensionVersion);

            return TestCompiler.ForMockFileSystemCompilation()
                .ConfigureServices(services => services.AddContainerRegistryClientFactory(clientFactory));
        }

        [TestMethod]
        public async Task Bicep_module_artifact_specified_in_extension_declaration_syntax_yields_diagnostic()
        {
            // ARRANGE
            var testArtifact = new ArtifactRegistryAddress(LanguageConstants.BicepPublicMcrRegistry, "bicep/extensions/az", "0.2.661");
            var artifacts = new TestExternalArtifactManager();
            await artifacts.PublishRegistryModule(testArtifact.ToSpecificationString(':'), "", documentationUri: "mydocs.org/abc");
            var compiler = TestCompiler.ForInMemoryCompilation()
                .ConfigureServices(services => services.AddExternalArtifactManager(artifacts));

            // ACT
            var result = await compiler.Compile(@$"
            extension '{testArtifact.ToSpecificationString(':')}'
            ");

            // ASSERT
            result.Template.Should().BeNull();
            result.Should().HaveDiagnostics(
                new[] {
                ("BCP192", DiagnosticLevel.Error, """Unable to restore the artifact with reference "br:mcr.microsoft.com/bicep/extensions/az:0.2.661": The OCI artifact is not a valid Bicep artifact. Expected an extension, but the artifact is a module."""),
            });
        }

        [TestMethod]
        [DynamicData(nameof(ArtifactRegistryCorruptedPackageNegativeTestScenarios))]
        public async Task Bicep_compiler_handles_corrupted_extension_package_gracefully(
            BinaryData payload,
            string innerErrorMessage)
        {
            // ARRANGE
            var testArtifactAddress = new ArtifactRegistryAddress("biceptestdf.azurecr.io", "bicep/extensions/az", "0.0.0-corruptpng");

            var compiler = await CreateCompilerWithExtension(testArtifactAddress, payload);

            // ACT
            var result = await compiler.Compile(@$"
            extension '{testArtifactAddress.ToSpecificationString(':')}'
            ");

            // ASSERT
            result.Template.Should().BeNull();
            result.Should().HaveDiagnostics([
                ("BCP396", DiagnosticLevel.Error, """The referenced extension types artifact has been published with malformed content.""")
            ]);
        }

        public record ArtifactRegistryAddress(string RegistryAddress, string RepositoryPath, string ExtensionVersion)
        {
            public string ToSpecificationString(char delim) => $"br:{RegistryAddress}/{RepositoryPath}{delim}{ExtensionVersion}";

            public RepoDescriptor ClientDescriptor() => new(RegistryAddress, RepositoryPath, [ExtensionVersion]);

            public Uri RegistryUri => new($"https://{RegistryAddress}");
        }

        [TestMethod]
        [DynamicData(nameof(ArtifactRegistryAddressNegativeTestScenarios))]
        public async Task Repository_not_found_in_registry(
            ArtifactRegistryAddress artifactRegistryAddress,
            Exception exceptionToThrow,
            IEnumerable<(string, DiagnosticLevel, string)> expectedDiagnostics)
        {
            // ARRANGE
            // mock the blob client to throw the expected exception
            var mockBlobClient = StrictMock.Of<FakeRegistryBlobClient>();
            mockBlobClient.Setup(m => m.GetManifestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(exceptionToThrow);

            // mock the registry client to return the mock blob client
            var containerRegistryFactoryBuilder = new TestContainerRegistryClientFactoryBuilder();
            containerRegistryFactoryBuilder.WithRepository(
                new RepoDescriptor(
                    artifactRegistryAddress.RegistryAddress, artifactRegistryAddress.RepositoryPath, ["tag"]),
                mockBlobClient.Object);

            var compiler = TestCompiler.ForInMemoryCompilation()
                .ConfigureServices(services => services.AddContainerRegistryClientFactory(containerRegistryFactoryBuilder.Build()));

            // ACT
            var result = await compiler.Compile(@$"
            extension '{artifactRegistryAddress.ToSpecificationString(':')}'
            ");

            // ASSERT
            result.Template.Should().BeNull();
            result.Should().HaveDiagnostics(expectedDiagnostics);
        }

        public static IEnumerable<object[]> ArtifactRegistryAddressNegativeTestScenarios()
        {
            // constants
            const string placeholderExtensionVersion = "0.0.0-placeholder";

            // unresolvable host registry. For example if DNS is down or unresponsive
            const string unreachableRegistryAddress = "unknown.registry.azurecr.io";
            const string NoSuchHostMessage = $" (No such host is known. ({unreachableRegistryAddress}:443))";
            var AggregateExceptionMessage = $"Retry failed after 4 tries. Retry settings can be adjusted in ClientOptions.Retry or by configuring a custom retry policy in ClientOptions.RetryPolicy.{string.Concat(Enumerable.Repeat(NoSuchHostMessage, 4))}";
            var unreachable = new ArtifactRegistryAddress(unreachableRegistryAddress, "bicep/extensions/az", placeholderExtensionVersion);
            yield return new object[] {
                unreachable,
                new AggregateException(AggregateExceptionMessage),
                new (string, DiagnosticLevel, string)[]{
                    ("BCP192", DiagnosticLevel.Error, @$"Unable to restore the artifact with reference ""{unreachable.ToSpecificationString(':')}"": {AggregateExceptionMessage}")
                },
            };

            // manifest not found is thrown when the repository address is not registered and/or the version doesn't exist in the registry
            const string NotFoundMessage = "The artifact does not exist in the registry.";
            var withoutRepo = new ArtifactRegistryAddress(LanguageConstants.BicepPublicMcrRegistry, "unknown/path/az", placeholderExtensionVersion);
            yield return new object[] {
                withoutRepo,
                new RequestFailedException(404, NotFoundMessage),
                new (string, DiagnosticLevel, string)[]{
                    ("BCP192", DiagnosticLevel.Error, $@"Unable to restore the artifact with reference ""{withoutRepo.ToSpecificationString(':')}"": {NotFoundMessage}")
                },
            };
        }

        public static IEnumerable<object[]> ArtifactRegistryCorruptedPackageNegativeTestScenarios()
        {
            // Scenario: When OciTypeLoader.FromDisk() throws, the exception is exposed as a diagnostic
            // Some cases covered by this test are:
            // - Artifact layer payload is not a GZip compressed
            // - Artifact layer payload is a GZip compressedbut is not composed of Tar entries
            yield return new object[]
            {
                BinaryData.FromString("This is a NOT GZip compressed data"),
                "The archive entry was compressed using an unsupported compression method.",
            };

            // Scenario: Artifact layer payload is missing an "index.json"
            yield return new object[]
            {
                ExtensionResourceTypeHelper.GetTypesTgzBytesFromFiles(
                    ("unknown.json", "{}")),
                "The path: index.json was not found in artifact contents"
            };

            // Scenario: "index.json" is not valid JSON
            yield return new object[]
            {
                ExtensionResourceTypeHelper.GetTypesTgzBytesFromFiles(
                    ("index.json", """{"INVALID_JSON": 777""")),
                "'7' is an invalid end of a number. Expected a delimiter. Path: $.INVALID_JSON | LineNumber: 0 | BytePositionInLine: 20."
            };

            // Scenario: "index.json" with malformed or missing required data
            yield return new object[]
            {
                ExtensionResourceTypeHelper.GetTypesTgzBytesFromFiles(
                    ("index.json", """{ "UnexpectedMember": false}""")),
                "Value cannot be null. (Parameter 'source')"
            };
        }

        [TestMethod]
        public async Task External_Az_namespace_can_be_loaded_from_configuration()
        {
            var address = new ArtifactRegistryAddress(LanguageConstants.BicepPublicMcrRegistry, "bicep/extensions/az", BicepTestConstants.BuiltinAzExtensionVersion);
            var compiler = await CreateCompilerWithExtension(address, ExtensionResourceTypeHelper.GetTypesTgzBytesFromFiles(("index.json", EmptyIndexJson)));
            // Built-In Config contains the following entry:
            // {
            //   "implicitExtensions": ["az"]
            // }
            compiler.WithConfiguration(TestConfigurationBuilder.Create().WithExtensions($$"""
            {
                "az": "{{address.ToSpecificationString(':')}}"
            }
            """).Build());
            var result = await compiler.Compile(("main.bicep", @"
            extension az
            "));

            result.Template.Should().NotBeNull();
        }

        [TestMethod]
        public async Task BuiltIn_Az_namespace_can_be_loaded_from_configuration()
        {
            // Built-In Config contains the following entries:
            // {
            //   "extensions": {
            //     "az": "builtin:"
            //   },
            //   "implicitExtensions": ["az"]
            // }
            var result = await TestCompiler.ForInMemoryCompilation().Compile(("main.bicep", @"
            extension az
            "));

            result.Template.Should().NotBeNull();
        }

        [TestMethod]
        public async Task Az_namespace_can_be_loaded_dynamically_using_extension_configuration()
        {
            //ARRANGE
            var artifactRegistryAddress = new ArtifactRegistryAddress(
                "fake.azurecr.io",
                "fake/path/az",
                "1.0.0-fake");
            var compiler = await CreateCompilerWithExtension(
                artifactRegistryAddress,
                ExtensionResourceTypeHelper.GetTypesTgzBytesFromFiles(("index.json", EmptyIndexJson)));
            compiler.WithConfiguration(TestConfigurationBuilder.Create().WithExtensions($$"""
            {
                "az": "{{artifactRegistryAddress.ToSpecificationString(':')}}"
            }
            """).Build());
            //ACT
            var result = await compiler.Compile(("main.bicep", @"
            extension az
            "));
            //ASSERT
            result.Template.Should().NotBeNull();
            result.Template.Should().HaveValueAtPath("$.imports.az.version", AzNamespaceType.Settings.TemplateExtensionVersion);
        }
    }
}
