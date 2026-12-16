// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Formats.Tar;
using System.IO.Abstractions.TestingHelpers;
using System.IO.Compression;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Deployments.Core.Definitions;
using Azure.Deployments.Extensibility.Core.V2.Models;
using Bicep.Cli.Rpc;
using Bicep.Cli.UnitTests.Assertions;
using Bicep.Core.Artifacts.Codecs;
using Bicep.Core.Artifacts.Packages;
using Bicep.Core.Configuration;
using Bicep.Core.Json;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Baselines;
using Bicep.Core.UnitTests.Features;
using Bicep.Core.UnitTests.Mock;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.Abstraction;
using Bicep.Local.Deploy;
using Bicep.Local.Deploy.Azure;
using Bicep.Local.Deploy.Extensibility;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.WindowsAzure.ResourceStack.Common.Json;
using Moq;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;

namespace Bicep.Cli.IntegrationTests.Commands;

[TestClass]
public class LocalDeployCommandTests : TestBase
{
    private static ExtensionArtifactPackage GetMockLocalDeployPackage(BinaryData? tgzData = null)
    {
        tgzData ??= ExtensionResourceTypeHelper.GetHttpExtensionTypesTgz();

        var architecture = SupportedArchitectures.TryGetCurrent() ?? throw new InvalidOperationException("Failed to get current architecture");

        // this doesn't need to contain a real binary, because this test emulates the local binary connection
        ExtensionBinary binary = new(architecture, BinaryData.FromBytes([]));
        return new ExtensionArtifactPackage(tgzData, [binary]);
    }

    private static void RegisterExtensionMocks(
        IServiceCollection services,
        ILocalExtension? localExtension = null,
        IArmDeploymentProvider? armDeploymentProvider = null)
    {
        localExtension ??= StrictMock.Of<ILocalExtension>().Object;
        armDeploymentProvider ??= StrictMock.Of<IArmDeploymentProvider>().Object;

        var mockExtensionFactory = StrictMock.Of<ILocalExtensionFactory>();
        mockExtensionFactory.Setup(x => x.Start(It.IsAny<IOUri>(), It.IsAny<CancellationToken>())).ReturnsAsync(localExtension);

        services
            .AddSingleton(mockExtensionFactory.Object)
            .AddSingleton(armDeploymentProvider);
    }

    private ILocalExtension GetExtensionMock()
    {
        var extensionMock = StrictMock.Of<ILocalExtension>();
        extensionMock.Setup(x => x.CreateOrUpdate(It.IsAny<ResourceSpecification>(), It.IsAny<CancellationToken>()))
            .Returns<ResourceSpecification, CancellationToken>((req, _) =>
            {
                var outputProperties = req.Properties["uri"]?.ToString() switch
                {
                    "https://api.weather.gov/points/47.6363726,-122.1357068" => new JsonObject
                    {
                        ["body"] = """
                        {
                          "properties": {
                            "gridId": "SEW",
                            "gridX": 131,
                            "gridY": 68
                          }
                        }
                        """
                    },
                    "https://api.weather.gov/gridpoints/SEW/131,68/forecast" => new JsonObject
                    {
                        ["body"] = """
                        {
                          "properties": {
                            "periods": [
                              {
                                "name": "Tonight",
                                "temperature": 47
                              },
                              {
                                "name": "Wednesday",
                                "temperature": 64
                              },
                              {
                                "name": "Wednesday Night",
                                "temperature": 46
                              }
                            ]
                          }
                        }
                        """
                    },
                    _ => throw new InvalidOperationException("Unexpected URI"),
                };

                return Task.FromResult(new LocalExtensionOperationResponse(new Resource(req.Type, req.ApiVersion, req.Properties, (outputProperties as JsonObject)!, "Succeeded"), null));
            });

        return extensionMock.Object;
    }

