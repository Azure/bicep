// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Numerics;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.TypeSystem;

/// <summary>
/// Narrows a type to the values that a reference can still have, given the value constraints in a flow state.
/// </summary>
internal static class FlowTypeNarrower
{
    /// <summary>
    /// Returns the narrowed type, or null if the constraints rule out every value of the type.
    /// </summary>
    public static TypeSymbol? TryNarrow(TypeSymbol type, FlowReference reference, FlowState state)
    {
        // Fast path for locations without value facts. Narrowing can depend on constraints for other references
        // (such as a tagged union's discriminator property), so this can't check only the given reference.
        if (state.ValueConstraints.Count == 0)
        {
            return type;
        }

        if (type is UnionType union)
        {
            var members = union.Members.Select(member => TryNarrow(member.Type, reference, state)).OfType<TypeSymbol>().ToArray();
            return members.Length == 0 ? null
                : members.SequenceEqual(union.Members.Select(member => member.Type)) ? type
                : TypeHelper.CreateTypeUnion(members);
        }

        if (type is DiscriminatedObjectType discriminated)
        {
            if (TryNarrowDiscriminatedObject(discriminated, reference, state) is not { } narrowed)
            {
                return null;
            }

            type = narrowed;
        }

        if (!state.ValueConstraints.TryGetValue(reference, out var constraints))
        {
            return type;
        }

        // First refine primitive types to the literal they must equal, then reject types that contradict a constraint.
        foreach (var (literal, isEqual) in constraints)
        {
            type = isEqual ? RefineToLiteral(type, literal) : ExcludeLiteral(type, literal);
        }

        return constraints.Any(constraint => MatchesLiteral(type, constraint.Key) is { } matches && matches != constraint.Value)
            ? null
            : type;
    }

    /// <summary>
    /// Returns whether every value of the type equals the literal (true), none does (false), or it is unknown (null).
    /// </summary>
    public static bool? MatchesLiteral(TypeSymbol type, FlowLiteral literal)
    {
        FlowLiteral? typeLiteral = type switch
        {
            StringLiteralType value => new StringFlowLiteral(value.RawStringValue),
            IntegerLiteralType value => new IntegerFlowLiteral(value.Value),
            BooleanLiteralType value => new BooleanFlowLiteral(value.Value),
            NullType => NullFlowLiteral.Instance,
            _ => null,
        };
        if (typeLiteral is not null)
        {
            return typeLiteral == literal;
        }

        return (type, literal) switch
        {
            (AnyType or ErrorType, _) => null,
            (_, NullFlowLiteral) => false,
            (not StringType, StringFlowLiteral) or (not IntegerType, IntegerFlowLiteral) or (not BooleanType, BooleanFlowLiteral) => false,
            _ => null,
        };
    }

    private static TypeSymbol? TryNarrowDiscriminatedObject(DiscriminatedObjectType type, FlowReference reference, FlowState state)
    {
        var discriminatorReference = new PropertyFlowReference(reference, type.DiscriminatorKey);
        if (!state.ValueConstraints.ContainsKey(discriminatorReference))
        {
            return type;
        }

        var members = type.UnionMembersByKey.Values
            .Where(member => TryNarrow(member.Properties[type.DiscriminatorKey].TypeReference.Type, discriminatorReference, state) is not null)
            .ToArray();

        return members.Length switch
        {
            0 => null,
            1 => members[0].With(validationFlags: members[0].ValidationFlags | type.ValidationFlags),
            _ when members.Length == type.UnionMembersByKey.Count => type,
            _ => new DiscriminatedObjectType(TypeHelper.CreateTypeUnion(members).Name, type.ValidationFlags, type.DiscriminatorKey, members),
        };
    }

    private static TypeSymbol RefineToLiteral(TypeSymbol type, FlowLiteral literal) => (type, literal) switch
    {
        (StringType, StringFlowLiteral value) => TypeFactory.CreateStringLiteralType(value.Value, type.ValidationFlags),
        (IntegerType, IntegerFlowLiteral value) when TryGetInt64(value.Value) is { } integer
            => TypeFactory.CreateIntegerLiteralType(integer, type.ValidationFlags),
        (BooleanType, BooleanFlowLiteral value) => TypeFactory.CreateBooleanLiteralType(value.Value, type.ValidationFlags),
        _ => type,
    };

    private static long? TryGetInt64(BigInteger value)
        => value >= long.MinValue && value <= long.MaxValue ? (long)value : null;

    // Only bool has a finite set of values, so excluding one leaves the other.
    private static TypeSymbol ExcludeLiteral(TypeSymbol type, FlowLiteral literal) => (type, literal) switch
    {
        (BooleanType, BooleanFlowLiteral value) => TypeFactory.CreateBooleanLiteralType(!value.Value, type.ValidationFlags),
        _ => type,
    };
}
