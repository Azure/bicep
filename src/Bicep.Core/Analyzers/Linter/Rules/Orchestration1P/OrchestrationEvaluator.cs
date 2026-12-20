// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Azure.Deployments.Core.Exceptions;
using Azure.Deployments.Templates.Expressions;
using Azure.Deployments.Templates.Extensions;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Intermediate;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Analyzers.Linter.Rules.Orchestration1P;

internal sealed class OrchestrationEvaluator
{
    internal record Instance(StackSymbol Stack, int Index, string? Region, SyntaxBase? Input, JObject? Labels, JObject? Inputs, ImmutableArray<string> Dependencies, ImmutableArray<string> Collections)
    {
        public string Name => Stack.IsCollection ? $"{Stack.SymbolicName}[{Index}]" : Stack.SymbolicName;
    }

    internal record DependencyGraph(ImmutableArray<Instance> Regional, ImmutableArray<Instance> PostRegional);

    internal record Topology(ImmutableArray<Instance> Instances, DependencyGraph? Graph, JArray? Groups, SyntaxBase StageInput);

    private static readonly ConditionalWeakTable<SemanticModel, Lazy<Topology>> Cache = new();
    private const string SelectorStacks = "$selectorStacks";

    public static Topology? TryGetTopology(SemanticModel model)
    {
        if (model.SourceFile is BicepFile)
        {
            if (model.TargetScope != ResourceScope.Orchestrator || !model.Root.ParameterDeclarations.IsEmpty ||
                !model.Root.AllStackDeclarations.Any() ||
                model.HasParsingErrors() || model.TypeManager.GetAllDiagnostics().Any(d => d.IsError()) ||
                model.EmitLimitationInfo.Diagnostics.Any(d => d.IsError()))
            {
                return null;
            }

            return Cache.GetValue(model, source => new(() =>
                new OrchestrationEvaluator(source, source).Expand(source, source.Root.Syntax))).Value;
        }

        if (model.SourceFile is not BicepParamFile ||
            model.Root.TryGetBicepFileSemanticModelViaUsing().TryUnwrap() is not SemanticModel { TargetScope: ResourceScope.Orchestrator } orchestration ||
            orchestration.HasErrors() || model.Root.UsingDeclarationSyntax is not { } usingSyntax)
        {
            return null;
        }

        return Cache.GetValue(model, parameters => new(() =>
        {
            // Constant graph diagnostics belong to the source file, not its parameter file.
            if (orchestration.Features.Orchestration1pEnabled && TryGetTopology(orchestration) is { } constant)
            {
                return new(constant.Instances, null, null, usingSyntax.Path);
            }

            return new OrchestrationEvaluator(orchestration, parameters).Expand(orchestration, usingSyntax.Path);
        })).Value;
    }

    private static bool IsRollout(RuleSymbol rule) => rule.DeclaringRule.TypeString?.TryGetLiteralValue() == "StagedRollout";

    private readonly ExpressionConverter converter;
    private readonly TemplateExpressionEvaluationHelper context;
    private readonly Dictionary<string, JToken> variables = new(LanguageConstants.IdentifierComparer);
    private SyntaxBase? input;
    private bool incomplete;

    private OrchestrationEvaluator(SemanticModel orchestration, SemanticModel parameters)
    {
        converter = new(new EmitterContext(orchestration));
        context = new()
        {
            OnGetParameter = (name, _) =>
            {
                var assignment = parameters.Root.ParameterAssignments.FirstOrDefault(p => p.Name == name);
                if (assignment is not null)
                {
                    input ??= assignment.DeclaringParameterAssignment.Value;
                    return parameters.EmitLimitationInfo.ParameterAssignments.GetValueOrDefault(assignment)?.Value
                        ?? throw new ExpressionException("Unknown orchestration parameter value.");
                }

                var parameter = orchestration.Root.ParameterDeclarations.FirstOrDefault(p => p.Name == name);
                return parameter?.DeclaringParameter.Modifier is ParameterDefaultValueSyntax defaultValue
                    ? EvaluateValue(converter.ConvertToIntermediateExpression(defaultValue.DefaultValue))
                    : throw new ExpressionException("Missing orchestration parameter.");
            },
            OnGetVariable = (name, _) =>
            {
                if (!variables.TryGetValue(name, out var value))
                {
                    var variable = orchestration.Root.VariableDeclarations.FirstOrDefault(v => v.Name == name)
                        ?? throw new ExpressionException("Unknown orchestration variable.");
                    value = EvaluateValue(converter.ConvertToIntermediateExpression(variable.DeclaringVariable.Value));
                    variables.Add(name, value);
                }

                return value;
            },
        };
    }

