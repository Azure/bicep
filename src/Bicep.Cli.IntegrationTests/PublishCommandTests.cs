// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Reflection;
using System.Text.Json;
using Azure;
using Azure.Containers.ContainerRegistry;
using Bicep.Core.Configuration;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.TemplateSpecs;
using Bicep.Core.Samples;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.RegistryClients.Oci.AzureSdk;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using static Bicep.Core.UnitTests.Utils.RegistryHelper;
using DataSet = Bicep.Core.Samples.DataSet;

namespace Bicep.Cli.IntegrationTests
{
    [TestClass]
    public class PublishCommandTests : TestBase
    {
        [TestMethod]
        public async Task Publish_ZeroFiles_ShouldFail_WithExpectedErrorMessage()
        {
            var (output, error, result) = await Bicep("publish");

            using (new AssertionScope())
            {
                result.Should().Be(1);
                output.Should().BeEmpty();

                error.Should().NotBeEmpty();
                error.Should().Contain($"The input file path was not specified");
            }
        }

        [TestMethod]
        public async Task Publish_MissingTarget_ShouldProduceExpectedError()
        {
            var (output, error, result) = await Bicep("publish", "WrongFile.bicep");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().Contain("The target module was not specified.");
        }

        [TestMethod]
        public async Task Publish_InvalidTarget_ShouldProduceExpectedError()
        {
            var (output, error, result) = await Bicep("publish", "WrongFile.bicep", "--target", "fake:");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().Contain("The specified module reference scheme \"fake\" is not recognized.");
        }

