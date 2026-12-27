// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Extensions;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.TypeSystem;

public sealed record OrchestrationConfigContract(
    StackSymbol Component,
    SemanticModel Child,
    FunctionCallSyntax Call,
    ObjectType Type,
    IReadOnlyDictionary<string, string>? ExplicitLabels)
{
    public bool HasDeferredLabels => !Call.Arguments.IsEmpty && ExplicitLabels is null;

    public static IEnumerable<OrchestrationConfigContract> Discover(FileSymbol entrypoint)
    {
        if (entrypoint.UsingDeclarationSyntax is null ||
            entrypoint.TryGetBicepFileSemanticModelViaUsing().TryUnwrap() is not SemanticModel { TargetScope: ResourceScope.Orchestrator } orchestration)
        {
            yield break;
        }

        foreach (var component in orchestration.Root.AllStackDeclarations)
        {
            if (component.TryGetSemanticModel().TryUnwrap() is not SemanticModel child)
            {
                continue;
            }

            foreach (var call in SyntaxAggregator.AggregateByType<FunctionCallSyntax>(child.SourceFile.ProgramSyntax))
            {
                if (call.Name.IdentifierName != LanguageConstants.ConfigKeyword || call.TypeArgument is null ||
                    child.GetTypeInfo(call) is not ObjectType type)
                {
                    continue;
                }

                Dictionary<string, string>? labels = null;
                if (!call.Arguments.IsEmpty && child.GetTypeInfo(call.Arguments[0].Expression) is ObjectType lookup &&
                    TypeHelper.IsLiteralType(lookup) && lookup.Properties.Values.All(p => p.TypeReference.Type is StringLiteralType))
                {
                    labels = new(StringComparer.OrdinalIgnoreCase);
                    foreach (var (key, property) in lookup.Properties)
                    {
                        labels[key] = ((StringLiteralType)property.TypeReference.Type).RawStringValue;
                    }
                }
                yield return new(component, child, call, type, labels);
            }
        }
    }

    internal static IEnumerable<ObjectSyntax> GetLayers(ConfigDeclarationSyntax config) => config.Value switch
    {
        ArraySyntax array => array.Items.Select(item => item.Value).OfType<ObjectSyntax>(),
        FunctionCallSyntax { Name.IdentifierName: "map", Arguments: [_, { Expression: LambdaSyntax { Body: ObjectSyntax body } }] } => [body],
        _ => config.TryGetBody() is { } body ? [body] : [],
    };

    internal static ObjectType InferLayer(ObjectSyntax layer, IEnumerable<OrchestrationConfigContract> contracts)
    {
        var schema = LanguageConstants.CreateConfigLayerType();
        if (layer.TryGetPropertyByName("namespace") is not null)
        {
            return schema;
        }

        var labels = layer.TryGetPropertyByName("labels")?.Value as ObjectSyntax;
        var matches = contracts.Where(c => labels is null || c.MayMatch(labels)).ToArray();
        if (matches.Length == 0)
        {
            return schema;
        }

        var values = MergeObjects(matches.Select(c => (c.Component.SymbolicName, c.Type)));
        return schema.WithModifiedProperties(p => p.Name == "values" ? p with { TypeReference = values } : p);
    }

    private bool MayMatch(ObjectSyntax labels)
    {
        if (HasDeferredLabels)
        {
            return true;
        }

        foreach (var property in labels.Properties)
        {
            if (property.TryGetKeyText() is not { } key)
            {
                continue;
            }
            var value = (property.Value as StringSyntax)?.TryGetLiteralValue();
            if (ExplicitLabels is not null)
            {
                if (!ExplicitLabels.TryGetValue(key, out var target) || (value is not null && value != target))
                {
                    return false;
                }
                continue;
            }

            var bodies = Component.Groups.Select(g => g.TryGetBody()).Append(Component.DeclaringStack.TryGetBody());
            if (!bodies.Any(body => CanSupplyLabel(body?.TryGetPropertyByName("labels")?.Value, key, value)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool CanSupplyLabel(SyntaxBase? labels, string key, string? value) => labels switch
    {
        null => false,
        ObjectSyntax obj => obj.Children.Any(c => c is SpreadExpressionSyntax) ||
            obj.Properties.Any(p => p.TryGetKeyText() is not { } name ||
                (name.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                    (value is null || (p.Value as StringSyntax)?.TryGetLiteralValue() is not { } literal || literal == value))),
        _ => true,
    };

    // Layers contribute individual leaves. Only the resolved configuration must be complete.
    private static ObjectType MergeObjects(IEnumerable<(string Consumer, ObjectType Type)> types) =>
        new("configuration values", TypeSymbolValidationFlags.Default,
            types.SelectMany(t => t.Type.Properties.Values.Select(p => (t.Consumer, Property: p)))
                .GroupBy(p => p.Property.Name, LanguageConstants.IdentifierComparer)
                .Select(group =>
                {
                    var consumers = string.Join(", ", group.Select(p => p.Consumer).Distinct().Order(StringComparer.Ordinal));
                    var description = group.Select(p => p.Property.Description).FirstOrDefault(d => d is not null);
                    return new NamedTypeProperty(group.Key,
                        new DeferredTypeReference(() => MergeTypes(group.Select(p => (p.Consumer, p.Property.TypeReference.Type)).ToArray())),
                        Description: $"{description} Consumed by: {consumers}.".TrimStart());
                }),
            new TypeProperty(LanguageConstants.Any));

    private static TypeSymbol MergeTypes((string Consumer, TypeSymbol Type)[] types)
    {
        var nonNullable = types.Select(t => (t.Consumer, Type: TypeHelper.TryRemoveNullability(t.Type) ?? t.Type)).ToArray();
        if (nonNullable.All(t => t.Type is ObjectType))
        {
            var merged = MergeObjects(nonNullable.Select(t => (t.Consumer, (ObjectType)t.Type)));
            return types.Any(t => TypeHelper.IsNullable(t.Type)) ? TypeHelper.MakeNullable(merged) : merged;
        }
        return TypeHelper.CreateTypeUnion(types.Select(t => t.Type));
    }
}
