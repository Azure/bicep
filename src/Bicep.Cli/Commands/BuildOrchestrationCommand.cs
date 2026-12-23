// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bicep.Cli.Arguments;
using Bicep.Cli.Constants;
using Bicep.Cli.Helpers;
using Bicep.Cli.Logging;
using Bicep.Core;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;
using Bicep.Core.Utils.Snapshots;
using Bicep.IO.Abstraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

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

        var options = ArgumentHelper.GetDiagnosticOptions(args.DiagnosticsFormat);
        var diagnostics = compilation.GetAllDiagnosticsByBicepFile();
        if (diagnostics.Values.SelectMany(items => items).Any(d => d.IsError()))
        {
            if (options.Format == DiagnosticsFormat.Default)
            {
                diagnosticLogger.LogDiagnostics(options, diagnostics.ToImmutableDictionary(pair => pair.Key,
                    pair => pair.Value.RemoveAll(d => d.Code == "BCP104")));
                diagnostics = diagnostics.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.RemoveAll(d => d.Code != "BCP104"));
            }
            diagnosticLogger.LogDiagnostics(options, diagnostics);
            return 1;
        }

        if (compilation.GetEntrypointSemanticModel().TargetScope != ResourceScope.Orchestrator)
        {
            throw new CommandLineException("The input file must target the 'orchestrator' scope.");
        }

        (JObject template, string parameters, JArray rules) result;
        try
        {
            result = OrchestrationEmitter.Emit(compilation);
            ValidateConfigurations(compilation, result.template, result.parameters, logger);
        }
        catch (OrchestrationDiagnosticException ex)
        {
            var source = ex.Model.SourceFile;
            diagnosticLogger.LogDiagnostics(options, diagnostics.SetItem(source, diagnostics.GetValueOrDefault(source, []).Add(ex.Diagnostic)));
            return 1;
        }
        diagnosticLogger.LogDiagnostics(options, diagnostics);
        var (template, parameters, rules) = result;

        var payload = new JsonObject
        {
            ["schemaVersion"] = "2.0",
            ["template"] = JsonNode.Parse(template.ToString()),
            ["parameters"] = JsonNode.Parse(parameters),
            ["sources"] = BuildSources(compilation),
            ["rules"] = JsonNode.Parse(rules.ToString()),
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

    private static void ValidateConfigurations(
        Compilation compilation,
        JObject template,
        string parameters,
        ILogger logger)
    {
        var layers = OrchestrationConfigResolver.ParseLayersFromParametersJson(parameters);
        // Collect config<T>() structural contracts per stack symbolic base name from each stack's .bicepparam semantic model.
        var contractsByStack = new Dictionary<string, List<(ObjectType Type, IReadOnlyDictionary<string, string>? Labels, SemanticModel Model, FunctionCallSyntax Call)>>(StringComparer.Ordinal);
        var referencedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (compilation.GetEntrypointSemanticModel().Root.TryGetBicepFileSemanticModelViaUsing().IsSuccess(out var model, out _) &&
            model is SemanticModel orchestration)
        {
            foreach (var stack in orchestration.Root.AllStackDeclarations)
            {
                if (stack.TryGetSemanticModel().TryUnwrap() is not SemanticModel stackParamsModel)
                {
                    continue;
                }

                var configCalls = SyntaxAggregator
                    .AggregateByType<FunctionCallSyntax>(stackParamsModel.SourceFile.ProgramSyntax)
                    .Where(fc => string.Equals(fc.Name.IdentifierName, LanguageConstants.ConfigKeyword, StringComparison.Ordinal) && fc.TypeArgument is not null);

                foreach (var call in configCalls)
                {
                    if (stackParamsModel.GetTypeInfo(call) is ObjectType objType)
                    {
                        if (!contractsByStack.TryGetValue(stack.SymbolicName, out var list))
                        {
                            contractsByStack[stack.SymbolicName] = list = [];
                        }

                        foreach (var propName in objType.Properties.Keys)
                        {
                            referencedKeys.Add(propName);
                        }

                        if (call.Arguments.IsEmpty)
                        {
                            list.Add((objType, null, stackParamsModel, call));
                        }
                        else if (stackParamsModel.GetTypeInfo(call.Arguments[0].Expression) is ObjectType labels &&
                            TypeHelper.IsLiteralType(labels) && labels.Properties.Values.All(p => p.TypeReference.Type is StringLiteralType))
                        {
                            // A deferred cross-scope lookup cannot be checked against the local component's values.
                            list.Add((objType, labels.Properties.ToDictionary(p => p.Key,
                                p => ((StringLiteralType)p.Value.TypeReference.Type).RawStringValue, StringComparer.OrdinalIgnoreCase), stackParamsModel, call));
                        }
                    }
                }
            }
        }

        foreach (var resource in Components(template))
        {
            var stackName = resource.Name;
            var labelsObj = resource.Value["body"]?["labels"] as JObject;
            var targetLabels = OrchestrationConfigResolver.ParseLabels(labelsObj);

            var resolved = OrchestrationConfigResolver.Resolve(
                layers,
                namespaceName: string.Empty,
                targetLabels,
                $"component '{stackName}'");

            var baseName = resource.Value.Value<string>("declaration") ?? stackName;
            if (contractsByStack.TryGetValue(baseName, out var contracts))
            {
                foreach (var (contract, labels, child, call) in contracts)
                {
                    var values = labels is null ? resolved : OrchestrationConfigResolver.Resolve(layers, "", labels, $"component '{stackName}'");
                    if (GetConfigError(values, contract, "") is { } error)
                    {
                        CheckLayerLabels(compilation.GetEntrypointSemanticModel(), layers, labels ?? targetLabels, contract, values);
                        throw new OrchestrationDiagnosticException(child, DiagnosticBuilder.ForPosition(call).InvalidResolvedConfiguration(stackName, error));
                    }
                }
            }
        }

        if (referencedKeys.Count > 0)
        {
            var definedKeys = OrchestrationConfigResolver.CollectAllTopLevelKeys(layers);
            var unused = definedKeys.Where(k => !referencedKeys.Contains(k)).Order(StringComparer.Ordinal).ToArray();
            if (unused.Length > 0)
            {
                logger.LogWarning("Unused configuration key(s) not referenced by any component config<T>() contract: {Keys}", string.Join(", ", unused));
            }
        }
    }

    private static void CheckLayerLabels(SemanticModel model, IEnumerable<OrchestrationConfigResolver.ConfigLayer> layers,
        IReadOnlyDictionary<string, string> target, ObjectType contract, JObject values)
    {
        var missing = contract.Properties.Where(p => TypeHelper.IsRequired(p.Value) &&
            values.GetValue(p.Key, StringComparison.OrdinalIgnoreCase) is null).Select(p => p.Key).ToArray();
        foreach (var key in missing)
        {
            if (OrchestrationConfigResolver.FindLabelTypo(model, layers, target, key) is { } diagnostic)
            {
                throw new OrchestrationDiagnosticException(model, diagnostic);
            }
        }
    }

    private static string? GetConfigError(JToken value, TypeSymbol expected, string path)
    {
        if (value.Type != JTokenType.Null)
        {
            expected = TypeHelper.TryRemoveNullability(expected) ?? expected;
        }

        switch (expected)
        {
            case AnyType:
                return null;
            case UnionType union:
                if (union.Members.Any(member => GetConfigError(value, member.Type, path) is null))
                {
                    return null;
                }
                break;
            case DiscriminatedObjectType choice when value is JObject obj:
                var discriminator = obj.GetValue(choice.DiscriminatorKey, StringComparison.OrdinalIgnoreCase);
                if (discriminator is not null && TypeHelper.TryCreateTypeLiteral(discriminator) is StringLiteralType key &&
                    choice.UnionMembersByKey.TryGetValue(key.Name, out var member))
                {
                    return GetConfigError(value, member, path);
                }
                return $"requires '{path}.{choice.DiscriminatorKey}' to be of type '{choice.DiscriminatorKeysUnionType.Name}'.";
            case ObjectType type when value is JObject obj:
                foreach (var (name, property) in type.Properties)
                {
                    var childPath = path.Length == 0 ? name : $"{path}.{name}";
                    if (obj.GetValue(name, StringComparison.OrdinalIgnoreCase) is { } child)
                    {
                        if (GetConfigError(child, property.TypeReference.Type, childPath) is { } error)
                        {
                            return error;
                        }
                    }
                    else if (TypeHelper.IsRequired(property))
                    {
                        return $"is missing required property '{childPath}' of type '{property.TypeReference.Type.Name}'.";
                    }
                }
                return null;
            case TupleType tuple when value is JArray items && items.Count != tuple.Items.Length:
                return $"requires {tuple.Items.Length} items at '{path}', but received {items.Count}.";
            case ArrayType array when value is JArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    var itemType = array is TupleType fixedArray ? fixedArray.Items[i] : array.Item;
                    if (GetConfigError(items[i], itemType.Type, $"{path}[{i}]") is { } error)
                    {
                        return error;
                    }
                }
                return null;
            default:
                if (value is JValue && TypeHelper.TryCreateTypeLiteral(value) is { } actual && TypeValidator.AreTypesAssignable(actual, expected))
                {
                    return null;
                }
                break;
        }

        return $"requires '{path}' to be of type '{expected.Name}', but received {value.Type}.";
    }

    private static IEnumerable<JProperty> Components(JObject scope) =>
        scope["components"] is JObject components && scope["groups"] is JArray groups
            ? components.Properties().Concat(groups.OfType<JObject>().SelectMany(Components))
            : throw new CommandLineException("Invalid orchestration scope.");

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
