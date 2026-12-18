// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Cli.UnitTests;
using Bicep.Core;
using Bicep.Core.Artifacts.Catalog.Brm;
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Bicep.Core.FileSystem;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.TemplateSpecs;
using Bicep.Core.Samples;
using Bicep.Core.Text;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Features;
using Bicep.Core.UnitTests.Mock.Artifacts.Catalog.Brm;
using Bicep.Core.UnitTests.Utils;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Bicep.Testing;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Spectre.Console;
using TestEnvironment = Bicep.Core.UnitTests.Utils.TestEnvironment;

namespace Bicep.Cli.IntegrationTests
{
    public abstract class TestBase : Bicep.Core.UnitTests.TestBase
    {
        private IDirectoryHandle? cacheRoot;

        protected IDirectoryHandle DefaultCacheDirectory => this.cacheRoot ??= FileHelper.GetCacheRootDirectory(TestContext);

        private BicepCompiler CreateCompiler(IContainerRegistryClientFactory clientFactory, ITemplateSpecClientFactory templateSpecClientFactory, IBrmIndexHttpClient? moduleMetadataClient)
            => ServiceBuilder.Create(
                services =>
                {
                    services
                        .WithArtifactCache(DefaultCacheDirectory)
                        .AddSingleton(clientFactory)
                        .AddSingleton(templateSpecClientFactory);

                    IServiceCollectionExtensions.AddMockHttpClientIfNotNull(services, moduleMetadataClient);
                }
                ).GetCompiler();

        protected const string BuildSummaryFailedRegex = @"Build failed: (\d*) Warning\(s\), ([1-9][0-9]*) Error\(s\)";
        protected const string BuildSummarySucceededRegex = @"Build succeeded: (\d*) Warning\(s\), 0 Error\(s\)";

        protected static readonly MockRepository Repository = new(MockBehavior.Strict);

        protected record InvocationSettings
        {
            public static readonly InvocationSettings Default = new();

            public FeatureProviderOverrides? FeatureOverrides { get; init; }
            public IContainerRegistryClientFactory ClientFactory { get; init; }
            public ITemplateSpecClientFactory TemplateSpecClientFactory { get; init; }
            public IEnvironment? Environment { get; init; }
            public IBrmIndexHttpClient ModuleMetadataClient { get; init; }
            public RegistryConfiguration RegistryConfiguration { get; init; }

            public InvocationSettings(
                FeatureProviderOverrides? FeatureOverrides = null,
                IContainerRegistryClientFactory? ClientFactory = null,
                ITemplateSpecClientFactory? TemplateSpecClientFactory = null,
                IEnvironment? Environment = null,
                IBrmIndexHttpClient? ModuleMetadataClient = null,
                RegistryConfiguration? registryConfiguration = null)
            {
                this.FeatureOverrides = FeatureOverrides;
                this.ClientFactory = ClientFactory ?? Repository.Create<IContainerRegistryClientFactory>().Object;
                this.TemplateSpecClientFactory = TemplateSpecClientFactory ?? Repository.Create<ITemplateSpecClientFactory>().Object;
                this.Environment = Environment;
                this.RegistryConfiguration = registryConfiguration ?? BicepTestConstants.TestRegistryConfiguration;
                this.ModuleMetadataClient = ModuleMetadataClient ?? new MockBrmIndexHttpClient(new());
            }

            public InvocationSettings WithArtifactManager(TestExternalArtifactManager artifactManager, TestContext testContext) =>
                this with
                {
                    FeatureOverrides = (this.FeatureOverrides ?? new()) with { RegistryEnabled = true },
                    ClientFactory = artifactManager.ContainerRegistryClientFactory,
                    TemplateSpecClientFactory = artifactManager.TemplateSpecClientFactory
                };
        }

        protected Task<CliResult> Bicep(InvocationSettings settings, Action<IServiceCollection>? registerAction, CancellationToken cancellationToken, params string?[] args /*null args are ignored*/)
            => BicepInternal(settings, registerAction, null, cancellationToken, args);

        protected Task<CliResult> Bicep(params string[] args) => Bicep(InvocationSettings.Default, args);

        protected Task<CliResult> Bicep(Action<IServiceCollection> registerAction, params string[] args)
            => Bicep(InvocationSettings.Default, registerAction, CancellationToken.None, args);

        protected Task<CliResult> Bicep(Action<IServiceCollection> registerAction, CancellationToken cancellationToken, params string[] args)
            => Bicep(InvocationSettings.Default, registerAction, cancellationToken, args);

        protected Task<CliResult> Bicep(InvocationSettings settings, params string?[] args /*null args are ignored*/)
            => Bicep(settings, null, CancellationToken.None, args);

        protected Task<CliResult> Bicep(
            Func<TextWriter, TextWriter, IOContext> ioContextFactory, params string[] args)
            => BicepInternal(InvocationSettings.Default, null, ioContextFactory, CancellationToken.None, args);

