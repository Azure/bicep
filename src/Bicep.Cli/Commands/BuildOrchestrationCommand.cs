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
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Intermediate;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem;
using Bicep.Core.Utils.Snapshots;
using Bicep.IO.Abstraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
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

        var rules = await BuildRulesAsync(compilation, template, parameters, CancellationToken.None);
        await ValidateConfigurationsAsync(compilation, template, parameters, logger, CancellationToken.None);

        var payload = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["template"] = JsonNode.Parse(template),
            ["parameters"] = JsonNode.Parse(parameters),
            ["sources"] = BuildSources(compilation),
            ["rules"] = rules,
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

    private static async Task ValidateConfigurationsAsync(
        Compilation compilation,
        string template,
        string parameters,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var layers = Bicep.Core.Utils.Snapshots.OrchestrationConfigResolver.ParseLayersFromParametersJson(parameters);
        if (layers.IsEmpty)
        {
            return;
        }

        var snapshot = await Bicep.Core.Utils.Snapshots.SnapshotHelper.GetSnapshot(
            ResourceScope.Orchestrator,
            template,
            parameters,
            tenantId: null,
            managementGroupId: null,
            subscriptionId: null,
            resourceGroup: null,
            deploymentName: null,
            location: null,
            externalInputs: [],
            includeSymbolicNames: true,
            cancellationToken: cancellationToken);

        // Collect config<T>() structural contracts per stack symbolic base name from each stack's .bicepparam semantic model.
        var contractsByStack = new Dictionary<string, List<Bicep.Core.TypeSystem.Types.ObjectType>>(StringComparer.Ordinal);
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

                var configCalls = Bicep.Core.Syntax.Visitors.SyntaxAggregator
                    .AggregateByType<FunctionCallSyntax>(stackParamsModel.SourceFile.ProgramSyntax)
                    .Where(fc => string.Equals(fc.Name.IdentifierName, LanguageConstants.ConfigKeyword, StringComparison.Ordinal) && fc.TypeArgument is not null);

                foreach (var call in configCalls)
                {
                    if (stackParamsModel.GetTypeInfo(call) is Bicep.Core.TypeSystem.Types.ObjectType objType)
                    {
                        if (!contractsByStack.TryGetValue(stack.SymbolicName, out var list))
                        {
                            contractsByStack[stack.SymbolicName] = list = [];
                        }

                        list.Add(objType);
                        foreach (var propName in objType.Properties.Keys)
                        {
                            referencedKeys.Add(propName);
                        }
                    }
                }
            }
        }

        foreach (var resource in snapshot.PredictedResources)
        {
            var stackName = resource.TryGetProperty("symbolicName", out var sn) ? sn.GetString() ?? "stack" : "stack";
            var labelsObj = resource.TryGetProperty("properties", out var props) &&
                props.TryGetProperty("body", out var body) &&
                body.TryGetProperty("labels", out var labelsEl)
                ? Newtonsoft.Json.Linq.JObject.Parse(labelsEl.GetRawText())
                : new Newtonsoft.Json.Linq.JObject();
            var targetLabels = Bicep.Core.Utils.Snapshots.OrchestrationConfigResolver.ParseLabels(labelsObj);

            var resolved = Bicep.Core.Utils.Snapshots.OrchestrationConfigResolver.Resolve(
                layers,
                namespaceName: string.Empty,
                targetLabels,
                $"component '{stackName}'");

            var baseName = System.Text.RegularExpressions.Regex.Replace(stackName, @"\[\d+\]", string.Empty);
            if (contractsByStack.TryGetValue(baseName, out var contracts))
            {
                foreach (var contract in contracts)
                {
                    foreach (var (propName, prop) in contract.Properties)
                    {
                        if (prop.Flags.HasFlag(Bicep.Core.TypeSystem.Types.TypePropertyFlags.Required) &&
                            resolved.Property(propName, StringComparison.OrdinalIgnoreCase) is null)
                        {
                            throw new CommandLineException(
                                $"Configuration for component '{stackName}' is missing required property '{propName}' (required by '{contract.Name}').");
                        }
                    }
                }
            }
        }

        if (referencedKeys.Count > 0)
        {
            var definedKeys = Bicep.Core.Utils.Snapshots.OrchestrationConfigResolver.CollectAllTopLevelKeys(layers);
            var unused = definedKeys.Where(k => !referencedKeys.Contains(k)).Order(StringComparer.Ordinal).ToArray();
            if (unused.Length > 0)
            {
                logger.LogWarning("Unused configuration key(s) not referenced by any component config<T>() contract: {Keys}", string.Join(", ", unused));
            }
        }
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

    private static async Task<JsonArray> BuildRulesAsync(
        Compilation compilation,
        string template,
        string parameters,
        CancellationToken cancellationToken)
    {
        var rulesArray = new JsonArray();
        if (!compilation.GetEntrypointSemanticModel().Root.TryGetBicepFileSemanticModelViaUsing().IsSuccess(out var model, out _) ||
            model is not SemanticModel orchestration ||
            orchestration.Root.RuleDeclarations.IsEmpty)
        {
            return rulesArray;
        }

        // Expand stacks so lambda selectors in rules (e.g. StagedRollout groups) can be evaluated against real stacks.
        var stackSnapshot = await SnapshotHelper.GetSnapshot(
            ResourceScope.Orchestrator,
            template,
            parameters,
            tenantId: null,
            managementGroupId: null,
            subscriptionId: null,
            resourceGroup: null,
            deploymentName: null,
            location: null,
            externalInputs: [],
            includeSymbolicNames: true,
            cancellationToken);
        if (stackSnapshot.Diagnostics.Length > 0)
        {
            throw new CommandLineException($"Failed to expand orchestration stacks for rule evaluation: {string.Join(Environment.NewLine, stackSnapshot.Diagnostics)}");
        }

        var stacksVariable = new JArray();
        foreach (var stack in stackSnapshot.PredictedResources)
        {
            var symbolicName = stack.GetProperty("symbolicName").GetString() ?? string.Empty;
            var body = stack.GetProperty("properties").GetProperty("body");
            var region = body.TryGetProperty("region", out var regionEl) ? regionEl.GetString() : null;
            var labels = body.TryGetProperty("labels", out var labelsEl)
                ? JToken.Parse(labelsEl.GetRawText())
                : new JObject();
            stacksVariable.Add(new JObject
            {
                ["name"] = symbolicName,
                ["region"] = region,
                ["labels"] = labels,
            });
        }

        var ruleTemplate = JObject.Parse(template);
        if (ruleTemplate["variables"] is not JObject variables)
        {
            variables = new JObject();
            ruleTemplate["variables"] = variables;
        }

        const string stacksVarName = "__bicepOrchestrationStacks";
        variables[stacksVarName] = stacksVariable;

        var syntheticResources = new JObject();
        ruleTemplate["resources"] = syntheticResources;

        var emitterContext = new EmitterContext(orchestration);
        var expressionBuilder = new ExpressionBuilder(emitterContext);
        var declaredOrder = new List<string>();

        foreach (var rule in orchestration.Root.RuleDeclarations)
        {
            var ruleType = rule.DeclaringRule.TypeString?.TryGetLiteralValue() ?? string.Empty;
            var converted = expressionBuilder.Convert(rule.DeclaringRule.Value);
            Expression? condition = null;
            Expression body = converted;
            if (converted is ConditionExpression cond)
            {
                condition = cond.Expression;
                body = cond.Body;
            }

            var bodyToken = EmitExpressionToJToken(body, emitterContext);
            RewriteSelectorLambdas(bodyToken, stacksVarName);

            var synthetic = new JObject
            {
                ["type"] = "Microsoft.Resources/orchestrationRules",
                ["apiVersion"] = "2026-01-01-preview",
                ["name"] = rule.Name,
                ["properties"] = new JObject
                {
                    ["ruleName"] = rule.Name,
                    ["ruleType"] = ruleType,
                    ["body"] = bodyToken,
                },
            };
            if (condition is not null)
            {
                synthetic["condition"] = EmitExpressionToJToken(condition, emitterContext);
            }

            syntheticResources[rule.Name] = synthetic;
            declaredOrder.Add(rule.Name);
        }

        var ruleSnapshot = await SnapshotHelper.GetSnapshot(
            ResourceScope.Orchestrator,
            ruleTemplate.ToString(),
            parameters,
            tenantId: null,
            managementGroupId: null,
            subscriptionId: null,
            resourceGroup: null,
            deploymentName: null,
            location: null,
            externalInputs: [],
            includeSymbolicNames: true,
            cancellationToken);
        if (ruleSnapshot.Diagnostics.Length > 0)
        {
            throw new CommandLineException($"Failed to evaluate orchestration rules: {string.Join(Environment.NewLine, ruleSnapshot.Diagnostics)}");
        }

        var resolvedByName = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var resource in ruleSnapshot.PredictedResources)
        {
            var props = resource.GetProperty("properties");
            var ruleName = props.GetProperty("ruleName").GetString() ?? string.Empty;
            var ruleType = props.GetProperty("ruleType").GetString() ?? string.Empty;
            var bodyNode = JsonNode.Parse(props.GetProperty("body").GetRawText()) ?? new JsonObject();
            NormalizeResolvedSelectors(bodyNode);

            resolvedByName[ruleName] = new JsonObject
            {
                ["name"] = ruleName,
                ["type"] = ruleType,
                ["properties"] = bodyNode,
            };
        }

        foreach (var name in declaredOrder)
        {
            if (resolvedByName.TryGetValue(name, out var resolved))
            {
                rulesArray.Add((JsonNode)resolved);
            }
        }

        return rulesArray;
    }

    private static JToken EmitExpressionToJToken(Expression expression, EmitterContext context)
    {
        var sb = new System.Text.StringBuilder();
        using var stringWriter = new StringWriter(sb);
        using var jsonWriter = new PositionTrackingJsonTextWriter(stringWriter);
        var emitter = new ExpressionEmitter(jsonWriter, context);
        emitter.EmitExpression(expression);
        jsonWriter.Flush();
        return JToken.Parse(sb.ToString());
    }

    private static void RewriteSelectorLambdas(JToken token, string stacksVarName)
    {
        switch (token)
        {
            case JObject obj:
                foreach (var prop in obj.Properties().ToList())
                {
                    if (string.Equals(prop.Name, "selector", StringComparison.Ordinal) &&
                        prop.Value is JValue { Type: JTokenType.String } val &&
                        val.Value<string>() is { } text &&
                        text.StartsWith("[lambda(", StringComparison.Ordinal) &&
                        text.EndsWith(']'))
                    {
                        var innerLambda = text[1..^1];
                        prop.Value = new JValue($"[filter(variables('{stacksVarName}'), {innerLambda})]");
                    }
                    else
                    {
                        RewriteSelectorLambdas(prop.Value, stacksVarName);
                    }
                }
                break;

            case JArray arr:
                foreach (var item in arr)
                {
                    RewriteSelectorLambdas(item, stacksVarName);
                }
                break;
        }
    }

    private static void NormalizeResolvedSelectors(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj.TryGetPropertyValue("selector", out var selectorNode) &&
                    selectorNode is JsonArray matchedStacks &&
                    matchedStacks.All(item => item is JsonObject stackObj && stackObj.ContainsKey("name")))
                {
                    var stacks = new JsonArray();
                    var regions = new JsonArray();
                    var seenRegions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var item in matchedStacks)
                    {
                        if (item is not JsonObject stackObj)
                        {
                            continue;
                        }

                        if (stackObj["name"]?.GetValue<string>() is { Length: > 0 } stackName)
                        {
                            stacks.Add((JsonNode?)JsonValue.Create(stackName));
                        }

                        if (stackObj["region"]?.GetValue<string>() is { Length: > 0 } regionName &&
                            seenRegions.Add(regionName))
                        {
                            regions.Add((JsonNode?)JsonValue.Create(regionName));
                        }
                    }

                    obj.Remove("selector");
                    obj["stacks"] = stacks;
                    obj["regions"] = regions;
                }

                foreach (var kvp in obj.ToList())
                {
                    if (kvp.Value is not null)
                    {
                        NormalizeResolvedSelectors(kvp.Value);
                    }
                }
                break;

            case JsonArray arr:
                foreach (var item in arr)
                {
                    if (item is not null)
                    {
                        NormalizeResolvedSelectors(item);
                    }
                }
                break;
        }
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
