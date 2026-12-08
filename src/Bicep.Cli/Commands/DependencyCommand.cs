// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.CommandLine;
using System.Diagnostics;
using System.IO.Abstractions;
using Bicep.Cli.Arguments;
using Bicep.Cli.Constants;
using Bicep.Cli.Helpers;
using Bicep.Cli.Helpers.Dependencies;
using Bicep.Core.Dependencies;
using Bicep.IO.Abstraction;
using Spectre.Console;

namespace Bicep.Cli.Commands;

public enum DependencyOutputFormat
{
    Human,
    Json,
}

public class DependencyCommand(
    IOContext io,
    IAnsiConsole console,
    IFileSystem fileSystem,
    InputOutputArgumentsResolver argumentsResolver,
    DependencyDiscoveryService discoveryService,
    DependencyUpdateService updateService) : ICommand
{
    internal static Command CreateCommand(CommandLineBuilderContext context)
    {
        var command = new Command(
            CommandNames.Dependency,
            "[Experimental] Inspects and updates Bicep dependencies.")
        {
            CreateOutdatedCommand(context),
            CreateUpdateCommand(context),
        };
        command.Aliases.Add(CommandNames.Dep);

        return command;
    }

    private static Argument<string?> CreateInputFileArgument()
        => CommonArguments.OptionalInputFile("The path to an input .bicep or .bicepparam file.");

    private static Option<string[]> CreatePatternOption() => new(OptionNames.Pattern)
    {
        Description = "Selects input files matching a glob pattern. May be repeated. Cannot be used with the input file path.",
        Arity = ArgumentArity.OneOrMore,
        AllowMultipleArgumentsPerToken = false,
    };

    private static Option<string[]> CreateExcludeOption(string scope) => new(OptionNames.Exclude)
    {
        Description = $"Excludes files matching a glob pattern from {scope}. May be repeated.",
        Arity = ArgumentArity.OneOrMore,
        AllowMultipleArgumentsPerToken = false,
    };

    private static Option<string?> CreateFormatOption() => new(OptionNames.Format)
    {
        Description = "Output format (human or json). Defaults to human.",
    };

    private static Command CreateOutdatedCommand(CommandLineBuilderContext context)
    {
        var inputFileArgument = CreateInputFileArgument();
        var patternOption = CreatePatternOption();
        var kindOption = new Option<string?>(OptionNames.Kind)
        {
            Description = "Limits discovery to a dependency kind: 'artifacts' (registry modules and extensions) or 'cli' (the Bicep version pin in bicepconfig.json).",
        };
        var excludeOption = CreateExcludeOption("results");
        var configOption = CommonOptions.Config();
        var formatOption = CreateFormatOption();

        var command = new Command(
            CommandNames.DependencyOutdated,
            "[Experimental] Lists dependencies with available updates.")
        {
            inputFileArgument,
            patternOption,
            kindOption,
            excludeOption,
            configOption,
            formatOption,
        };
        command.Validators.Add(result => CommandLineBuilderContext.ValidatePositionalArgument(result, inputFileArgument));

        command.SetAction((result, ct) => context.RunCommandAsync(result.GetValue(configOption), () =>
        {
            var handler = context.GetCommand<DependencyCommand>();
            return handler.RunOutdatedAsync(
                inputFile: result.GetValue(inputFileArgument),
                patterns: result.GetValue(patternOption) ?? [],
                kind: result.GetValue(kindOption),
                excludes: result.GetValue(excludeOption) ?? [],
                format: result.GetValue(formatOption),
                cancellationToken: ct);
        }));

        return command;
    }

    private static Command CreateUpdateCommand(CommandLineBuilderContext context)
    {
        var inputFileArgument = CreateInputFileArgument();
        var patternOption = CreatePatternOption();
        var kindOption = new Option<string?>(OptionNames.Kind)
        {
            Description = "Required. Specifies the target dependency kind: 'artifacts' (registry modules and extensions) or 'cli' (the Bicep version pin in bicepconfig.json).",
        };
        var targetOption = new Option<string?>(OptionNames.Target)
        {
            Description = "Required. Specifies the target dependency (<name>:<version> for 'artifacts', or <version> for 'cli').",
        };
        var fromOption = new Option<string?>(OptionNames.From)
        {
            Description = "Updates only occurrences currently matching this version.",
        };
        var excludeOption = CreateExcludeOption("updates");
        var configOption = CommonOptions.Config();
        var formatOption = CreateFormatOption();

        var command = new Command(
            CommandNames.DependencyUpdate,
            "[Experimental] Updates a dependency version in place.")
        {
            inputFileArgument,
            patternOption,
            kindOption,
            targetOption,
            fromOption,
            excludeOption,
            configOption,
            formatOption,
        };
        command.Validators.Add(result => CommandLineBuilderContext.ValidatePositionalArgument(result, inputFileArgument));

        command.SetAction((result, ct) => context.RunCommandAsync(result.GetValue(configOption), () =>
        {
            var handler = context.GetCommand<DependencyCommand>();
            return handler.RunUpdateAsync(
                inputFile: result.GetValue(inputFileArgument),
                patterns: result.GetValue(patternOption) ?? [],
                kind: result.GetValue(kindOption),
                targetDependency: result.GetValue(targetOption),
                fromVersion: result.GetValue(fromOption),
                excludes: result.GetValue(excludeOption) ?? [],
                format: result.GetValue(formatOption),
                cancellationToken: ct);
        }));

        return command;
    }

    public async Task<int> RunOutdatedAsync(
        string? inputFile,
        string[] patterns,
        string? kind,
        string[] excludes,
        string? format,
        CancellationToken cancellationToken)
    {
        var outputFormat = ParseFormat(format);
        var kindFilter = ParseKindFilter(kind);
        ValidateExcludes(excludes);
        var entryPointUris = ResolveEntryPoints(inputFile, patterns);

        var request = new DependencyDiscoveryRequest(
            EntryPointUris: entryPointUris,
            WorkingDirectoryUri: GetWorkingDirectoryUri(),
            KindFilter: kindFilter,
            ExcludePatterns: [.. excludes],
            IncludePublishedAt: outputFormat == DependencyOutputFormat.Json);

        var result = await discoveryService.DiscoverAsync(request, cancellationToken);

        switch (outputFormat)
        {
            case DependencyOutputFormat.Json:
                await io.Output.Writer.WriteLineAsync(DependencyOutputJsonSerializer.SerializeOutdated(result));
                break;
            case DependencyOutputFormat.Human:
                DependencyHumanFormatter.WriteOutdated(console, result);
                break;
            default:
                throw new UnreachableException($"Unexpected output format: {outputFormat}");
        }

        return await WriteErrorsAsync(result.Errors);
    }

    public async Task<int> RunUpdateAsync(
        string? inputFile,
        string[] patterns,
        string? kind,
        string? targetDependency,
        string? fromVersion,
        string[] excludes,
        string? format,
        CancellationToken cancellationToken)
    {
        var outputFormat = ParseFormat(format);
        var target = ParseUpdateTarget(kind, targetDependency);
        ValidateExcludes(excludes);
        var entryPointUris = ResolveEntryPoints(inputFile, patterns);

        var request = new DependencyUpdateRequest(
            EntryPointUris: entryPointUris,
            WorkingDirectoryUri: GetWorkingDirectoryUri(),
            Target: target,
            FromVersion: fromVersion,
            ExcludePatterns: [.. excludes]);

        var result = await updateService.UpdateAsync(request, cancellationToken);

        var output = outputFormat switch
        {
            DependencyOutputFormat.Json => DependencyOutputJsonSerializer.SerializeUpdate(result) + io.Output.Writer.NewLine,
            DependencyOutputFormat.Human => DependencyHumanFormatter.FormatUpdate(result),
            _ => throw new UnreachableException($"Unexpected output format: {outputFormat}"),
        };

        await io.Output.Writer.WriteAsync(output);
        return await WriteErrorsAsync(result.Errors);
    }

    private async Task<int> WriteErrorsAsync(ImmutableArray<DependencyError> errors)
    {
        foreach (var error in errors)
        {
            await io.Error.Writer.WriteLineAsync(DependencyHumanFormatter.FormatError(error));
        }

        return errors.IsEmpty ? 0 : 1;
    }

    private ImmutableArray<IOUri> ResolveEntryPoints(string? inputFile, string[] patterns)
    {
        if (inputFile is not null && patterns.Length > 0)
        {
            throw new CommandLineException("The input file path and --pattern parameter cannot both be specified.");
        }

        if (inputFile is null && patterns.Length == 0)
        {
            throw new CommandLineException("Either an input file path or --pattern must be specified.");
        }

        if (inputFile is not null)
        {
            var inputUri = argumentsResolver.PathToUri(inputFile);
            ArgumentHelper.ValidateBicepOrBicepParamFile(inputUri);
            if (!fileSystem.File.Exists(inputUri.GetFilePath()))
            {
                throw new CommandLineException($"Could not find input file \"{inputFile}\".");
            }

            return [inputUri];
        }

        var uniqueUris = new HashSet<IOUri>();
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                throw new CommandLineException("The --pattern argument cannot be empty.");
            }

            var (rootUri, relativePaths) = argumentsResolver.ResolveFilePattern(pattern);
            foreach (var relativePath in relativePaths)
            {
                var uri = rootUri.Resolve(relativePath);
                ArgumentHelper.ValidateBicepOrBicepParamFile(uri);
                uniqueUris.Add(uri);
            }
        }

        if (uniqueUris.Count == 0)
        {
            throw new CommandLineException("The --pattern argument(s) matched zero files.");
        }

        return [.. uniqueUris.OrderBy(u => u.ToString(), StringComparer.Ordinal)];
    }

    private static void ValidateExcludes(string[] excludes)
    {
        if (excludes.Any(string.IsNullOrWhiteSpace))
        {
            throw new CommandLineException("The --exclude argument cannot be empty.");
        }
    }

    private static DependencyOutputFormat ParseFormat(string? format)
    {
        if (string.IsNullOrEmpty(format) || string.Equals(format, "human", StringComparison.OrdinalIgnoreCase))
        {
            return DependencyOutputFormat.Human;
        }

        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return DependencyOutputFormat.Json;
        }

        throw new CommandLineException($"Invalid --format value '{format}'. Expected 'human' or 'json'.");
    }

    private static DependencyKindFilter ParseKindFilter(string? kind)
    {
        if (string.IsNullOrEmpty(kind))
        {
            return DependencyKindFilter.All;
        }

        if (string.Equals(kind, DependencyKind.Artifacts, StringComparison.OrdinalIgnoreCase))
        {
            return DependencyKindFilter.Artifacts;
        }

        if (string.Equals(kind, DependencyKind.Cli, StringComparison.OrdinalIgnoreCase))
        {
            return DependencyKindFilter.Cli;
        }

        throw new CommandLineException($"Invalid --kind value '{kind}'. Expected 'artifacts' or 'cli'.");
    }

    private static DependencyUpdateTarget ParseUpdateTarget(string? kind, string? rawTarget)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            throw new CommandLineException("The --kind option is required. Expected 'artifacts' or 'cli'.");
        }

        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            throw new CommandLineException("The --target option is required (<name>:<version> for artifacts, or <version> for cli).");
        }

        return ParseKindFilter(kind) switch
        {
            DependencyKindFilter.Artifacts => new ArtifactDependencyUpdateTarget(rawTarget),
            DependencyKindFilter.Cli => new CliDependencyUpdateTarget(rawTarget),
            _ => throw new UnreachableException($"Unexpected dependency kind: {kind}"),
        };
    }

    private IOUri GetWorkingDirectoryUri() => IOUri.FromFilePath(fileSystem.Directory.GetCurrentDirectory());
}
