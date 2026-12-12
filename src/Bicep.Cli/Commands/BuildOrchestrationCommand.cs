// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bicep.Cli.Arguments;
using Bicep.Cli.Constants;
using Bicep.Cli.Helpers;
using Bicep.Cli.Logging;
using Bicep.Core;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem;
using Bicep.IO.Abstraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bicep.Cli.Commands;

public class BuildOrchestrationCommand(
    ILogger logger,
    IOContext io,
    DiagnosticLogger diagnosticLogger,
    BicepCompiler compiler,
    IFileExplorer fileExplorer,
    InputOutputArgumentsResolver inputOutputArgumentsResolver) : ICommand
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task<int> RunAsync(BuildOrchestrationArguments args)
    {
        var (inputUri, outputUri) = inputOutputArgumentsResolver.ResolveInputOutputArguments(args);
        ArgumentHelper.ValidateBicepParamFile(inputUri);

        var compilation = await compiler.CreateCompilation(inputUri, skipRestore: args.NoRestore);
        CommandHelper.LogExperimentalWarning(logger, compilation);

        var summary = diagnosticLogger.LogDiagnostics(ArgumentHelper.GetDiagnosticOptions(args.DiagnosticsFormat), compilation);
        if (summary.HasErrors)
        {
            return 1;
        }

        if (compilation.GetEntrypointSemanticModel().TargetScope != ResourceScope.Orchestrator)
        {
            throw new CommandLineException("The input file must target the 'orchestrator' scope.");
        }

        var emitted = compilation.Emitter.Parameters();
        if (emitted.Template?.Template is not { } template ||
            emitted.Parameters is not { } parameters)
        {
            throw new CommandLineException("Failed to emit orchestration template and parameters.");
        }

        var payload = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["template"] = JsonNode.Parse(template),
            ["parameters"] = JsonNode.Parse(parameters),
            ["sources"] = BuildSources(compilation),
        };

        var json = payload.ToJsonString(SerializerOptions);
        if (args.OutputToStdOut)
        {
            await io.Output.Writer.WriteAsync(json);
        }
        else
        {
            fileExplorer.GetFile(outputUri).Write(json);
        }

        return 0;
    }

    private static JsonObject BuildSources(Compilation compilation)
    {
        var sources = new JsonObject();
        if (!compilation.GetEntrypointSemanticModel().Root.TryGetBicepFileSemanticModelViaUsing().IsSuccess(out var model, out _) ||
            model is not SemanticModel orchestration ||
            orchestration.SourceFile.FileHandle.Uri.TryGetFilePath() is not { } path)
        {
            return sources;
        }

        var uri = new Uri(path).AbsoluteUri;
        JsonObject Location(int position) => new()
        {
            ["uri"] = uri,
            ["line"] = TextCoordinateConverter.GetPosition(orchestration.SourceFile.LineStarts, position).line + 1,
        };

        foreach (var stack in orchestration.Root.AllStackDeclarations)
        {
            var syntax = stack.DeclaringStack;
            var requires = syntax.TryGetBody()?.TryGetPropertyByName("requires");
            var entry = new JsonObject
            {
                ["declaration"] = Location(syntax.Keyword.Span.Position),
            };
            if (requires is not null)
            {
                entry["requires"] = Location(requires.Span.Position);
            }

            sources[stack.SymbolicName] = entry;
        }

        return sources;
    }

    internal static Command CreateCommand(CommandLineBuilderContext context)
    {
        var inputFileArgument = CommonArguments.OptionalInputFile("The path to the input orchestration .bicepparam file.");
        var stdoutOption = CommonOptions.Stdout("Prints the orchestration payload JSON to stdout.");
        var noRestoreOption = CommonOptions.NoRestore("Builds without restoring external modules.");
        var outDirOption = CommonOptions.OutDir("Saves the orchestration payload JSON to the specified directory.");
        var outFileOption = CommonOptions.OutFile("Saves the orchestration payload JSON to the specified file path.");
        var diagnosticsFormatOption = CommonOptions.DiagnosticsFormat();
        var configOption = CommonOptions.Config();

        var buildCommand = new Command(CommandNames.Build, "Builds an orchestration payload .json file from an orchestrator .bicepparam file.")
        {
            inputFileArgument,
            stdoutOption,
            noRestoreOption,
            outDirOption,
            outFileOption,
            diagnosticsFormatOption,
            configOption,
        };
        buildCommand.Validators.Add(result => CommandLineBuilderContext.ValidatePositionalArgument(result, inputFileArgument));

        buildCommand.SetAction((result, _) => context.RunCommandAsync(result.GetValue(configOption), async () =>
        {
            var outputToStdOut = result.GetValue(stdoutOption);
            var outputDir = result.GetValue(outDirOption);
            var outputFile = result.GetValue(outFileOption);

            ArgumentHelper.ValidateOutputOptions(outputToStdOut, outputDir, outputFile);

            var inputFile = result.GetValue(inputFileArgument) ?? throw new CommandLineException("Input file is required.");
            var args = new BuildOrchestrationArguments(
                inputFile,
                outputToStdOut,
                result.GetValue(noRestoreOption),
                outputDir,
                outputFile,
                result.GetValue(diagnosticsFormatOption));

            return await context.GetCommand<BuildOrchestrationCommand>().RunAsync(args);
        }));

        var command = new Command(CommandNames.Orchestration, "Orchestration commands.")
        {
            buildCommand,
        };

        return command;
    }
}