        protected static void AssertNoErrors(string error)
        {
            foreach (var line in error.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
            {
                line.Should().NotContain(") : Error ");
            }
        }

        protected async Task<IEnumerable<string>> GetAllDiagnostics(string bicepFilePath, IContainerRegistryClientFactory clientFactory, ITemplateSpecClientFactory templateSpecClientFactory, IBrmIndexHttpClient? moduleMetadataClient = null)
        {
            var compilation = await CreateCompiler(clientFactory, templateSpecClientFactory, moduleMetadataClient).CreateCompilation(PathHelper.FilePathToFileUrl(bicepFilePath).ToIOUri());

            var output = new List<string>();
            foreach (var (bicepFile, diagnostics) in compilation.GetAllDiagnosticsByBicepFile())
            {
                foreach (var diagnostic in diagnostics)
                {
                    var (line, character) = TextCoordinateConverter.GetPosition(bicepFile.LineStarts, diagnostic.Span.Position);
                    var codeDescription = diagnostic.Uri == null ? string.Empty : $" [{diagnostic.Uri.AbsoluteUri}]";
                    output.Add($"{bicepFile.FileHandle.Uri}({line + 1},{character + 1}) : {diagnostic.Level} {diagnostic.Code}: {diagnostic.Message}{codeDescription}");
                }
            }

            return output;
        }

        protected static async Task<IEnumerable<string>> GetAllParamDiagnostics(ServiceBuilder serviceBuilder, string paramFilePath)
        {
            var compiler = serviceBuilder.Build().GetCompiler();

            var compilation = await compiler.CreateCompilation(PathHelper.FilePathToFileUrl(paramFilePath).ToIOUri());

            var semanticModel = compilation.GetEntrypointSemanticModel();

            var output = new List<string>();
            foreach (var diagnostic in semanticModel.GetAllDiagnostics())
            {
                var (line, character) = TextCoordinateConverter.GetPosition(semanticModel.SourceFile.LineStarts, diagnostic.Span.Position);
                var codeDescription = diagnostic.Uri == null ? string.Empty : $" [{diagnostic.Uri.AbsoluteUri}]";
                output.Add($"{paramFilePath}({line + 1},{character + 1}) : {diagnostic.Level} {diagnostic.Code}: {diagnostic.Message}{codeDescription}");
            }

            return output;
        }

        protected async Task<InvocationSettings> CreateDefaultSettingsWithDefaultMockRegistry()
            => CreateDefaultSettings().WithArtifactManager(await CreateDefaultExternalArtifactManager(), TestContext);

        protected InvocationSettings CreateDefaultSettings(Func<FeatureProviderOverrides, FeatureProviderOverrides>? featureOverrides = null) =>
            new()
            {
                FeatureOverrides = featureOverrides?.Invoke(CreateDefaultFeatureProviderOverrides()) ?? CreateDefaultFeatureProviderOverrides(),
                Environment = CreateDefaultEnvironment()
            };

        protected FeatureProviderOverrides CreateDefaultFeatureProviderOverrides() => new();

        protected async Task<TestExternalArtifactManager> CreateDefaultExternalArtifactManager()
        {
            DefaultCacheDirectory.EnsureExists();

            return await MockRegistry.CreateDefaultExternalArtifactManager(TestContext);
        }

        protected IEnvironment CreateDefaultEnvironment() => FakeEnvironment.Default.WithVariables(
            (BicepEnvironmentVariables.ArtifactCacheDir, DefaultCacheDirectory.Uri.GetFilePath()),
            ("stringEnvVariableName", "test"),
            ("intEnvVariableName", "100"),
            ("boolEnvironmentVariable", "true")
        );

        private Task<CliResult> BicepInternal(
            InvocationSettings settings,
            Action<IServiceCollection>? registerAction,
            Func<TextWriter, TextWriter, IOContext>? ioContextFactory,
            CancellationToken cancellationToken, params string?[] args /*null args are ignored*/)
            => TextWriterHelper.InvokeWriterAction((@out, err) =>
            {
                var ioContext = ioContextFactory?.Invoke(@out, err) ?? new IOContext(
                    Input: new(new StringReader(string.Empty), false),
                    Output: new(@out, false),
                    Error: new(err, false));
                return new Program(ioContext,
                    services =>
                    {
                        if (settings.FeatureOverrides is { })
                        {
                            services.WithFeatureOverrides(settings.FeatureOverrides);
                        }

                        IServiceCollectionExtensions.AddMockHttpClientIfNotNull(services, settings.ModuleMetadataClient);

                        services
                            .AddSingleton(BicepVersionInfo.Development)
                            .AddSingletonIfNotNull(settings.Environment ?? CreateDefaultEnvironment())
                            .AddSingletonIfNotNull(settings.ClientFactory)
                            .AddSingletonIfNotNull(settings.TemplateSpecClientFactory)
                            .AddSingleton(settings.RegistryConfiguration)
                            .AddSingleton(AnsiConsole.Create(new()
                            {
                                Ansi = AnsiSupport.Yes,
                                ColorSystem = ColorSystemSupport.Standard,
                                Interactive = InteractionSupport.No,
                                Out = new AnsiConsoleOutput(@out),
                            }));

                        registerAction?.Invoke(services);
                    }
                ).RunAsync(args.ToArrayExcludingNull(), cancellationToken);
            });
    }
}
