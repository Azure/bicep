// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Azure.Deployments.Core.Exceptions;
using Bicep.Core.Exceptions;
using Bicep.Core.Intermediate;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Emit;

internal sealed partial class OrchestrationEvaluator
{
    private record Scope(ImmutableDictionary<LocalVariableSymbol, Expression> Locals,
        ImmutableArray<int> Indices, JObject Labels, SyntaxBase? Origin);

    private record Edge(StackSymbol Target, ImmutableArray<int> Prefix);

    private record Pending(Instance Instance, ImmutableArray<int> Indices, JObject Node, List<Edge> Edges);

    private ImmutableArray<Instance> EvaluateTopology(SemanticModel model, JObject? output)
    {
        var pending = new List<Pending>();
        var strict = output is not null;
        var lengths = new Dictionary<(ForSyntax Loop, string Parent), int>();
        var indexed = new List<(ForSyntax Loop, string Parent, long Index, string Target)>();

        JToken? Read(Expression expression) => strict ? EvaluateValue(expression) : TryEvaluate(expression);

        IEnumerable<(Scope Scope, ObjectSyntax Body)> ExpandBody(SyntaxBase value, Scope parent)
        {
            if (value is ForSyntax loop)
            {
                input = null;
                var source = new ExpressionBuilder(emitter, parent.Locals).Convert(loop.Expression);
                if (Read(source) is not JArray items)
                {
                    incomplete = true;
                    yield break;
                }
                if (strict)
                {
                    lengths[(loop, string.Join(".", parent.Indices))] = items.Count;
                }
                var origin = input ?? parent.Origin;
                var elements = input is ArraySyntax array && source is ParametersReferenceExpression ? array.Items.ToArray() : [];
                for (var i = 0; i < items.Count; i++)
                {
                    var locals = parent.Locals;
                    if (loop.ItemVariable is { } item && model.GetSymbolInfo(item) is LocalVariableSymbol itemSymbol)
                    {
                        var key = $"$item{parent.Indices.Length}";
                        variables[key] = items[i];
                        locals = locals.Add(itemSymbol, new SynthesizedVariableReferenceExpression(item, key));
                    }
                    if (loop.IndexVariable is { } index && model.GetSymbolInfo(index) is LocalVariableSymbol indexSymbol)
                    {
                        locals = locals.Add(indexSymbol, new IntegerLiteralExpression(index, i));
                    }
                    var scope = new Scope(locals, parent.Indices.Add(i), parent.Labels, elements.ElementAtOrDefault(i)?.Value ?? origin);
                    foreach (var child in ExpandBody(loop.Body, scope))
                    {
                        yield return child;
                    }
                }
                yield break;
            }
            if (value is IfConditionSyntax condition)
            {
                var active = Read(new ExpressionBuilder(emitter, parent.Locals).Convert(condition.ConditionExpression));
                if (active is not JValue { Value: true })
                {
                    incomplete |= active is not JValue { Value: false };
                    yield break;
                }
                value = condition.Body;
            }
            if (value is ObjectSyntax body)
            {
                yield return (parent, body);
            }
        }

        void Visit(IEnumerable<SyntaxBase> declarations, Scope parent, JObject container)
        {
            var groups = new JArray();
            var components = new JObject();
            container["groups"] = groups;
            container["components"] = components;
            foreach (var declaration in declarations)
            {
                var value = declaration switch
                {
                    GroupDeclarationSyntax group => group.Value,
                    StackDeclarationSyntax component => component.Value,
                    _ => null,
                };
                if (value is null)
                {
                    continue;
                }
                foreach (var (scope, body) in ExpandBody(value, parent))
                {
                    var builder = new ExpressionBuilder(emitter, scope.Locals);
                    var labels = (JObject)scope.Labels.DeepClone();
                    if (body.TryGetPropertyByName("labels") is { } labelProperty)
                    {
                        if (Read(builder.Convert(labelProperty.Value)) is not JObject own)
                        {
                            incomplete = true;
                            continue;
                        }
                        foreach (var label in own.Properties())
                        {
                            if (labels.TryGetValue(label.Name, StringComparison.OrdinalIgnoreCase, out _) || label.Value.Type != JTokenType.String)
                            {
                                if (strict)
                                {
                                    throw new ExpressionException("Labels must be unique strings across enclosing groups and components.");
                                }
                                incomplete = true;
                                continue;
                            }
                            labels.Add(label.Name, label.Value);
                        }
                    }
                    if (declaration is GroupDeclarationSyntax group)
                    {
                        var child = new JObject { ["name"] = group.Name.IdentifierName, ["labels"] = labels };
                        if (value is ForSyntax)
                        {
                            child["index"] = scope.Indices[^1];
                            if (strict && model.GetSymbolInfo(group) is GroupSymbol symbol)
                            {
                                child["symbolicName"] = symbol.SymbolicName + string.Concat(scope.Indices.Select(i => $"[{i}]"));
                            }
                        }
                        Visit(body.Children, scope with { Labels = labels }, child);
                        groups.Add(child);
                        continue;
                    }
                    if (model.GetSymbolInfo(declaration) is not StackSymbol stack)
                    {
                        throw new ExpressionException("Missing component symbol.");
                    }
                    input = scope.Origin;
                    var properties = new JObject { ["labels"] = labels };
                    foreach (var property in body.Properties)
                    {
                        var key = property.TryGetKeyText() ?? throw new ExpressionException("Expected a literal component property name.");
                        if (key is "labels" or "requires" || (!strict && key is not ("region" or "inputs")))
                        {
                            continue;
                        }
                        if (Read(builder.Convert(property.Value)) is { } resolved)
                        {
                            properties.Add(key, resolved);
                        }
                    }
                    var region = properties["region"] ?? labels["region"];
                    var suffix = string.Concat(scope.Indices.Select(i => $"[{i}]"));
                    var name = stack.SymbolicName + suffix;
                    var node = new JObject { ["declaration"] = stack.SymbolicName, ["body"] = properties };
                    components.Add(name, node);
                    var edges = new List<Edge>();
                    foreach (var dependency in emitter.ResourceDependencies[stack])
                    {
                        if (dependency.Resource is not StackSymbol target)
                        {
                            continue;
                        }
                        var shared = stack.GroupLoops.Zip(target.GroupLoops).TakeWhile(pair => pair.First == pair.Second).Count();
                        var prefix = scope.Indices.Take(shared).ToImmutableArray();
                        if (dependency.IndexExpression is { } index)
                        {
                            if (Read(builder.Convert(index)) is not JValue { Type: JTokenType.Integer } number)
                            {
                                incomplete = true;
                                continue;
                            }
                            var position = number.Value<long>();
                            var loop = target.GroupLoops.ElementAtOrDefault(shared) ?? target.DeclaringStack.Value as ForSyntax;
                            if (loop is null || position is < 0 or > int.MaxValue)
                            {
                                if (strict)
                                {
                                    throw new BicepException($"Invalid dependency index for '{target.SymbolicName}'.");
                                }
                                incomplete = true;
                                continue;
                            }
                            if (strict)
                            {
                                indexed.Add((loop, string.Join(".", prefix), position, target.SymbolicName));
                            }
                            prefix = prefix.Add((int)position);
                        }
                        edges.Add(new(target, prefix));
                    }
                    var instance = new Instance(stack, scope.Indices.FirstOrDefault(),
                        region is null ? null : region.Type == JTokenType.String ? region.Value<string>() : "",
                        input, labels, properties["inputs"] as JObject ?? new JObject(), [], [])
                    {
                        Name = name,
                        InnerPath = string.Join(".", scope.Indices.Skip(1)),
                    };
                    pending.Add(new(instance, scope.Indices, node, edges));
                }
            }
        }

        Visit(model.Root.Syntax.Declarations, new([], [], new JObject(), null), output ?? new JObject());
        if (strict && incomplete)
        {
            throw new ExpressionException("Could not resolve a loop, label, condition or dependency.");
        }

        // Check the source length, not the active count: a condition may filter out a valid index.
        foreach (var reference in indexed)
        {
            if (lengths.TryGetValue((reference.Loop, reference.Parent), out var length) && reference.Index >= length)
            {
                throw new BicepException($"Dependency index {reference.Index} is outside the collection '{reference.Target}'.");
            }
        }

        // Resolve after expansion: a collection reference is scoped by the shared ancestor indices.
        var byScope = pending.SelectMany(item => Enumerable.Range(0, item.Indices.Length + 1)
            .Select(depth => (item.Instance.Stack, Path: string.Join(".", item.Indices.Take(depth)), item.Instance.Name)))
            .ToLookup(entry => (entry.Stack, entry.Path), entry => entry.Name);
        var result = ImmutableArray.CreateBuilder<Instance>();
        foreach (var item in pending)
        {
            var dependencies = item.Edges.SelectMany(edge => byScope[(edge.Target, string.Join(".", edge.Prefix))])
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
            var collections = item.Edges.Where(edge => edge.Prefix.IsEmpty && edge.Target.IsCollection)
                .Select(edge => edge.Target.SymbolicName).ToImmutableArray();
            item.Node["requires"] = new JArray(dependencies);
            if (!collections.IsEmpty)
            {
                item.Node["collectionBarrier"] = true;
            }
            var local = item.Edges.Where(edge => !edge.Prefix.IsEmpty && edge.Target.GroupLoops.Count() > edge.Prefix.Length)
                .Select(edge => edge.Target.SymbolicName).ToImmutableArray();
            result.Add(item.Instance with { Dependencies = dependencies, Collections = collections, LocalCollections = local });
        }
        return result.ToImmutable();
    }
}