    private ILocalExtension GetFailingExtensionMock()
    {
        var extensionMock = StrictMock.Of<ILocalExtension>();
        extensionMock.Setup(x => x.CreateOrUpdate(It.IsAny<ResourceSpecification>(), It.IsAny<CancellationToken>()))
            .Returns<ResourceSpecification, CancellationToken>((req, _) =>
            {
                return Task.FromResult(new LocalExtensionOperationResponse(null, new(new(
                    "MyErrorCode",
                    "Dummy error message",
                    null,
                    [
                        new("NestedCode1", "Nested message 1", null),
                        new("NestedCode2", "Nested message 2", null),
                    ]))));
            });

        return extensionMock.Object;
    }

    [TestMethod]
    public async Task Local_deploy_should_not_fall_back_to_v1_when_v2_startup_fails()
    {
        var directory = Directory.CreateDirectory(FileHelper.GetUniqueTestOutputPath(TestContext)).FullName;
        var package = GetMockLocalDeployPackage();
        var architecture = package.Binaries.Single().Architecture.Name;
        using (var file = File.Create(Path.Combine(directory, "extension.tgz")))
        using (var gzip = new GZipStream(file, CompressionMode.Compress))
        using (var archive = new TarWriter(gzip))
        {
            archive.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "types.tgz") { DataStream = package.Types.ToStream() });
            archive.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{architecture}.bin") { DataStream = BinaryData.FromString("V1 fixture").ToStream() });
            archive.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{architecture}.v2.bin") { DataStream = BinaryData.FromString("Invalid V2 executable").ToStream() });
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "bicepconfig.json"), """{"experimentalFeaturesEnabled":{"localDeploy":true}}""");
        await File.WriteAllTextAsync(Path.Combine(directory, "main.bicep"), "targetScope = 'local'\nextension './extension.tgz'\n");
        var paramsPath = Path.Combine(directory, "main.bicepparam");
        await File.WriteAllTextAsync(paramsPath, "using './main.bicep'\n");
        var factory = StrictMock.Of<ILocalExtensionFactory>();

        var result = await Bicep(
            new InvocationSettings(FeatureOverrides: new(CacheRootDirectory: FileHelper.GetCacheRootDirectory(TestContext))),
            services => services.AddSingleton(factory.Object),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", paramsPath, "--format", "json"]);

        result.Should().Fail();
        using var output = JsonDocument.Parse(result.Stdout);
        output.RootElement.GetProperty("error").GetString().Should().Contain("Failed to start V2 extension");
        factory.Verify(x => x.Start(It.IsAny<IOUri>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Local_deploy_should_run_a_v2_extension_over_mutual_tls_including_a_long_running_operation()
    {
        const string fixtureName = "Bicep.Local.Deploy.TestExtension";
        var directory = Directory.CreateDirectory(FileHelper.GetUniqueTestOutputPath(TestContext)).FullName;
        var package = GetMockLocalDeployPackage() with { BinaryLayerVersion = ExtensionBinaryLayerVersion.V2 };
        var architecture = package.Binaries.Single().Architecture;
        var fixture = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? $"{fixtureName}.exe" : fixtureName);
        var fixtureBytes = await File.ReadAllBytesAsync(fixture);
        var archive = await LocalExtensionArtifactCodec.Encode(package with { Binaries = [new(architecture, BinaryData.FromBytes(fixtureBytes))] });
        await File.WriteAllBytesAsync(Path.Combine(directory, "extension.tgz"), archive.ToArray());
        await File.WriteAllTextAsync(Path.Combine(directory, "bicepconfig.json"), """{"experimentalFeaturesEnabled":{"localDeploy":true}}""");
        var mainPath = Path.Combine(directory, "main.bicep");
        await File.WriteAllTextAsync(mainPath, """
            targetScope = 'local'
            extension './extension.tgz'
            resource request 'request@v1' = {
              uri: 'https://example.invalid'
              format: 'raw'
            }
            output body string = request.body
            """);
        var paramsPath = Path.Combine(directory, "main.bicepparam");
        await File.WriteAllTextAsync(paramsPath, "using './main.bicep'\n");
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var settings = new InvocationSettings(FeatureOverrides: new(CacheRootDirectory: cacheRoot));
        var build = await Bicep(settings, "build", mainPath);
        build.Should().Succeed();

        // The archive carries only the fixture's app host, so place its framework-dependent files beside the cached executable.
        var typesPath = Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "types.tgz", SearchOption.AllDirectories).Single();
        var cacheDirectory = Path.GetDirectoryName(typesPath) ?? throw new InvalidOperationException("Missing cache directory.");
        foreach (var file in new[] { $"{fixtureName}.dll", $"{fixtureName}.runtimeconfig.json", $"{fixtureName}.deps.json" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(cacheDirectory, file));
        }

        await File.WriteAllTextAsync(Path.Combine(cacheDirectory, "mode"), "extension");

        var result = await Bicep(settings, "local-deploy", paramsPath, "--format", "json");

        var errors = Path.Combine(cacheDirectory, "errors");
        File.Exists(errors).Should().BeFalse("the fixture reported: {0}", File.Exists(errors) ? await File.ReadAllTextAsync(errors) : "");
        result.Should().Succeed("output: {0}", result.Stdout);
        using var output = JsonDocument.Parse(result.Stdout);
        output.RootElement.GetProperty("outputs").GetProperty("body").GetString().Should().Be("fixture body");
        var requests = await File.ReadAllLinesAsync(Path.Combine(cacheDirectory, "requests"));
        requests.Should().Contain(line => line.StartsWith("POST /1.2.3/resource/createOrUpdate x-ms-client-request-id=True", StringComparison.Ordinal));
        requests.Count(line => line.StartsWith("POST /1.2.3/longRunningOperation/get", StringComparison.Ordinal)).Should().BeGreaterThanOrEqualTo(2);
        var processIdText = await File.ReadAllTextAsync(Path.Combine(cacheDirectory, "pid"));
        var processId = int.Parse(processIdText, System.Globalization.CultureInfo.InvariantCulture);
        IsRunning(processId).Should().BeFalse("the CLI stops the extension when the deployment ends");
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Local_deploy_should_not_launch_a_cached_v2_binary_for_another_platform(bool usesExtension)
    {
        var directory = Directory.CreateDirectory(FileHelper.GetUniqueTestOutputPath(TestContext)).FullName;
        var package = GetMockLocalDeployPackage() with { BinaryLayerVersion = ExtensionBinaryLayerVersion.V2 };
        var current = package.Binaries.Single().Architecture;
        var other = SupportedArchitectures.All.First(architecture => architecture.Name != current.Name);
        var binary = BinaryData.FromString("other platform");
        var archive = await LocalExtensionArtifactCodec.Encode(package with { Binaries = [new(other, binary)] });
        await File.WriteAllBytesAsync(Path.Combine(directory, "extension.tgz"), archive.ToArray());
        await File.WriteAllTextAsync(Path.Combine(directory, "bicepconfig.json"), """{"experimentalFeaturesEnabled":{"localDeploy":true}}""");
        var mainPath = Path.Combine(directory, "main.bicep");
        var source = """
            targetScope = 'local'
            extension './extension.tgz'
            output result string = 'compiled with cached types'
            """;
        if (usesExtension)
        {
            source += "\n" + """
                resource request 'request@v1' = {
                  uri: 'https://example.invalid'
                  format: 'raw'
                }
                output body string = request.body
                """;
        }

        await File.WriteAllTextAsync(mainPath, source);
        var paramsPath = Path.Combine(directory, "main.bicepparam");
        await File.WriteAllTextAsync(paramsPath, "using './main.bicep'\n");
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);
        var settings = new InvocationSettings(FeatureOverrides: new(CacheRootDirectory: cacheRoot));
        var build = await Bicep(settings, "build", mainPath);
        build.Should().Succeed();

        var typesPath = Directory.EnumerateFiles(cacheRoot.Uri.GetFilePath(), "types.tgz", SearchOption.AllDirectories).Single();
        var cacheDirectory = Path.GetDirectoryName(typesPath) ?? throw new InvalidOperationException("Missing cache directory.");
        // A CLI running on the other platform extracted its executable into this shared cache.
        await File.WriteAllBytesAsync(Path.Combine(cacheDirectory, $"extension.v2.{other.Name}.bin"), binary.ToArray());

        var result = await Bicep(settings, "local-deploy", paramsPath, "--format", "json");

        if (usesExtension)
        {
            result.Should().Fail();
            result.Stdout.Should().Contain($"does not support architecture {current.Name}");
            using var json = JsonDocument.Parse(result.Stdout);
            json.RootElement.GetProperty("error").GetString().Should().Be(
                $"UnsupportedExtensionPlatform: The extension \"./extension.tgz\" does not support architecture {current.Name}.");
        }
        else
        {
            result.Should().Succeed("the binary for another platform must not be launched; output: {0}", result.Stdout);
            result.Stdout.Should().Contain("compiled with cached types");
        }
    }

    [TestMethod]
    [DataRow("v2-current")]
    [DataRow("v2-other")]
    [DataRow("v1")]
    public async Task Local_deploy_with_conflicting_extension_artifacts_should_report_duplicate_identity_before_launch(string second)
    {
        var directory = Directory.CreateDirectory(FileHelper.GetUniqueTestOutputPath(TestContext)).FullName;
        var package = GetMockLocalDeployPackage() with { BinaryLayerVersion = ExtensionBinaryLayerVersion.V2 };
        var architecture = package.Binaries.Single().Architecture;
        foreach (var name in new[] { "first", "second" })
        {
            var binaryArchitecture = name == "second" && second == "v2-other"
                ? SupportedArchitectures.All.First(other => other.Name != architecture.Name)
                : architecture;
            var layerVersion = name == "second" && second == "v1" ? ExtensionBinaryLayerVersion.V1 : ExtensionBinaryLayerVersion.V2;
            var archive = await LocalExtensionArtifactCodec.Encode(package with { BinaryLayerVersion = layerVersion, Binaries = [new(binaryArchitecture, BinaryData.FromString(name))] });
            await File.WriteAllBytesAsync(Path.Combine(directory, $"{name}.tgz"), archive.ToArray());
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "bicepconfig.json"), """{"experimentalFeaturesEnabled":{"localDeploy":true}}""");
        await File.WriteAllTextAsync(Path.Combine(directory, "main.bicep"), """
            targetScope = 'local'

            extension './first.tgz' as first
            extension './second.tgz' as second
            """);
        var paramsPath = Path.Combine(directory, "main.bicepparam");
        await File.WriteAllTextAsync(paramsPath, "using './main.bicep'\n");
        var cacheRoot = FileHelper.GetCacheRootDirectory(TestContext);

        var result = await Bicep(
            new InvocationSettings(FeatureOverrides: new(CacheRootDirectory: cacheRoot)),
            services => services.AddSingleton(StrictMock.Of<ILocalExtensionFactory>().Object),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", paramsPath, "--format", "json"]);

        result.Should().Fail();
        using var output = JsonDocument.Parse(result.Stdout);
        output.RootElement.GetProperty("error").GetString().Should().Contain("Conflicting local extension artifacts for 'http@1.2.3'");
    }

    [TestMethod]
    public async Task Local_deploy_should_succeed()
    {
        var paramFile = new EmbeddedFile(typeof(LocalDeployCommandTests).Assembly, "Files/LocalDeployCommandTests/weather/main.bicepparam");
        var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, paramFile);

        var services = await ExtensionTestHelper.GetServiceBuilderWithPublishedExtension(GetMockLocalDeployPackage(), new(LocalDeployEnabled: true));
        var clientFactory = services.Build().Construct<IContainerRegistryClientFactory>();

        var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();

        var result = await Bicep(
            new InvocationSettings(ClientFactory: clientFactory, FeatureOverrides: new(CacheRootDirectory: cacheDirectory)),
            services => RegisterExtensionMocks(services, GetExtensionMock()),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", baselineFolder.EntryFile.OutputFilePath]);

        result.Should().NotHaveStderr().And.Succeed();

        result.WithoutAnsi().WithoutDurations().Stdout.Should().BeEquivalentToIgnoringNewlines("""
        ╭───────────────┬──────────┬───────────╮
        │ Resource      │ Duration │ Status    │
        ├───────────────┼──────────┼───────────┤
        │ gridpointsReq │          │ Succeeded │
        │ forecastReq   │          │ Succeeded │
        ╰───────────────┴──────────┴───────────╯
        ╭────────────────┬────────────────────────────────╮
        │ Output         │ Value                          │
        ├────────────────┼────────────────────────────────┤
        │ forecast       │ [                              │
        │                │   {                            │
        │                │     "name": "Tonight",         │
        │                │     "temperature": 47          │
        │                │   },                           │
        │                │   {                            │
        │                │     "name": "Wednesday",       │
        │                │     "temperature": 64          │
        │                │   },                           │
        │                │   {                            │
        │                │     "name": "Wednesday Night", │
        │                │     "temperature": 46          │
        │                │   }                            │
        │                │ ]                              │
        │ forecastString │ Forecast: Name                 │
        ╰────────────────┴────────────────────────────────╯

        """);
    }

    [TestMethod]
    public async Task Local_deploy_should_report_failures()
    {
        var paramFile = new EmbeddedFile(typeof(LocalDeployCommandTests).Assembly, "Files/LocalDeployCommandTests/weather/main.bicepparam");
        var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, paramFile);

        var services = await ExtensionTestHelper.GetServiceBuilderWithPublishedExtension(GetMockLocalDeployPackage(), new(LocalDeployEnabled: true));
        var clientFactory = services.Build().Construct<IContainerRegistryClientFactory>();

        var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();

        var result = await Bicep(
            new InvocationSettings(ClientFactory: clientFactory, FeatureOverrides: new(CacheRootDirectory: cacheDirectory)),
            services => RegisterExtensionMocks(services, GetFailingExtensionMock()),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", baselineFolder.EntryFile.OutputFilePath]);

        result.Should().NotHaveStderr().And.Fail();

        result.WithoutAnsi().WithoutDurations().Stdout.Should().BeEquivalentToIgnoringNewlines("""
        ╭───────────────┬──────────┬───────────────────────────────────╮
        │ Resource      │ Duration │ Status                            │
        ├───────────────┼──────────┼───────────────────────────────────┤
        │ gridpointsReq │          │ MyErrorCode: Dummy error message  │
        │               │          │   - NestedCode1: Nested message 1 │
        │               │          │   - NestedCode2: Nested message 2 │
        ╰───────────────┴──────────┴───────────────────────────────────╯

        """);
    }

    [TestMethod]
    public async Task Local_deploy_should_succeed_with_json_output()
    {
        var paramFile = new EmbeddedFile(typeof(LocalDeployCommandTests).Assembly, "Files/LocalDeployCommandTests/weather/main.bicepparam");
        var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, paramFile);

        var services = await ExtensionTestHelper.GetServiceBuilderWithPublishedExtension(GetMockLocalDeployPackage(), new(LocalDeployEnabled: true));
        var clientFactory = services.Build().Construct<IContainerRegistryClientFactory>();

        var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();

        var result = await Bicep(
            new InvocationSettings(ClientFactory: clientFactory, FeatureOverrides: new(CacheRootDirectory: cacheDirectory)),
            services => RegisterExtensionMocks(services, GetExtensionMock()),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", baselineFolder.EntryFile.OutputFilePath, "--format", "json"]);

        result.Should().NotHaveStderr().And.Succeed();

        result.Stdout.Should().DeepEqualJson("""
        {
          "outputs": {
            "forecast": [
              {
                "name": "Tonight",
                "temperature": 47
              },
              {
                "name": "Wednesday",
                "temperature": 64
              },
              {
                "name": "Wednesday Night",
                "temperature": 46
              }
            ],
            "forecastString": "Forecast: Name"
          }
        }
        """);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Local_deploy_with_azure_should_succeed(bool async)
    {
        var paramFile = new EmbeddedFile(typeof(LocalDeployCommandTests).Assembly, "Files/LocalDeployCommandTests/azure/main.bicepparam");
        var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, paramFile);

        var extensionMock = StrictMock.Of<ILocalExtension>();
        extensionMock.Setup(x => x.CreateOrUpdate(It.IsAny<ResourceSpecification>(), It.IsAny<CancellationToken>()))
            .Returns<ResourceSpecification, CancellationToken>((req, _) =>
            {
                var outputProperties = req.Properties["uri"]?.ToString() switch
                {
                    "https://api.weather.gov/points/47.6363726,-122.1357068" => new JsonObject
                    {
                        ["body"] = """
                        {
                          "properties": {
                            "gridId": "SEW",
                            "gridX": 131,
                            "gridY": 68
                          }
                        }
                        """
                    },
                    _ => throw new InvalidOperationException("Unexpected URI"),
                };

                return Task.FromResult(new LocalExtensionOperationResponse(new Resource(req.Type, req.ApiVersion, req.Properties, (outputProperties as JsonObject)!, "Succeeded"), null));
            });

        var deploymentProviderMock = StrictMock.Of<IArmDeploymentProvider>();

        deploymentProviderMock.Setup(x => x.StartDeployment(It.IsAny<IBicepConfiguration>(), It.IsAny<DeploymentLocator>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<IBicepConfiguration, DeploymentLocator, string, string, CancellationToken>((config, locator, templateString, parametersString, _) => Task.CompletedTask);

        var attempts = 0;
        deploymentProviderMock.Setup(x => x.CheckDeployment(It.IsAny<IBicepConfiguration>(), It.IsAny<DeploymentLocator>(), It.IsAny<CancellationToken>()))
            .Returns<IBicepConfiguration, DeploymentLocator, CancellationToken>(async (config, locator, _) =>
            {
                await Task.CompletedTask;
                var isInitialAttempt = Interlocked.Increment(ref attempts) == 1;
                var provisioningState = (isInitialAttempt && async) ? ProvisioningState.Running : ProvisioningState.Succeeded;

                return new(
                    new()
                    {
                        Properties = new()
                        {
                            ProvisioningState = provisioningState,
                            Outputs = new()
                            {
                                ["gridId"] = new()
                                {
                                    Value = "SEW",
                                }
                            }
                        },
                    },
                    [], []);
            });

        var services = await ExtensionTestHelper.GetServiceBuilderWithPublishedExtension(GetMockLocalDeployPackage(), new(LocalDeployEnabled: true));
        var clientFactory = services.Build().Construct<IContainerRegistryClientFactory>();

        var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();

        var result = await Bicep(
            new InvocationSettings(ClientFactory: clientFactory, FeatureOverrides: new(CacheRootDirectory: cacheDirectory)),
            services => RegisterExtensionMocks(services, extensionMock.Object, deploymentProviderMock.Object),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", baselineFolder.EntryFile.OutputFilePath]);

        result.Should().NotHaveStderr().And.Succeed();

        result.WithoutAnsi().WithoutDurations().Stdout.Should().BeEquivalentToIgnoringNewlines("""
        ╭───────────────┬──────────┬───────────╮
        │ Resource      │ Duration │ Status    │
        ├───────────────┼──────────┼───────────┤
        │ gridpointsReq │          │ Succeeded │
        │ gridCoords    │          │ Succeeded │
        ╰───────────────┴──────────┴───────────╯
        ╭────────┬───────╮
        │ Output │ Value │
        ├────────┼───────┤
        │ gridId │ SEW   │
        ╰────────┴───────╯

        """);
    }

    [TestMethod]
    public async Task Local_deploy_should_report_nested_operations()
    {
        var paramFile = new EmbeddedFile(typeof(LocalDeployCommandTests).Assembly, "Files/LocalDeployCommandTests/weather/nested.bicepparam");
        var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, paramFile);

        var services = await ExtensionTestHelper.GetServiceBuilderWithPublishedExtension(GetMockLocalDeployPackage(), new(LocalDeployEnabled: true));
        var clientFactory = services.Build().Construct<IContainerRegistryClientFactory>();

        var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();

        var result = await Bicep(
            new InvocationSettings(ClientFactory: clientFactory, FeatureOverrides: new(CacheRootDirectory: cacheDirectory)),
            services => RegisterExtensionMocks(services, GetExtensionMock()),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", baselineFolder.EntryFile.OutputFilePath]);

        result.Should().NotHaveStderr().And.Succeed();

        result.WithoutAnsi().WithoutDurations().Stdout.Should().BeEquivalentToIgnoringNewlines("""
        ╭───────────────────────┬──────────┬───────────╮
        │ Resource              │ Duration │ Status    │
        ├───────────────────────┼──────────┼───────────┤
        │ main                  │          │ Succeeded │
        │ main -> gridpointsReq │          │ Succeeded │
        │ main -> forecastReq   │          │ Succeeded │
        ╰───────────────────────┴──────────┴───────────╯

        """);
    }

    [TestMethod]
    public async Task Local_deploy_should_report_nested_operation_failures()
    {
        var paramFile = new EmbeddedFile(typeof(LocalDeployCommandTests).Assembly, "Files/LocalDeployCommandTests/weather/nested.bicepparam");
        var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, paramFile);

        var services = await ExtensionTestHelper.GetServiceBuilderWithPublishedExtension(GetMockLocalDeployPackage(), new(LocalDeployEnabled: true));
        var clientFactory = services.Build().Construct<IContainerRegistryClientFactory>();

        var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();

        var result = await Bicep(
            new InvocationSettings(ClientFactory: clientFactory, FeatureOverrides: new(CacheRootDirectory: cacheDirectory)),
            services => RegisterExtensionMocks(services, GetFailingExtensionMock()),
            TestContext.CancellationTokenSource.Token,
            ["local-deploy", baselineFolder.EntryFile.OutputFilePath]);

        result.Should().NotHaveStderr().And.Fail();

        const string correlationIdPattern = @"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}";
        var stdout = result.WithoutAnsi().WithoutDurations().Stdout;
        stdout.Should().Contain("Correlation ID:");
        Regex.Matches(stdout, correlationIdPattern).Count.Should().Be(1);
        stdout = Regex.Replace(stdout, correlationIdPattern, "00000000-0000-0000-0000-000000000000");

        stdout.Should().BeEquivalentToIgnoringNewlines("""
        ╭───────────────────────┬──────────┬───────────────────────────────────────────╮
        │ Resource              │ Duration │ Status                                    │
        ├───────────────────────┼──────────┼───────────────────────────────────────────┤
        │ main                  │          │ DeploymentFailed: At least one resource   │
        │                       │          │ deployment operation failed. Please list  │
        │                       │          │ deployment operations for details. Please │
        │                       │          │ see                                       │
        │                       │          │ https://aka.ms/arm-deployment-operations  │
        │                       │          │ for usage details. Correlation ID:        │
        │                       │          │ 00000000-0000-0000-0000-000000000000      │
        │                       │          │   - NestedCode1: Nested message 1         │
        │ main -> gridpointsReq │          │ MyErrorCode: Dummy error message          │
        │                       │          │   - NestedCode1: Nested message 1         │
        │                       │          │   - NestedCode2: Nested message 2         │
        ╰───────────────────────┴──────────┴───────────────────────────────────────────╯

        """);
    }
}