    private Topology Expand(SemanticModel orchestration, SyntaxBase fallback)
    {
        var rollout = orchestration.Root.RuleDeclarations.FirstOrDefault(IsRollout);
        var instances = orchestration.Root.AllStackDeclarations.SelectMany(Evaluate).ToImmutableArray();
        var graph = incomplete || instances.Any(i => string.IsNullOrWhiteSpace(i.Region)) ? null : Classify(instances);
        if (rollout is null || graph is null || instances.Any(i => i.Labels is null))
        {
            return new(instances, graph, null, fallback);
        }

        var body = converter.ConvertToIntermediateExpression(rollout.DeclaringRule.Value);
        if (body is ConditionExpression conditional)
        {
            if (TryEvaluate(conditional.Expression) is not JValue { Value: true })
            {
                return new(instances, graph, null, fallback);
            }
            body = conditional.Body;
        }

        if (body is not ObjectExpression obj || obj.Properties.FirstOrDefault(p => p.HasKeyText("groups"))?.Value is not { } groups)
        {
            return new(instances, graph, null, fallback);
        }

        variables[SelectorStacks] = new JArray(instances.Select(i => new JObject
        {
            ["name"] = i.Name, ["region"] = i.Region, ["labels"] = i.Labels,
        }));
        input = null;
        if (fallback == orchestration.Root.Syntax)
        {
            fallback = groups.SourceSyntax ?? fallback;
        }
        var evaluated = TryEvaluate(new SelectorRewriter().Apply(groups)) as JArray;
        return new(instances, graph, evaluated, input ?? fallback);
    }

    private static DependencyGraph? Classify(ImmutableArray<Instance> instances)
    {
        var active = instances.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var collections = instances.ToLookup(s => s.Stack.SymbolicName, s => s.Name, StringComparer.Ordinal);
        var stacks = instances.Select(s => s with
        {
            // Conditional prerequisites contribute only their active instances.
            Dependencies = [.. s.Dependencies.Where(active.ContainsKey)
                .Concat(s.Collections.SelectMany(name => collections[name])).Distinct(StringComparer.Ordinal)],
        }).ToArray();
        var pending = stacks.ToDictionary(s => s.Name, s => s.Dependencies.Length, StringComparer.Ordinal);
        var dependents = stacks.SelectMany(s => s.Dependencies.Select(d => (Dependency: d, Stack: s)))
            .ToLookup(pair => pair.Dependency, pair => pair.Stack, StringComparer.Ordinal);
        var ready = new Queue<Instance>(stacks.Where(s => s.Dependencies.IsEmpty));
        var regional = ImmutableArray.CreateBuilder<Instance>();
        var postRegional = ImmutableArray.CreateBuilder<Instance>();
        var afterBarrier = new HashSet<string>(StringComparer.Ordinal);
        while (ready.TryDequeue(out var stack))
        {
            if (!stack.Collections.IsEmpty || stack.Dependencies.Any(d =>
                afterBarrier.Contains(d) || !StringComparer.OrdinalIgnoreCase.Equals(active[d].Region, stack.Region)))
            {
                afterBarrier.Add(stack.Name);
                postRegional.Add(stack);
            }
            else
            {
                regional.Add(stack);
            }

            foreach (var dependent in dependents[stack.Name])
            {
                if (--pending[dependent.Name] == 0)
                {
                    ready.Enqueue(dependent);
                }
            }
        }
        return regional.Count + postRegional.Count == stacks.Length ? new(regional.ToImmutable(), postRegional.ToImmutable()) : null;
    }

    // Match orchestration build: a selector lambda filters the expanded stack objects.
    private sealed class SelectorRewriter : ExpressionRewriteVisitor
    {
        public Expression Apply(Expression expression) => Replace(expression);