        [TestMethod]
        public async Task Publish_InvalidInputFile_ShouldProduceExpectedError()
        {
            var settings = new InvocationSettings(new(RegistryEnabled: true), BicepTestConstants.ClientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var (output, error, result) = await Bicep(settings, "publish", "WrongFile.bicep", "--target", "br:example.azurecr.io/hello/there:v1");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().MatchRegex(@"An error occurred reading file\. Could not find file '.+WrongFile.bicep'\.");
        }

        [TestMethod]
        [DataRow("./test.bicep")]
        [DataRow("file:test.bicep")]
        public async Task Publish_LocalTarget_ShouldProduceExpectedError(string target)
        {
            var settings = new InvocationSettings(new(ArtifactAliasesAndRedirectsEnabled: true));
            var (output, error, result) = await Bicep(settings, "publish", "WrongFile.bicep", "--target", target);

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().Contain($"The specified module target \"{target}\" is not supported.");
        }

        [TestMethod]
        public async Task Publish_OciTarget_ShouldPublishToTheRegistry()
        {
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", "output myOutput string = 'hello!'");

            var clientFactory = CreateMockRegistryClient(new RepoDescriptor("example.com", "modules/hello", ["v1"]));
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, new Uri("https://example.com"), "modules/hello");

            var settings = new InvocationSettings(new(RegistryEnabled: true, ArtifactAliasesAndRedirectsEnabled: true), clientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", "oci:example.com/modules/hello:v1");

            result.Should().Be(0);
            output.Should().BeEmpty();
            AssertNoErrors(error);
            testClient.ManifestTags.Should().ContainKey("v1");
        }

        [TestMethod]
        public async Task Publish_DependencyRedirectedWithRuleOff_ShouldFailWithoutPublishing()
        {
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", """
                module dep 'oci:example.com/modules/dep:v1' = { name: 'dep' }
                output myOutput string = 'hello!'
                """);
            var directory = Path.GetDirectoryName(bicepPath);
            FileHelper.SaveResultFile(TestContext, "bicepconfig.json", """
                {
                  "artifacts": { "redirects": { "oci:example.com/modules/dep:{tag}": "./local/dep.bicep" } },
                  "analyzers": { "core": { "rules": { "artifact-redirect": { "level": "off" } } } }
                }
                """, directory);
            FileHelper.SaveResultFile(TestContext, "dep.bicep", "output local string = 'local'", Path.Combine(directory!, "local"));

            var clientFactory = CreateMockRegistryClient(new RepoDescriptor("example.com", "modules/hello", ["v1"]));
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, new Uri("https://example.com"), "modules/hello");

            var settings = new InvocationSettings(new(RegistryEnabled: true, ArtifactAliasesAndRedirectsEnabled: true), clientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", "br:example.com/modules/hello:v1");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().Contain("because \"artifacts.redirects\" replaced 1 reference(s) with local files:");
            error.Should().Contain("Remove the redirects, or use \"--config\" to publish with a configuration that doesn't declare any.");
            error.Should().Contain("\"oci:example.com/modules/dep:v1\" -> ");
            error.Should().Contain("(\"oci:example.com/modules/dep:{tag}\" in ");
            testClient.ManifestTags.Should().BeEmpty();
        }

        [TestMethod]
        public async Task Publish_ConfigWithoutRedirects_ShouldPublishWithoutRedirectedContent()
        {
            // bicepconfig.json, which the editor discovers, adds a redirect to a shared base configuration; publishing with
            // the base configuration loads the real file.
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", "output notice string = loadTextContent('assets::notice.txt')");
            var directory = Path.GetDirectoryName(bicepPath)!;
            var basePath = FileHelper.SaveResultFile(TestContext, "bicepconfig.base.json", """
                { "artifacts": { "aliases": { "assets": { "type": "file", "path": "./assets" } } } }
                """, directory);
            FileHelper.SaveResultFile(TestContext, "bicepconfig.json", """
                {
                  "extends": "./bicepconfig.base.json",
                  "artifacts": { "redirects": { "assets::notice.txt": "./local/notice.txt" } }
                }
                """, directory);
            FileHelper.SaveResultFile(TestContext, "notice.txt", "published", Path.Combine(directory, "assets"));
            FileHelper.SaveResultFile(TestContext, "notice.txt", "local", Path.Combine(directory, "local"));

            var clientFactory = CreateMockRegistryClient(new RepoDescriptor("example.com", "modules/hello", ["v1"]));
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, new Uri("https://example.com"), "modules/hello");
            var settings = new InvocationSettings(new(RegistryEnabled: true, ArtifactAliasesAndRedirectsEnabled: true), clientFactory, BicepTestConstants.TemplateSpecClientFactory);

            var (_, redirectedError, redirectedResult) = await Bicep(settings, "publish", bicepPath, "--target", "br:example.com/modules/hello:v1");
            redirectedResult.Should().Be(1);
            redirectedError.Should().Contain("\"assets::notice.txt\" -> ");

            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", "br:example.com/modules/hello:v1", "--config", basePath);
            result.Should().Be(0);
            output.Should().BeEmpty();
            AssertNoErrors(error);
            testClient.ManifestTags.Should().ContainKey("v1");
        }

        private const string AliasedPublishTargetConfig = """
            {
              "moduleAliases": {
                "br": {
                  "plain": { "registry": "example.com", "modulePath": "modules" },
                  "mockedToo": { "registry": "example.com", "modulePath": "modules" }
                }
              },
              "moduleAliasesMock": {
                "br": {
                  "mocked": { "mapToFilePath": "./mocks" },
                  "mockedToo": { "mapToFilePath": "./mocks" }
                }
              }
            }
            """;

        [TestMethod]
        public async Task Publish_TargetWithAModuleAlias_ShouldPublishThroughTheAlias()
        {
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", "output myOutput string = 'hello!'");
            FileHelper.SaveResultFile(TestContext, "bicepconfig.json", AliasedPublishTargetConfig, Path.GetDirectoryName(bicepPath));

            var clientFactory = CreateMockRegistryClient(new RepoDescriptor("example.com", "modules/hello", ["v1"]));
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, new Uri("https://example.com"), "modules/hello");

            var settings = new InvocationSettings(new(RegistryEnabled: true), clientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", "br/plain:hello:v1");

            result.Should().Be(0);
            output.Should().BeEmpty();
            AssertNoErrors(error);
            testClient.ManifestTags.Should().ContainKey("v1");
        }

        [TestMethod]
        [DataRow("br/mocked:hello:v1")]
        [DataRow("br/mockedToo:hello:v1")]
        public async Task Publish_TargetWithAMockedModuleAlias_ShouldProduceExpectedError(string target)
        {
            // A moduleAliasesMock alias resolves to a local file, so it is not a valid publish target,
            // even when the same alias is also defined in moduleAliases.
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", "output myOutput string = 'hello!'");
            FileHelper.SaveResultFile(TestContext, "bicepconfig.json", AliasedPublishTargetConfig, Path.GetDirectoryName(bicepPath));

            var clientFactory = CreateMockRegistryClient(new RepoDescriptor("example.com", "modules/hello", ["v1"]));
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, new Uri("https://example.com"), "modules/hello");

            var settings = new InvocationSettings(new(RegistryEnabled: true), clientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", target);

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().Contain($"The specified module target \"{target}\" is not supported.");
            testClient.ManifestTags.Should().BeEmpty();
        }
        [TestMethod]
        public async Task Publish_OciDigestTarget_ShouldProduceExpectedError()
        {
            var settings = new InvocationSettings(new(RegistryEnabled: true), BicepTestConstants.ClientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var (output, error, result) = await Bicep(settings, "publish", "WrongFile.bicep", "--target", "br:example.com/test@sha256:80f63ced0b80b63874c808a321f472755a3c9e93987d1fa0a51e13c65e4a52b9");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().Contain("The specified module target \"br:example.com/test@sha256:80f63ced0b80b63874c808a321f472755a3c9e93987d1fa0a51e13c65e4a52b9\" is not supported.");
        }

        [TestMethod]
        public async Task Publish_WithMissingDocumentationUri_ShouldProduceExpectedError()
        {
            var settings = new InvocationSettings(new(RegistryEnabled: true), BicepTestConstants.ClientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", @"output myOutput string = 'hello!'");
            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", "br:example.azurecr.io/hello/there:v1", "--documentation-uri");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().MatchRegex(@"The --documentation-uri parameter expects an argument.");
        }

        [TestMethod]
        public async Task Publish_WithDocumentationUriSpecifiedMoreThanOnce_ShouldProduceExpectedError()
        {
            var settings = new InvocationSettings(new(RegistryEnabled: true), BicepTestConstants.ClientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", @"output myOutput string = 'hello!'");
            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", "br:example.azurecr.io/hello/there:v1", "--documentation-uri", "https://example.com", "--documentation-uri", "https://example.com");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().MatchRegex(@"The --documentation-uri parameter cannot be specified more than once.");
        }

        [TestMethod]
        public async Task Publish_WithInvalidDocumentUri_ShouldProduceExpectedError()
        {
            var settings = new InvocationSettings(new(RegistryEnabled: true), BicepTestConstants.ClientFactory, BicepTestConstants.TemplateSpecClientFactory);
            var bicepPath = FileHelper.SaveResultFile(TestContext, "input.bicep", @"output myOutput string = 'hello!'");
            var (output, error, result) = await Bicep(settings, "publish", bicepPath, "--target", "br:example.azurecr.io/hello/there:v1", "--documentation-uri", "invalid_uri");

            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().MatchRegex(@"The --documentation-uri should be a well formed uri string.");
        }

        [TestMethod]
        [DynamicData(nameof(GetValidDataSetsWithDocUriAndPublishSource), DynamicDataDisplayName = nameof(GetTestDisplayName))]
        public async Task Publish_AllValidDataSets_ShouldSucceed(string testName, DataSet dataSet, string documentationUri, bool publishSource)
        {
            TestContext.WriteLine(testName);

            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);

            var registryStr = "example.com";
            var registryUri = new Uri($"https://{registryStr}");
            var repository = $"test/{dataSet.Name}".ToLowerInvariant();

            var defaultExtensions = MockRegistry.CreateDefaultMockExtensions().ToArray();

            var clientFactory = dataSet.CreateMockRegistryClients(
            [
                new RepoDescriptor(registryStr, repository, ["tag"]),
                ..defaultExtensions.Select(ext => new RepoDescriptor(ext.Registry, ext.RepoPath, ext.Tags))
            ]);
            var templateSpecClientFactory = dataSet.CreateMockTemplateSpecClientFactory(TestContext);
            await dataSet.PublishModulesToRegistryAsync(clientFactory);

            var services = ServiceBuilder.Create(s => s.WithDisabledAnalyzersConfiguration()
                .AddSingleton(clientFactory)
                .AddSingleton(templateSpecClientFactory));

            foreach (var ext in defaultExtensions)
            {
                await RegistryHelper.PublishExtensionToRegistryAsync(services, ext.ExtensionRepoReference, ext.TypesTgzData);
            }

            var bicepFilePath = Path.Combine(outputDirectory, DataSet.TestFileMain);
            var compiledFilePath = Path.Combine(outputDirectory, DataSet.TestFileMainCompiled);

            // mock client factory caches the clients
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, registryUri, repository);

            var settings = new InvocationSettings(new(RegistryEnabled: true), clientFactory, templateSpecClientFactory);

            List<string> requiredArgs = new() { "publish", bicepFilePath, "--target", $"br:{registryStr}/{repository}:v1" };

            if (!string.IsNullOrWhiteSpace(documentationUri))
            {
                requiredArgs.AddRange(new List<string> { "--documentation-uri", documentationUri });
            }
            if (publishSource)
            {
                requiredArgs.Add("--with-source");
            }

            string[] args = [.. requiredArgs];

            var (output, error, result) = await Bicep(settings, args);
            AssertNoErrors(error);
            output.Should().BeEmpty();
            result.Should().Be(0);

            using var expectedCompiledStream = new FileStream(compiledFilePath, FileMode.Open, FileAccess.Read);
            var expectedCompiledPayload = BinaryData.FromStream(expectedCompiledStream);

            // verify the module was published
            testClient.Should().OnlyHaveModule("v1", expectedCompiledPayload);
            if (publishSource)
            {
                testClient.Should().HaveModuleWithSource("v1", expectedCompiledPayload);
            }
            else
            {
                testClient.Should().HaveModuleWithNoSource("v1", expectedCompiledPayload);
            }

            // Modify the source
            File.AppendAllText(bicepFilePath, "\noutput newoutput string = 'hello'");

            // publish the same content again without --force
            var (output2, error2, result2) = await Bicep(settings, args);
            error2.Should().MatchRegex($"The module \"br:{registryStr}/{repository}:v1\" already exists in registry\\. Use --force to overwrite the existing module\\.");
            output2.Should().BeEmpty();
            result2.Should().Be(1);

            testClient.Should().OnlyHaveModule("v1", expectedCompiledPayload);
            if (publishSource)
            {
                testClient.Should().HaveModuleWithSource("v1", expectedCompiledPayload);
            }
            else
            {
                testClient.Should().HaveModuleWithNoSource("v1", expectedCompiledPayload);
            }

            // publish the same content again with --force
            requiredArgs.Add("--force");
            var (output3, error3, result3) = await Bicep(settings, [.. requiredArgs]);
            AssertNoErrors(error3);
            output3.Should().BeEmpty();
            result3.Should().Be(0);

            // compile to get what the new expected main.json should be
            List<string> buildArgs = new() { "build", bicepFilePath, "--outfile", $"{compiledFilePath}.modified" };
            var (output4, error4, result4) = await Bicep(settings, [.. buildArgs]);
            AssertNoErrors(error4);
            output4.Should().BeEmpty();
            result4.Should().Be(0);
            using var expectedModifiedCompiledStream = new FileStream($"{compiledFilePath}.modified", FileMode.Open, FileAccess.Read);
            var expectedModifiedCompiledPayload = BinaryData.FromStream(expectedModifiedCompiledStream);

            // we should still only have 1 module
            testClient.Should().OnlyHaveReachableModule("v1", expectedModifiedCompiledPayload);
            if (publishSource)
            {
                testClient.Should().HaveModuleWithSource("v1", expectedModifiedCompiledPayload);
            }
            else
            {
                testClient.Should().HaveModuleWithNoSource("v1", expectedModifiedCompiledPayload);
            }
        }

        [TestMethod]
        [DynamicData(nameof(GetValidDataSets), DynamicDataDisplayNameDeclaringType = typeof(DataSet), DynamicDataDisplayName = nameof(DataSet.GetDisplayName))]
        public async Task Publish_ValidArmTemplateFile_AllValidDataSets_ShouldSucceed(DataSet dataSet)
        {
            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);

            var registryStr = "example.com";
            var registryUri = new Uri($"https://{registryStr}");
            var repository = $"test/{dataSet.Name}".ToLowerInvariant();

            var clientFactory = dataSet.CreateMockRegistryClients(new RepoDescriptor(registryStr, repository, ["tag"]));
            var templateSpecClientFactory = dataSet.CreateMockTemplateSpecClientFactory(TestContext);
            await dataSet.PublishModulesToRegistryAsync(clientFactory);
            var compiledFilePath = Path.Combine(outputDirectory, DataSet.TestFileMainCompiled);

            // mock client factory caches the clients
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, registryUri, repository);

            var settings = new InvocationSettings(new(RegistryEnabled: true), clientFactory, templateSpecClientFactory);

            var (output, error, result) = await Bicep(settings, "publish", compiledFilePath, "--target", $"br:{registryStr}/{repository}:v1");
            result.Should().Be(0);
            output.Should().BeEmpty();
            AssertNoErrors(error);

            using var expectedCompiledStream = new FileStream(compiledFilePath, FileMode.Open, FileAccess.Read);
            var expectedCompiledPayload = BinaryData.FromStream(expectedCompiledStream);

            // verify the module was published
            testClient.Should().OnlyHaveModule("v1", expectedCompiledPayload);

            // There are no Bicep sources, it's only an ARM template being published, so even if published with sources, there should be no sources
            testClient.Should().HaveModuleWithNoSource("v1", expectedCompiledPayload);

            // publish the same content again without --force
            var (output2, error2, result2) = await Bicep(settings, "publish", compiledFilePath, "--target", $"br:{registryStr}/{repository}:v1");
            result2.Should().Be(1);
            output2.Should().BeEmpty();
            error2.Should().MatchRegex($"The module \"br:{registryStr}/{repository}:v1\" already exists in registry\\. Use --force to overwrite the existing module\\.");

            // publish the same content again with --force
            var (output3, error3, result3) = await Bicep(settings, "publish", compiledFilePath, "--target", $"br:{registryStr}/{repository}:v1", "--force");
            result3.Should().Be(0);
            output3.Should().BeEmpty();
            AssertNoErrors(error3);

            // we should still only have 1 reachable module. (The old module will still exist because it has a timestamp and therefore a
            // different digest, but is not in the tags list. It could still be reached via digest until cleaned up.)
            testClient.Should().OnlyHaveReachableModule("v1", expectedCompiledPayload);

            // There are no Bicep sources, it's only an ARM template being published, so even if published with sources, there should be no sources
            testClient.Should().HaveModuleWithNoSource("v1", expectedCompiledPayload);
        }

        [TestMethod]
        public async Task Publish_ValidArmTemplateFile_WithSource_ShouldFail()
        {
            var dataSet = DataSets.AllDataSets.Where(ds => ds.IsValid).First();
            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);

            var registryStr = "example.com";
            var registryUri = new Uri($"https://{registryStr}");
            var repository = $"test/{dataSet.Name}".ToLowerInvariant();

            var clientFactory = dataSet.CreateMockRegistryClients(new RepoDescriptor(registryStr, repository, ["tag"]));
            var templateSpecClientFactory = dataSet.CreateMockTemplateSpecClientFactory(TestContext);
            await dataSet.PublishModulesToRegistryAsync(clientFactory);
            var compiledFilePath = Path.Combine(outputDirectory, DataSet.TestFileMainCompiled);

            // mock client factory caches the clients
            var testClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, registryUri, repository);

            var settings = new InvocationSettings(new(RegistryEnabled: true), clientFactory, templateSpecClientFactory);

            var args = new List<string> { "publish", compiledFilePath, "--target", $"br:{registryStr}/{repository}:v1", "--with-source" };
            var (output, error, result) = await Bicep(settings, [.. args]);
            result.Should().Be(1);
            output.Should().BeEmpty();
            error.Should().MatchRegex("Cannot publish with source when the target is an ARM template file.");
        }

        [TestMethod]
        public async Task Publish_RequestFailedException_ShouldFail()
        {
            var dataSet = DataSets.Empty;
            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);
            var compiledFilePath = Path.Combine(outputDirectory, DataSet.TestFileMainCompiled);

            var client = StrictMock.Of<ContainerRegistryContentClient>();
            client
                .Setup(m => m.UploadBlobAsync(It.IsAny<BinaryData>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RequestFailedException("Mock registry request failure."));
            client
                .Setup(m => m.GetManifestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RequestFailedException(404, "Module not found."));

            var clientFactory = StrictMock.Of<IContainerRegistryClientFactory>();
            clientFactory
                .Setup(m => m.CreateAnonymousBlobClient(It.IsAny<CloudConfiguration>(), new Uri("https://fake"), "fake"))
                .Returns(client.Object);
            clientFactory
                .Setup(m => m.CreateAuthenticatedBlobClient(It.IsAny<CloudConfiguration>(), new Uri("https://fake"), "fake"))
                .Returns(client.Object);

            var templateSpecClientFactory = StrictMock.Of<ITemplateSpecClientFactory>();

            var settings = new InvocationSettings(new(RegistryEnabled: true), clientFactory.Object, templateSpecClientFactory.Object);
            var (output, error, result) = await Bicep(settings, "publish", compiledFilePath, "--target", "br:fake/fake:v1");
            using (new AssertionScope())
            {
                error.Should().StartWith("Unable to publish module \"br:fake/fake:v1\": Mock registry request failure.");
                output.Should().BeEmpty();
                result.Should().Be(1);
            }
        }

        [TestMethod]
        public async Task Publish_AggregateExceptionWithInnerRequestFailedExceptions_ShouldFail()
        {
            var dataSet = DataSets.Empty;
            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);
            var compiledFilePath = Path.Combine(outputDirectory, DataSet.TestFileMainCompiled);

            var client = StrictMock.Of<ContainerRegistryContentClient>();
            client
                .Setup(m => m.UploadBlobAsync(It.IsAny<BinaryData>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new AggregateException(new RequestFailedException("Mock registry request failure 1."), new RequestFailedException("Mock registry request failure 2.")));
            client
                .Setup(m => m.GetManifestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RequestFailedException(404, "Module not found."));

            var clientFactory = StrictMock.Of<IContainerRegistryClientFactory>();
            clientFactory
                .Setup(m => m.CreateAnonymousBlobClient(It.IsAny<CloudConfiguration>(), new Uri("https://fake"), "fake"))
                .Returns(client.Object);
            clientFactory
                .Setup(m => m.CreateAuthenticatedBlobClient(It.IsAny<CloudConfiguration>(), new Uri("https://fake"), "fake"))
                .Returns(client.Object);

            var templateSpecClientFactory = StrictMock.Of<ITemplateSpecClientFactory>();

            var settings = new InvocationSettings(new(RegistryEnabled: true), clientFactory.Object, templateSpecClientFactory.Object);
            var (output, error, result) = await Bicep(settings, "publish", compiledFilePath, "--target", "br:fake/fake:v1");
            using (new AssertionScope())
            {
                error.Should().StartWith("Unable to publish module \"br:fake/fake:v1\": One or more errors occurred. (Mock registry request failure 1.) (Mock registry request failure 2.)");
                output.Should().BeEmpty();
                result.Should().Be(1);
            }
        }

        [TestMethod]
        [DynamicData(nameof(GetInvalidDataSets), DynamicDataDisplayNameDeclaringType = typeof(DataSet), DynamicDataDisplayName = nameof(DataSet.GetDisplayName))]
        public async Task Publish_InvalidFile_ShouldFail_WithExpectedErrorMessage(DataSet dataSet)
        {
            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);
            var bicepFilePath = Path.Combine(outputDirectory, DataSet.TestFileMain);

            // Restore external extensions before checking that invalid source cannot be published.
            var artifactManager = await CreateDefaultExternalArtifactManager();
            await dataSet.PublishAllDataSetArtifacts(artifactManager);
            var settings = new InvocationSettings(new(RegistryEnabled: true)).WithArtifactManager(artifactManager, TestContext);

            var diagnostics = await GetAllDiagnostics(bicepFilePath, settings.ClientFactory, settings.TemplateSpecClientFactory);

            var (output, error, result) = await Bicep(settings, "publish", bicepFilePath, "--target", $"br:example.com/fail/{dataSet.Name.ToLowerInvariant()}:v1");

            using (new AssertionScope())
            {
                result.Should().Be(1);
                output.Should().BeEmpty();
                error.Should().ContainAll(diagnostics);
            }
        }

        [TestMethod]
        [DataRow(
            null,
            "param description string",
            null,
            DisplayName = "manifest: neither description nor uri"
            )]
        [DataRow(
            "mydocs.org/abc",
            "metadata description = 'my description'",
            "my description",
            DisplayName = "manifest: description and uri"
            )]
        [DataRow(
            null,
            "metadata description = 'my description'",
            "my description",
            DisplayName = "manifest: just description"
            )]
        [DataRow(
            "mydocs.org/abc",
            "",
            null,
            DisplayName = "manifest: just uri"
            )]
        [DataRow(
            "mydocs.org/abc",
            "metadata description2 = 'my description'",
            null,
            DisplayName = "manifest: just uri 2"
            )]
        public async Task Publish_BicepModule_WithDescriptionAndDocUri_ShouldPlaceDescriptionInManifest(string? documentationUri, string bicepModuleContents, string? expectedDescription)
        {
            var moduleName = "module1";
            var registryStr = "example.com";
            var registryUri = new Uri($"https://{registryStr}");
            var repository = $"test/{moduleName}".ToLowerInvariant();

            var clientFactory = RegistryHelper.CreateMockRegistryClient(new RepoDescriptor(registryStr, repository, ["v1"]));
            var blobClient = (FakeRegistryBlobClient)clientFactory.CreateAuthenticatedBlobClient(BicepTestConstants.BuiltInConfiguration.Cloud, registryUri, repository);

            await RegistryHelper.PublishModuleToRegistryAsync(
                new ServiceBuilder(),
                clientFactory,
                BicepTestConstants.FileSystem,
                new($"br:example.com/test/{moduleName}:v1", bicepModuleContents, WithSource: false, documentationUri));

            var manifest = blobClient.Manifests.Single().Value.ToObjectFromJson<OciManifest>(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

            manifest.Should().NotBeNull();

            if (expectedDescription is null)
            {
                manifest!.Annotations.Keys.Should().NotContain("org.opencontainers.image.description");
            }
            else
            {
                manifest!.Annotations.Should().ContainKey("org.opencontainers.image.description");
                manifest.Annotations["org.opencontainers.image.description"].Should().Be(expectedDescription);
            }

            if (documentationUri is null)
            {
                manifest.Annotations.Keys.Should().NotContain("org.opencontainers.image.documentation");
            }
            else
            {
                manifest.Annotations.Should().ContainKey("org.opencontainers.image.documentation");
                manifest.Annotations["org.opencontainers.image.documentation"].Should().Be(documentationUri);
            }
        }

        private static IEnumerable<object[]> GetValidDataSets() => DataSets
            .AllDataSets
            .Where(ds => ds.IsValid == true)
            .ToDynamicTestData();

        private static IEnumerable<object[]> GetValidDataSetsWithDocUriAndPublishSource()
        {
            foreach (var ds in DataSets.AllDataSets.Where(ds => ds.IsValid))
            {
                yield return new object[] { $"{ds.Name}, without docUri, not publishing source", ds, "", false };
                yield return new object[] { $"{ds.Name}, with docUri, publishing source", ds, "https://example.com", true };
            }
        }

        public static string GetTestDisplayName(MethodInfo _, object[] objects)
        {
            return (string)objects[0];
        }

        private static IEnumerable<object[]> GetInvalidDataSets() => DataSets
            .AllDataSets
            .Where(ds => ds.IsValid == false)
            .ToDynamicTestData();
    }
}
