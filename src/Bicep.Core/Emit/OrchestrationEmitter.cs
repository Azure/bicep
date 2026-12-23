// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Deployments.Core.Exceptions;
using Bicep.Core.Diagnostics;
using Bicep.Core.Exceptions;
using Bicep.Core.Extensions;
using Bicep.Core.Intermediate;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Emit;

public sealed class OrchestrationDiagnosticException(SemanticModel model, Diagnostic diagnostic) : BicepException(diagnostic.Message)
{
    public SemanticModel Model { get; } = model;
    public Diagnostic Diagnostic { get; } = diagnostic;
}

public static class OrchestrationEmitter
{
    public static (JObject Template, string Parameters, JArray Rules) Emit(Compilation compilation)
    {
        var parameters = compilation.GetEntrypointSemanticModel();
        if (parameters.Root.TryGetBicepFileSemanticModelViaUsing().TryUnwrap() is not SemanticModel { TargetScope: ResourceScope.Orchestrator } model)
        {
            throw new BicepException("Expected a parameter file targeting an orchestration.");
        }
        using var writer = new StringWriter();
        if (new ParametersEmitter(parameters).Emit(writer).Status != EmitStatus.Succeeded)
        {
            throw new BicepException("Failed to emit orchestration parameters.");
        }
        try
        {
            var evaluator = new OrchestrationEvaluator(model, parameters);
            var template = new JObject { ["kind"] = "orchestration" };
            var rules = evaluator.EmitTopology(model, template);
            var children = new JObject();
            foreach (var stack in model.Root.AllStackDeclarations)
            {
                if (stack.TryGetSemanticModel().TryUnwrap() is not SemanticModel child)
                {
                    throw new BicepException($"Missing child parameters for '{stack.SymbolicName}'.");
                }
                using var childWriter = new StringWriter();
                if (new ParametersEmitter(child).Emit(childWriter).Status != EmitStatus.Succeeded)
                {
                    throw new BicepException($"Cannot emit parameters for '{stack.SymbolicName}'.");
                }
                var artifact = new JObject
                {
                    ["parameters"] = childWriter.ToString(),
                    ["sourceUri"] = child.SourceFile.FileHandle.Uri.ToUriString(),
                };
                if (child.Root.TryGetBicepFileSemanticModelViaUsing().TryUnwrap() is SemanticModel deployment)
                {
                    using var text = new StringWriter();
                    using var json = new SourceAwareJsonTextWriter(text, deployment.SourceFile);
                    TemplateWriterFactory.CreateTemplateWriter(deployment).Write(json);
                    json.Flush();
                    artifact["template"] = text.ToString();
                }
                children.Add(stack.SymbolicName, artifact);
            }
            template["children"] = children;
            return (template, writer.ToString(), rules);
        }
        catch (ExpressionException ex)
        {
            throw new BicepException("Could not evaluate the orchestration. Check its parameters, labels and loop expressions.", ex);
        }
    }
}

internal sealed partial class OrchestrationEvaluator
{
    private void ValidateRollout(SemanticModel model, RuleSymbol rule, JToken properties)
    {
        var syntax = rule.DeclaringRule;
        var body = (syntax.Value is IfConditionSyntax condition ? condition.Body : syntax.Value) as ObjectSyntax;
        var groups = body?.TryGetPropertyByName("groups")?.Value;
        OrchestrationDiagnosticException Invalid(SyntaxBase? source, string reason) =>
            new(model, DiagnosticBuilder.ForPosition(source ?? syntax.Name).InvalidRollout(rule.Name, reason));

        const string waitKey = "minimumWaitTimeBetweenBatches";
        if (properties[waitKey] is { } wait)
        {
            var source = body?.TryGetPropertyByName(waitKey)?.Value;
            TimeSpan duration;
            try
            {
                duration = wait is JValue { Value: string text } ? System.Xml.XmlConvert.ToTimeSpan(text) : TimeSpan.MinValue;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw Invalid(source, $"{waitKey} must be an ISO-8601 duration such as 'PT1H'.");
            }
            if (duration < TimeSpan.Zero)
            {
                throw Invalid(source, $"{waitKey} must be a non-negative ISO-8601 duration.");
            }
            if (syntax.RolloutTarget is not null && duration != TimeSpan.Zero)
            {
                throw Invalid(source, $"Scoped rollouts do not support nonzero {waitKey}.");
            }
        }
        if (properties["groups"] is not JArray stages)
        {
            throw Invalid(groups, "Expected a groups array.");
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unmatched = syntax.RolloutTarget is null ? null :
            variables[SelectorStacks].Select(item => item.Value<string>("name")).ToHashSet(StringComparer.Ordinal);
        var items = (groups as ArraySyntax)?.Items.ToArray();
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = (groups is ForSyntax loop ? loop.Body : items?.ElementAtOrDefault(i)?.Value) as ObjectSyntax;
            SyntaxBase? Source(string key) => stage?.TryGetPropertyByName(key)?.Value ?? stage ?? groups;
            if (stages[i] is not JObject group)
            {
                throw Invalid(groups, $"groups[{i}] must be an object.");
            }
            if (group["order"] is { } order && (order.Type != JTokenType.Integer || !int.TryParse(order.ToString(), out var number) || number < 0))
            {
                throw Invalid(Source("order"), $"groups[{i}].order must be a non-negative integer.");
            }
            if (group["name"] is { } name)
            {
                if (name is not JValue { Value: string text } || string.IsNullOrWhiteSpace(text))
                {
                    throw Invalid(Source("name"), $"groups[{i}].name must be a non-empty string.");
                }
                if (!names.Add(text))
                {
                    throw Invalid(Source("name"), $"Duplicate stage name at groups[{i}].name.");
                }
            }
            if (unmatched is not null)
            {
                if (group["selector"] is not JArray selected)
                {
                    throw Invalid(Source("selector"), $"groups[{i}] requires a selector lambda.");
                }
                var instances = new JArray();
                foreach (var match in selected)
                {
                    if (match is not JObject instance || instance.Value<string>("name") is not { } instanceName || !unmatched.Remove(instanceName))
                    {
                        throw Invalid(Source("selector"), $"Each group instance must match exactly one stage. Check groups[{i}].");
                    }
                    instances.Add(instanceName);
                }
                group.Remove("selector");
                group["instances"] = instances;
            }
            else if (group["selector"] is not (JArray or JObject) &&
                (group["selector"] is not null || (group["regions"] is not JArray && group["stacks"] is not JArray)))
            {
                throw Invalid(Source("selector"), $"groups[{i}] requires a selector, regions or stacks.");
            }
        }
        if (unmatched is { Count: > 0 })
        {
            throw Invalid(groups, $"Group '{unmatched.First()}' does not match any stage.");
        }
    }