        public override Expression ReplaceObjectPropertyExpression(ObjectPropertyExpression expression) =>
            expression.HasKeyText("selector") && expression.Value is LambdaExpression lambda
                ? expression with { Value = new FunctionCallExpression(null, "filter", [new SynthesizedVariableReferenceExpression(null, SelectorStacks), lambda]) }
                : base.ReplaceObjectPropertyExpression(expression);
    }

    private IEnumerable<Instance> Evaluate(StackSymbol stack)
    {
        // Use the emitter's combined group/stack loop and condition, without emitting child templates.
        if (converter.ConvertToIntermediateExpression(stack.DeclaringStack) is not DeclaredStackExpression declaration)
        {
            yield break;
        }

        var loop = declaration.Body as ForLoopExpression;
        var body = loop?.Body ?? declaration.Body;
        var condition = body as ConditionExpression;
        if ((condition?.Body ?? body) is not ObjectExpression properties)
        {
            yield break;
        }

        var region = properties.Properties.FirstOrDefault(p => p.HasKeyText("region"))?.Value;
        input = null;
        var count = 1;
        if (loop is not null)
        {
            if (TryEvaluate(loop.Expression) is not JArray items)
            {
                incomplete = true;
                yield break;
            }
            count = items.Count;
        }

        var source = input;
        var elements = source is ArraySyntax array && loop?.Expression is ParametersReferenceExpression
            ? array.Items.ToArray() : [];
        for (var i = 0; i < count; i++)
        {
            var index = new LoopIndex(i);
            if (condition is not null)
            {
                var active = TryEvaluate(index.Apply(condition.Expression));
                if (active is not JValue { Value: true })
                {
                    incomplete |= active is not JValue { Value: false };
                    continue;
                }
            }

            input = elements.ElementAtOrDefault(i)?.Value ?? source;
            var value = region is null ? JValue.CreateNull() : TryEvaluate(index.Apply(region));
            // Unknown regions still belong to active stacks. Reserve null for deferred region checks.
            var resolvedRegion = value is null ? null : value.Type == JTokenType.String ? value.Value<string>() : string.Empty;
            var regionInput = input;
            JObject? EvaluateObject(string key) => properties.Properties.FirstOrDefault(p => p.HasKeyText(key)) is { } property
                ? TryEvaluate(index.Apply(property.Value)) as JObject : new JObject();

            var labels = EvaluateObject("labels");
            var inputs = EvaluateObject("inputs");
            var dependencies = ImmutableArray.CreateBuilder<string>();
            var collections = ImmutableArray.CreateBuilder<string>();
            foreach (var reference in declaration.DependsOn.Select(d => d.Reference).OfType<StackReferenceExpression>())
            {
                var name = reference.Stack.SymbolicName;
                if (!reference.Stack.IsCollection)
                {
                    dependencies.Add(name);
                }
                else if (reference.IndexContext is null)
                {
                    collections.Add(name);
                }
                else if (TryEvaluate(index.Apply(reference.IndexContext.Index)) is JValue { Type: JTokenType.Integer } target)
                {
                    dependencies.Add($"{name}[{target}]");
                }
                else
                {
                    incomplete = true;
                }
            }
            yield return new(stack, i, resolvedRegion,
                regionInput, labels, inputs, dependencies.ToImmutable(), collections.ToImmutable());
        }
    }

    private JToken EvaluateValue(Expression expression)
    {
        if (expression is ForLoopExpression loop)
        {
            if (EvaluateValue(loop.Expression) is not JArray items)
            {
                throw new ExpressionException("Expected an array for the loop source.");
            }

            var values = new JArray();
            for (var i = 0; i < items.Count; i++)
            {
                values.Add(EvaluateValue(new LoopIndex(i).Apply(loop.Body)));
            }

            return values;
        }

        return converter.ConvertExpression(expression).EvaluateExpression(context.EvaluationContext);
    }

    private JToken? TryEvaluate(Expression expression)
    {
        try
        {
            return EvaluateValue(expression);
        }
        catch (ExpressionException)
        {
            // Unresolved inputs are checked after expansion, not guessed while editing.
            return null;
        }
    }

    private sealed class LoopIndex(int index) : ExpressionRewriteVisitor
    {
        public Expression Apply(Expression expression) => Replace(expression);

        public override Expression ReplaceCopyIndexExpression(CopyIndexExpression expression) =>
            new IntegerLiteralExpression(expression.SourceSyntax, index);
    }
}
