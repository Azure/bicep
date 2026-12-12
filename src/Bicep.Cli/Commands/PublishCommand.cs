// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Diagnostics;
using System.IO.Abstractions;
using Azure.Core;
using Bicep.Cli.Arguments;
using Bicep.Cli.Constants;
using Bicep.Cli.Helpers;
using Bicep.Cli.Logging;
using Bicep.Core;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.LegacyModuleAliasMocks;
using Bicep.Core.Artifacts.Packages;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Exceptions;
using Bicep.Core.Extensions;
using Bicep.Core.SourceGraph;
using Bicep.Core.SourceLink;
using Bicep.IO.Abstraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bicep.Cli.Commands
{
    public class PublishCommand : ICommand
    {
        private readonly DiagnosticLogger diagnosticLogger;
        private readonly BicepCompiler compiler;
        private readonly IArtifactReferenceFactory referenceFactory;
        private readonly OciArtifactRegistry ociRegistry;
        private readonly IFileExplorer fileExplorer;
        private readonly IBicepConfigurationManager configurationManager;
        private readonly IOContext ioContext;
        private readonly InputOutputArgumentsResolver inputOutputArgumentsResolver;

        public PublishCommand(
            DiagnosticLogger diagnosticLogger,
            BicepCompiler compiler,
            IOContext ioContext,
            IArtifactReferenceFactory referenceFactory,
            OciArtifactRegistry ociRegistry,
            IBicepConfigurationManager configurationManager,
            IFileExplorer fileExplorer,
            InputOutputArgumentsResolver inputOutputArgumentsResolver)
        {
            this.diagnosticLogger = diagnosticLogger;
            this.compiler = compiler;
            this.referenceFactory = referenceFactory;
            this.ociRegistry = ociRegistry;
            this.fileExplorer = fileExplorer;
            this.configurationManager = configurationManager;
            this.ioContext = ioContext;
            this.inputOutputArgumentsResolver = inputOutputArgumentsResolver;
        }

        public async Task<int> RunAsync(PublishArguments args)
        {
            var inputUri = inputOutputArgumentsResolver.ResolveInputArguments(args);
            var documentationUri = args.DocumentationUri;
            var moduleReference = ValidateReference(args.TargetModuleReference, inputUri);
            var overwriteIfExists = args.Force;
            var publishSource = args.WithSource;

            if (inputUri.HasArmTemplateLikeExtension())
            {
                if (publishSource)
                {
                    await ioContext.Error.Writer.WriteLineAsync($"Cannot publish with source when the target is an ARM template file.");
                    return 1;
                }

                // Publishing an ARM template file.
                if (!this.fileExplorer.GetFile(inputUri).TryReadBinaryData().IsSuccess(out var templateData, out var diagnosticBuilder))
                {
                    var diagnostic = diagnosticBuilder(DiagnosticBuilder.ForDocumentStart());
                    throw new DiagnosticException(diagnostic);
                }

                await this.PublishModuleAsync(moduleReference, templateData, null, documentationUri, overwriteIfExists);
                return 0;
            }

            var compilation = await compiler.CreateCompilation(inputUri, skipRestore: args.NoRestore);
            var result = compilation.Emitter.Template();

            var summary = diagnosticLogger.LogDiagnostics(DiagnosticOptions.Default, result.Diagnostics);

            if (result.Template is not { } compiledArmTemplate)
            {
                // can't publish if we can't compile
                return 1;
            }

            // Redirected content is for local development only, so it must never be published under a registry identity.
            // Checked whatever the "artifact-redirect" rule level is.
            var redirects = compilation.GetAllBicepModels()
                .SelectMany(model => model.RedirectedReferences.Select(reference => (File: model.SourceFile.FileHandle.Uri, reference.Redirect)))
                .ToArray();
            if (redirects.Length > 0)
            {
                await ioContext.Error.Writer.WriteLineAsync($"Cannot publish \"{inputUri}\" because \"artifacts.redirects\" replaced {redirects.Length} reference(s) with local files:");
                foreach (var (file, redirect) in redirects)
                {
                    await ioContext.Error.Writer.WriteLineAsync($"  {file}: \"{redirect.SourceText}\" -> \"{redirect.TargetUri}\" (\"{redirect.MatchedKey}\" in \"{redirect.DeclaringConfigUri}\")");
                }

                await ioContext.Error.Writer.WriteLineAsync($"Remove the redirects, or use \"{OptionNames.Config}\" to publish with a configuration that doesn't declare any.");
                return 1;
            }

            // Handle publishing source
            SourceArchive? sourceArchive = null;
            if (publishSource)
            {
                sourceArchive = SourceArchive.CreateFrom(compilation.SourceFileGrouping);
                Trace.WriteLine("Publishing Bicep module with source");
            }

            Trace.WriteLine(sourceArchive is { } ? "Publishing Bicep module with source" : "Publishing Bicep module without source");
            var sourcesPayload = sourceArchive is { } ? sourceArchive.PackIntoBinaryData() : null;
            await this.PublishModuleAsync(moduleReference, BinaryData.FromString(compiledArmTemplate), sourcesPayload, documentationUri, overwriteIfExists);

            return 0;
        }

        private async Task PublishModuleAsync(OciArtifactReference target, BinaryData compiledArmTemplate, BinaryData? bicepSources, string? documentationUri, bool overwriteIfExists)
        {
            try
            {
                // If we don't want to overwrite, ensure module doesn't exist
                if (!overwriteIfExists && await this.ociRegistry.CheckArtifactExists(target))
                {
                    throw new BicepException($"The module \"{target.FullyQualifiedReference}\" already exists in registry. Use --force to overwrite the existing module.");
                }
                await this.ociRegistry.PublishModule(target, ModuleArtifactPackage.FromTemplate(compiledArmTemplate, bicepSources, documentationUri));
            }
            catch (ArtifactException exception)
            {
                throw new BicepException($"Unable to publish module \"{target.FullyQualifiedReference}\": {exception.Message}");
            }
        }

        private OciArtifactReference ValidateReference(string targetModuleReference, IOUri targetModuleUri)
        {
            // A moduleAliasesMock alias is resolved to a local file, which cannot be published.
            var result = new ModuleAliasMockRule(this.fileExplorer, this.configurationManager).TryRedirect(targetModuleUri, ArtifactType.Module, ArtifactAddress.Parse(targetModuleReference)) ??
                this.referenceFactory.TryCreateModuleReference(targetModuleUri, targetModuleReference);

            if (!result.IsSuccess(out var moduleReference, out var failureBuilder))
            {
                var message = failureBuilder(DiagnosticBuilder.ForDocumentStart()).Message;

                throw new BicepException(message);
            }

            if (moduleReference is not OciArtifactReference { Tag: not null } ociReference)
            {
                throw new BicepException($"The specified module target \"{targetModuleReference}\" is not supported.");
            }

            return ociReference;
        }

        internal static Command CreateCommand(CommandLineBuilderContext context)
        {
            var inputFileArgument = CommonArguments.OptionalInputFile("The path to the .bicep file to publish.");
            var targetOption = new Option<string>(OptionNames.Target)
            {
                Description = "The target module reference.",
            };
            var documentationUriOption = new Option<string[]>(OptionNames.DocumentationUri)
            {
                Description = "Module documentation URI.",
                Arity = ArgumentArity.ZeroOrMore,
            };
            var noRestoreOption = CommonOptions.NoRestore("Do not restore modules prior to publishing.");
            var forceOption = CommonOptions.Force("Overwrite existing published module or file.");
            var withSourceOption = new Option<bool>(OptionNames.WithSource)
            {
                Description = "[Experimental] Publish source code with the module.",
            };
            var configOption = CommonOptions.Config();

            var command = new Command(CommandNames.Publish, "Publishes the .bicep file to the module registry.")
            {
                inputFileArgument,
                targetOption,
                documentationUriOption,
                noRestoreOption,
                forceOption,
                withSourceOption,
                configOption,
            };
            command.Validators.Add(result => CommandLineBuilderContext.ValidatePositionalArgument(result, inputFileArgument));

            command.SetAction((result, ct) => context.RunCommandAsync(result.GetValue(configOption), async () =>
            {
                var inputFile = result.GetValue(inputFileArgument)
                    ?? throw new CommandLineException("The input file path was not specified");
                var target = result.GetValue(targetOption)
                    ?? throw new CommandLineException("The target module was not specified.");

                var docUriResult = result.GetResult(documentationUriOption);
                if (docUriResult is not null)
                {
                    if (docUriResult.Tokens.Count == 0)
                    {
                        throw new CommandLineException("The --documentation-uri parameter expects an argument.");
                    }
                    if (docUriResult.Tokens.Count > 1)
                    {
                        throw new CommandLineException("The --documentation-uri parameter cannot be specified more than once.");
                    }
                }

                var documentationUri = docUriResult?.Tokens.Count == 1 ? docUriResult.Tokens[0].Value : null;
                if (documentationUri is not null && !Uri.IsWellFormedUriString(documentationUri, UriKind.Absolute))
                {
                    throw new CommandLineException("The --documentation-uri should be a well formed uri string.");
                }

                var args = new PublishArguments(
                    inputFile,
                    target,
                    documentationUri,
                    result.GetValue(noRestoreOption),
                    result.GetValue(forceOption),
                    result.GetValue(withSourceOption));

                return await context.GetCommand<PublishCommand>().RunAsync(args);
            }));

            return command;
        }
    }
}
