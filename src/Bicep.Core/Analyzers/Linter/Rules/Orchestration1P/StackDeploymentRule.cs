// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Core;
using Azure.Deployments.Core.Exceptions;
using Azure.Deployments.Templates.Expressions;
using Azure.Deployments.Templates.Extensions;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Exceptions;
using Bicep.Core.Intermediate;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Core.Utils.Snapshots;
using Newtonsoft.Json.Linq;
using static Bicep.Core.Emit.OrchestrationEvaluator;

namespace Bicep.Core.Analyzers.Linter.Rules.Orchestration1P;

public sealed class StackDeploymentRule : LinterRuleBase
{
    public new const string Code = "stack-deployment";

    public StackDeploymentRule() : base(Code, CoreResources.StackDeploymentDescription, LinterRuleCategory.Orchestration)
    { }

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.Orchestration1pEnabled || TryGetTopology(model) is not { } topology)
        {
            yield break;
        }

        var layers = (model.EmitLimitationInfo.Configurations ?? []).Select(layer =>
            new OrchestrationConfigResolver.ConfigLayer(
                layer.Value<string>("source") ?? "config", layer.Value<string>("namespace") ?? "",
                OrchestrationConfigResolver.ParseLabels(layer["labels"] as JObject), layer["values"] as JObject ?? new JObject())).ToArray();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var scopeErrors = new Dictionary<(string Path, TextSpan Span), List<string>>();
        var reportedLabels = new HashSet<TextSpan>();
        foreach (var instance in topology.Instances)
        {
            if (instance.Stack.TryGetSemanticModel().TryUnwrap() is not SemanticModel child)
            {
                continue;
            }

            var span = instance.Input?.Span ?? model.Root.UsingDeclarationSyntax?.Path.Span ?? instance.Stack.DeclaringStack.Path.Span;
            if (child.Root.UsingDeclarationSyntax?.Config is null)
            {
                yield return CreateDiagnostic(diagnosticLevel, span, string.Format(CoreResources.StackDeploymentMode, instance.Name));
                continue;
            }

            if (child.EmitLimitationInfo.UsingConfig?.Expression is not ObjectExpression config)
            {
                continue;
            }

            var evaluator = new SettingsEvaluator(child, instance, model.SourceFile is BicepParamFile ? layers : null);
            if (evaluator.Read(config, "scope") is { } scope && !IsDeploymentScope(scope))
            {
                if (evaluator.GetInvalidSubscription(scope) is { } cause)
                {
                    var declaration = model.Root.ConfigDeclarations.FirstOrDefault(c => c.Name == cause.Source)?.DeclaringConfig;
                    var values = declaration?.TryGetBody()?.TryGetPropertyByName("values")?.Value as ObjectSyntax;
                    var source = values?.TryGetPropertyByName(cause.Path)?.Value.Span ?? declaration?.Name.Span ?? span;
                    if (!scopeErrors.TryGetValue((cause.Path, source), out var affected))
                    {
                        scopeErrors.Add((cause.Path, source), affected = []);
                    }
                    affected.Add(instance.Name);
                }
                else
                {
                    yield return CreateDiagnostic(diagnosticLevel, span, string.Format(CoreResources.StackDeploymentScope, instance.Name));
                }
            }
            else if (evaluator.MissingConfigPath is { } path)
            {
                if (OrchestrationConfigResolver.FindLabelTypo(model, layers, OrchestrationConfigResolver.ParseLabels(instance.Labels), path) is { } typo)
                {
                    if (reportedLabels.Add(typo.Span))
                    {
                        yield return CreateDiagnostic(diagnosticLevel, typo.Span, typo.Message);
                    }
                }
                else
                {
                    yield return CreateDiagnostic(diagnosticLevel, span, string.Format(CoreResources.StackDeploymentMissingConfig, instance.Name, path));
                }
            }
            if (evaluator.Read(config, "mode") != "deployment" &&
                evaluator.Read(config, "name") is { Length: > 0 } name && !names.TryAdd(name, instance.Name))
            {
                yield return CreateDiagnostic(diagnosticLevel, span, string.Format(CoreResources.StackDeploymentDuplicate, names[name], instance.Name));
            }
        }
        foreach (var (cause, affected) in scopeErrors)
        {
            yield return CreateDiagnostic(diagnosticLevel, cause.Span, string.Format(CoreResources.StackDeploymentSubscription,
                cause.Path, string.Join(", ", affected)));
        }
    }

    private static bool IsDeploymentScope(string scope)
    {
        if (scope == "/")
        {
            return true;
        }
        if (!ResourceIdentifier.TryParse(scope, out var id) || id is null || string.IsNullOrWhiteSpace(id.Name))
        {
            return false;
        }
        if (id.SubscriptionId is { } subscription)
        {
            var expected = $"/subscriptions/{subscription}";
            if (id.ResourceGroupName is { } group)
            {
                expected += $"/resourceGroups/{group}";
            }
            return Guid.TryParse(subscription, out _) && scope.Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        return scope.Equals($"/providers/Microsoft.Management/managementGroups/{id.Name}", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SettingsEvaluator(SemanticModel child, Instance instance, OrchestrationConfigResolver.ConfigLayer[]? layers)
        : ExpressionRewriteVisitor
    {
        private readonly ExpressionConverter converter = new(new EmitterContext(child));
        private readonly Dictionary<string, JToken> values = new();
        private readonly Dictionary<string, string> configPaths = new();
        private readonly HashSet<string> reads = new();
        private readonly Dictionary<string, string> sources = new(StringComparer.OrdinalIgnoreCase);

        public (string Path, string Source)? GetInvalidSubscription(string scope)
        {
            if (scope.Split('/') is ["", var segment, var id, ..] &&
                segment.Equals("subscriptions", StringComparison.OrdinalIgnoreCase) && !Guid.TryParse(id, out _))
            {
                foreach (var key in reads)
                {
                    if (values[key] is JValue { Value: string value } && value == id &&
                        sources.TryGetValue(configPaths[key], out var source))
                    {
                        return (configPaths[key], source);
                    }
                }
            }
            return null;
        }

        public string? MissingConfigPath { get; private set; }

        public string? Read(ObjectExpression config, string key)
        {
            if (config.Properties.FirstOrDefault(p => p.HasKeyText(key)) is not { } property)
            {
                return null;
            }
            try
            {
                return Evaluate(property.Value) is JValue { Value: string text } ? text : string.Empty;
            }
            catch (ExpressionException)
            {
                // Defer just this property when a required value isn't available while editing.
                return null;
            }
            catch (BicepException)
            {
                // Ambiguous configuration is diagnosed by the configuration resolver during expansion.
                return null;
            }
        }

        private JToken Evaluate(Expression expression)
        {
            var context = new TemplateExpressionEvaluationHelper
            {
                OnGetVariable = (name, _) =>
                {
                    if (values.TryGetValue(name, out var value))
                    {
                        if (configPaths.ContainsKey(name))
                        {
                            reads.Add(name);
                        }
                        return value;
                    }
                    MissingConfigPath = configPaths.GetValueOrDefault(name);
                    throw new ExpressionException("Unknown stack setting.");
                },
            };
            return converter.ConvertExpression(Replace(expression)).EvaluateExpression(context.EvaluationContext);
        }

        public override Expression ReplaceVariableReferenceExpression(VariableReferenceExpression expression)
        {
            var value = converter.ConvertToIntermediateExpression(expression.Variable.DeclaringVariable.Value);
            if (value is ForLoopExpression)
            {
                throw new ExpressionException("Loop values require parameter expansion.");
            }
            return Replace(value);
        }

        public override Expression ReplacePropertyAccessExpression(PropertyAccessExpression expression) =>
            ResolveAccess(base.ReplacePropertyAccessExpression(expression));

        public override Expression ReplaceArrayAccessExpression(ArrayAccessExpression expression) =>
            ResolveAccess(base.ReplaceArrayAccessExpression(expression));

        private Expression ResolveAccess(Expression expression)
        {
            if (expression is not AccessExpression { Base: SynthesizedVariableReferenceExpression variable } access ||
                access.Flags.HasFlag(AccessExpressionFlags.SafeAccess) ||
                !configPaths.TryGetValue(variable.Name, out var path) || !values.TryGetValue(variable.Name, out var parent))
            {
                return expression;
            }

            JToken? value;
            switch (access.Access)
            {
                case StringLiteralExpression property:
                    path = path.Length == 0 ? property.Value : $"{path}.{property.Value}";
                    value = (parent as JObject)?.GetValue(property.Value, StringComparison.OrdinalIgnoreCase);
                    break;
                case IntegerLiteralExpression index:
                    path = $"{path}[{index.Value}]";
                    value = parent is JArray array && index.Value >= 0 && index.Value < array.Count ? array[(int)index.Value] : null;
                    break;
                default:
                    return expression;
            }

            // Only diagnose a missing path when evaluation actually reads it (e.g. the selected branch of a conditional).
            var key = $"$config{configPaths.Count}";
            configPaths.Add(key, path);
            if (value is not null)
            {
                values.Add(key, value);
            }
            return new SynthesizedVariableReferenceExpression(expression.SourceSyntax, key);
        }

        public override Expression ReplaceFunctionCallExpression(FunctionCallExpression expression)
        {
            if (expression.Name != LanguageConstants.ExternalInputBicepFunctionName)
            {
                return base.ReplaceFunctionCallExpression(expression);
            }

            var value = expression.Parameters switch
            {
                [StringLiteralExpression { Value: "orchestration.labels" }] => instance.Labels,
                [StringLiteralExpression { Value: "stack.setting" }, StringLiteralExpression setting] => instance.Inputs?[setting.Value],
                [StringLiteralExpression { Value: "orchestration.config" }, ..] when layers is not null =>
                    ResolveConfig(expression.Parameters.Length == 1 ? instance.Labels : Evaluate(expression.Parameters[1]) as JObject),
                _ => null,
            };
            var key = $"$input{values.Count}";
            values.Add(key, value ?? throw new ExpressionException("Unresolved stack input."));
            if (expression.Parameters is [StringLiteralExpression { Value: "orchestration.config" }, ..])
            {
                configPaths.Add(key, "");
            }
            return new SynthesizedVariableReferenceExpression(expression.SourceSyntax, key);
        }

        private JObject? ResolveConfig(JObject? labels) => labels is null || layers is null ? null :
            OrchestrationConfigResolver.Resolve(layers, "", OrchestrationConfigResolver.ParseLabels(labels), instance.Name,
                (path, source) => sources[path] = source.Split('[')[0]);
    }
}