    internal JArray EmitTopology(SemanticModel model, JObject template)
    {
        var instances = EvaluateTopology(model, template);
        var imports = new JObject();
        foreach (var symbol in model.Root.ExtensionDeclarations)
        {
            if (converter.ConvertToIntermediateExpression(symbol.DeclaringSyntax) is ExtensionExpression extension)
            {
                var entry = new JObject { ["provider"] = extension.Settings.TemplateExtensionName, ["version"] = extension.Settings.TemplateExtensionVersion };
                if (extension.Config is not null)
                {
                    entry["config"] = EvaluateValue(extension.Config);
                }
                imports.Add(extension.Name, entry);
            }
        }
        template["imports"] = imports;
        var rules = new JArray();
        foreach (var rule in model.Root.RuleDeclarations)
        {
            var expression = converter.ConvertToIntermediateExpression(rule.DeclaringRule.Value);
            if (expression is ConditionExpression conditional)
            {
                if (!EvaluateValue(conditional.Expression).Value<bool>())
                {
                    continue;
                }
                expression = conditional.Body;
            }
            var target = rule.DeclaringRule.RolloutTarget is { } syntax ? model.GetSymbolInfo(syntax) as GroupSymbol : null;
            if (target is not null)
            {
                IEnumerable<JToken> parents = [template];
                foreach (var segment in target.SymbolicName.Split("::"))
                {
                    parents = parents.SelectMany(parent => parent["groups"]?.Children() ?? [])
                        .Where(group => group.Value<string>("name") == segment);
                }
                var identities = new Dictionary<JToken, HashSet<JToken>>();
                var targets = parents.ToArray();
                foreach (var group in targets.OfType<JObject>())
                {
                    if (group.Parent is not JArray siblings || group["labels"] is not JObject { Count: > 0 } labels)
                    {
                        continue;
                    }
                    if (!identities.TryGetValue(siblings, out var seen))
                    {
                        seen = new(JToken.EqualityComparer);
                        identities.Add(siblings, seen);
                    }
                    if (!seen.Add(labels))
                    {
                        throw new OrchestrationDiagnosticException(model, DiagnosticBuilder.ForPosition(target.DeclaringGroup.Name)
                            .InvalidRollout(rule.Name, $"Duplicate labels for sibling instances of '{target.SymbolicName}'."));
                    }
                }
                variables[SelectorStacks] = new JArray(targets.Select(group => new JObject
                {
                    ["name"] = group["symbolicName"], ["labels"] = group["labels"],
                }));
            }
            else
            {
                SetSelectorInstances(instances);
            }
            JToken properties;
            try
            {
                properties = EvaluateValue(new SelectorRewriter().Apply(expression));
            }
            catch (ExpressionException) when (IsRollout(rule))
            {
                var labels = variables[SelectorStacks].Select(item => item["labels"]).OfType<JObject>()
                    .SelectMany(obj => obj.Properties()).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var access in SyntaxAggregator.AggregateByType<PropertyAccessSyntax>(rule.DeclaringRule.Value))
                {
                    if (access is { IsSafeAccess: false, BaseExpression: PropertyAccessSyntax { PropertyName.IdentifierName: "labels" } } &&
                        !labels.Contains(access.PropertyName.IdentifierName) &&
                        SpellChecker.GetSpellingSuggestion(access.PropertyName.IdentifierName, labels) is { } suggestion)
                    {
                        throw new OrchestrationDiagnosticException(model, DiagnosticBuilder.ForPosition(access.PropertyName)
                            .OrchestrationNameSuggestion("selector label", access.PropertyName.IdentifierName, suggestion));
                    }
                }
                throw new OrchestrationDiagnosticException(model, DiagnosticBuilder.ForPosition(rule.DeclaringRule.Value)
                    .InvalidRollout(rule.Name, "Could not evaluate the rule. Check the stage expressions and selector labels."));
            }
            if (IsRollout(rule))
            {
                ValidateRollout(model, rule, properties);
            }
            foreach (var selector in properties.SelectTokens("$..selector").OfType<JArray>().ToArray())
            {
                if (selector.Parent is JProperty { Parent: JObject group } property && selector.All(item => item is JObject obj && obj.ContainsKey("name")))
                {
                    group["stacks"] = new JArray(selector.Select(item => item["name"]));
                    group["regions"] = new JArray(selector.Select(item => item.Value<string>("region"))
                        .Where(region => !string.IsNullOrEmpty(region)).Distinct(StringComparer.OrdinalIgnoreCase));
                    property.Remove();
                }
            }
            rules.Add(new JObject
            {
                ["name"] = rule.Name, ["type"] = rule.DeclaringRule.TypeString?.TryGetLiteralValue(), ["properties"] = properties,
            });
        }
        return rules;
    }
}
