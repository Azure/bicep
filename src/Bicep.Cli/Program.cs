// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Runtime;
using Azure.Core.Diagnostics;
using Bicep.Cli.Arguments;
using Bicep.Cli.Commands;
using Bicep.Cli.Constants;
using Bicep.Cli.Helpers;
using Bicep.Cli.Helpers.Deploy;
using Bicep.Cli.Helpers.Repl;
using Bicep.Cli.Logging;
using Bicep.Cli.Services;
using Bicep.Core;
using Bicep.Core.Configuration;
using Bicep.Core.Emit;
using Bicep.Core.SourceGraph;
using Bicep.Core.Tracing;
using Bicep.Core.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using TextCopy;

namespace Bicep.Cli
{
    public record IOContext(
        InputContext Input,
        OutputContext Output,
        ErrorContext Error);

    public record InputContext(
        TextReader Reader,
        bool IsRedirected);
    public record OutputContext(
        TextWriter Writer,
        bool IsRedirected);
    public record ErrorContext(
        TextWriter Writer,
        bool IsRedirected);

    public class Program
    {
        private readonly IServiceProvider services;
        private readonly IOContext io;

        public Program(IOContext io, Action<IServiceCollection>? registerAction = null)
        {
            var services = ConfigureServices(io);
            registerAction?.Invoke(services);
            this.services = services.BuildServiceProvider();
            this.io = io;
        }

        public static async Task<int> Main(string[] args)
            => await RunWithCancellationAsync(async cancellationToken =>
            {
                StartProfile();

                Console.OutputEncoding = TemplateEmitter.UTF8EncodingWithoutBom;

                var program = new Program(new(
                    Input: new(Console.In, Console.IsInputRedirected),
                    Output: new(Console.Out, Console.IsOutputRedirected),
                    Error: new(Console.Error, Console.IsErrorRedirected)));

                var settings = program.services.GetRequiredService<BicepEnvironmentSettings>();
                if (settings.TracingEnabled)
                {
                    Trace.Listeners.Add(new TextWriterTraceListener(Console.Error));
                }

                using var azureEventSourceListener = settings.TracingEnabled
                    ? (IDisposable?)AzureEventSourceListenerFactory.Create(settings.TracingVerbosity)
                    : null;

                return await program.RunAsync(args, cancellationToken);
            });

        public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
        {
            var environment = services.GetRequiredService<IEnvironment>();
            var bicepVersion = services.GetRequiredService<BicepVersionInfo>();
            Trace.WriteLine($"Bicep version: {bicepVersion}, OS: {environment.CurrentPlatform?.ToString() ?? "unknown"}, Architecture: {environment.CurrentArchitecture}, CLI arguments: \"{string.Join(' ', args)}\"");

            var rootCommand = BuildCommandLine();
            var invocationConfig = new InvocationConfiguration
            {
                Output = io.Output.Writer,
                Error = io.Error.Writer,
            };

            if (args.Length > 0 && args[0] == CommandNames.Docs)
            {
                await io.Error.Writer.WriteLineAsync("WARNING: 'bicep docs' has been renamed to 'bicep doc'. Use 'bicep doc' instead.");
            }

            return await rootCommand.Parse(args).InvokeAsync(invocationConfig, cancellationToken);
        }

