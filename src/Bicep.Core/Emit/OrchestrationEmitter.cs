// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Deployments.Core.Exceptions;
using Bicep.Core.Exceptions;
using Bicep.Core.Extensions;
using Bicep.Core.Intermediate;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Emit;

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
        SetSelectorInstances(instances);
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
            var properties = EvaluateValue(new SelectorRewriter().Apply(expression));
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
