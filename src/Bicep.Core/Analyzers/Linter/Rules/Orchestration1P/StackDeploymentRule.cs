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
using Bicep.Core.Utils.Snapshots;
using Newtonsoft.Json.Linq;
using static Bicep.Core.Analyzers.Linter.Rules.Orchestration1P.OrchestrationEvaluator;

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
            if (evaluator.Read(config, "mode") is { } mode && mode != "stack")
            {
                yield return CreateDiagnostic(diagnosticLevel, span, string.Format(CoreResources.StackDeploymentMode, instance.Name));
                continue;
            }
            if (evaluator.Read(config, "scope") is { } scope && !IsDeploymentScope(scope))
            {
                yield return CreateDiagnostic(diagnosticLevel, span, string.Format(CoreResources.StackDeploymentScope, instance.Name));
            }
            if (evaluator.Read(config, "name") is { Length: > 0 } name && !names.TryAdd(name, instance.Name))
            {
                yield return CreateDiagnostic(diagnosticLevel, span, string.Format(CoreResources.StackDeploymentDuplicate, names[name], instance.Name));
            }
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
                OnGetVariable = (name, _) => values.GetValueOrDefault(name) ?? throw new ExpressionException("Unknown stack setting."),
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
            return new SynthesizedVariableReferenceExpression(expression.SourceSyntax, key);
        }

        private JObject? ResolveConfig(JObject? labels) => labels is null || layers is null ? null :
            OrchestrationConfigResolver.Resolve(layers, "", OrchestrationConfigResolver.ParseLabels(labels), instance.Name);
    }
}