        private Command BuildCommandLine()
        {
            // System.CommandLine 2.0 derives an empty name from hidden executables such as Azure CLI's .bicep-download-*.
            // Remove this workaround after upgrading to a version containing https://github.com/dotnet/command-line-api/pull/2855.
            Command rootCommand = string.IsNullOrWhiteSpace(RootCommand.ExecutableName)
                ? new Command("bicep", "Bicep CLI") { new HelpOption() }
                : new RootCommand("Bicep CLI");
            var context = new CommandLineBuilderContext(services, io);

            var builtInVersion = rootCommand.Options.FirstOrDefault(o => o.Name == OptionNames.Version);
            if (builtInVersion is not null)
            {
                rootCommand.Options.Remove(builtInVersion);
            }

            var versionOption = new Option<bool>(OptionNames.Version, OptionNames.VersionShort) { Description = "Shows bicep version information." };
            var licenseOption = new Option<bool>(OptionNames.License) { Description = "Prints license information." };
            var thirdPartyNoticesOption = new Option<bool>(OptionNames.ThirdPartyNotices) { Description = "Prints third-party notices." };

            rootCommand.Add(versionOption);
            rootCommand.Add(licenseOption);
            rootCommand.Add(thirdPartyNoticesOption);

            rootCommand.SetAction(async (ParseResult pr, CancellationToken ct) =>
            {
                var unmatched = pr.UnmatchedTokens;

                if (pr.GetValue(versionOption))
                {
                    CliInfoPrinter.PrintVersion(io, services.GetRequiredService<BicepVersionInfo>());
                    return 0;
                }

                if (pr.GetValue(licenseOption))
                {
                    CliInfoPrinter.PrintLicense(io);
                    return 0;
                }

                if (pr.GetValue(thirdPartyNoticesOption))
                {
                    CliInfoPrinter.PrintThirdPartyNotices(io);
                    return 0;
                }

                await io.Error.Writer.WriteLineAsync(string.Format(CliResources.UnrecognizedArgumentsFormat, string.Join(' ', unmatched), ThisAssembly.AssemblyName));
                return 1;
            });

            rootCommand.Add(BuildCommand.CreateCommand(context));
            rootCommand.Add(TestCommand.CreateCommand(context));
            rootCommand.Add(BuildParamsCommand.CreateCommand(context));
            rootCommand.Add(FormatCommand.CreateCommand(context));
            rootCommand.Add(GenerateParametersFileCommand.CreateCommand(context));
            rootCommand.Add(DecompileCommand.CreateCommand(context));
            rootCommand.Add(DecompileParamsCommand.CreateCommand(context));
            rootCommand.Add(PublishCommand.CreateCommand(context));
            rootCommand.Add(PublishExtensionCommand.CreateCommand(context));
            rootCommand.Add(RestoreCommand.CreateCommand(context));
            rootCommand.Add(LintCommand.CreateCommand(context));
            rootCommand.Add(JsonRpcCommand.CreateCommand(context));
            rootCommand.Add(LocalDeployCommand.CreateCommand(context));
            rootCommand.Add(SnapshotCommand.CreateCommand(context));
            rootCommand.Add(DeployCommand.CreateCommand(context));
            rootCommand.Add(WhatIfCommand.CreateCommand(context));
            rootCommand.Add(TeardownCommand.CreateCommand(context));
            rootCommand.Add(ConsoleCommand.CreateCommand(context));
            rootCommand.Add(DocsGenerateCommand.CreateCommand(context));
            rootCommand.Add(DependencyCommand.CreateCommand(context));

            return rootCommand;
        }

        private static ILoggerFactory CreateLoggerFactory(IOContext io)
        {
            return LoggerFactory.Create(builder =>
            {
                builder.AddProvider(new BicepLoggerProvider(new BicepLoggerOptions(true, ConsoleColor.Red, ConsoleColor.DarkYellow, io.Error.Writer)));
            });
        }

        private static async Task<int> RunWithCancellationAsync(Func<CancellationToken, Task<int>> runFunc)
        {
            var cancellationTokenSource = new CancellationTokenSource();

            Console.CancelKeyPress += (sender, e) =>
            {
                cancellationTokenSource.Cancel();
                e.Cancel = true;
            };

            AppDomain.CurrentDomain.ProcessExit += (sender, e) =>
            {
                cancellationTokenSource.Cancel();
            };

            try
            {
                return await runFunc(cancellationTokenSource.Token);
            }
            catch (OperationCanceledException exception) when (exception.CancellationToken == cancellationTokenSource.Token)
            {
                return 1;
            }
        }

        private static IServiceCollection ConfigureServices(IOContext io)
            => new ServiceCollection()
                // Registered before AddBicepCore, which keeps the first registration. The CLI compiles on request,
                // so files read by load*() functions aren't cached between compilations (see NonCachingAuxiliaryFileCache).
                .AddSingleton<IAuxiliaryFileCache, NonCachingAuxiliaryFileCache>()
                .AddBicepCore()
                .AddBicepDecompiler()
                .AddBicepLocalDeploy()
                .AddCommands()
                .AddSingleton(CreateLoggerFactory(io).CreateLogger("bicep"))
                .AddSingleton<InputOutputArgumentsResolver>()
                .AddSingleton<ExplicitConfigurationScopeFactory>()
                .AddSingleton<DiagnosticLogger>()
                .AddSingleton<OutputWriter>()
                .AddSingleton<DocsGenerationOptionsResolver>()
                .AddSingleton<DocsCommandRunner>()
                .AddSingleton<PlaceholderParametersWriter>()
                .AddSingleton(io)
                .AddSingleton<IClipboard, Clipboard>()
                .AddSingleton(sp => new ClipboardHelper(sp.GetRequiredService<IClipboard>(), verifyWrites: OperatingSystem.IsMacOS()))
                .AddSingleton<ReplEnvironment>()
                .AddSingleton(AnsiConsole.Create(new AnsiConsoleSettings
                {
                    Ansi = AnsiSupport.Detect,
                    ColorSystem = ColorSystemSupport.Detect,
                    Interactive = InteractionSupport.Detect,
                    Out = new AnsiConsoleOutput(io.Output.Writer),
                }))
                .AddSingleton<IDeploymentProcessor, DeploymentProcessor>()
                .AddSingleton<DeploymentRenderer>();

        private static void StartProfile()
        {
            string profilePath = Path.Combine(Path.GetTempPath(), LanguageConstants.LanguageFileExtension);
            Directory.CreateDirectory(profilePath);
            ProfileOptimization.SetProfileRoot(profilePath);
            ProfileOptimization.StartProfile("bicep.profile");
        }
    }
}
