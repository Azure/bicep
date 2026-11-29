// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Numerics;
using Bicep.Core.Semantics;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.TypeSystem;

/// <summary>
/// Derives facts from the conditions guarding each syntax location. Only created by the semantic model when
/// conditional flow analysis is enabled.
/// </summary>
public class FlowAnalyzer(IBinder binder, ITypeManager typeManager)
{
    private readonly record struct FlowComparison(
        SyntaxBase Operand,
        FlowReference Reference,
        BinaryOperator Operator,
        FlowLiteral Literal,
        bool Negated);

    private readonly ConcurrentDictionary<SyntaxBase, FlowState> states = new();

    public bool? TryGetKnownValue(SyntaxBase condition, SyntaxBase context)
        => TryGetKnownValue(condition, GetFlowState(context));

    public bool IsKnownNonNull(SyntaxBase syntax)
        => TryGetReference(syntax) is { } reference && GetFlowState(syntax).NonNullReferences.Contains(reference);

    public TypeSymbol NarrowType(SyntaxBase syntax, TypeSymbol type)
    {
        if (type is AnyType or ErrorType || TryGetReference(syntax) is not { } reference)
        {
            return type;
        }

        // Contradictory paths are not treated as unreachable yet; retain diagnostics rather than returning never.
        return NarrowType(type, reference, GetFlowState(syntax)) ?? type;
    }

    public FlowState GetFlowState(SyntaxBase syntax) => states.GetOrAdd(syntax, ComputeFlowState);

    // Syntax-only queries, independent of whether flow analysis is enabled.
    public static bool IsWithinTernaryBranch(IBinder binder, SyntaxBase syntax)
        => GetEnclosingTernaryBranches(binder, syntax).Any();

    public static IEnumerable<(TernaryOperationSyntax ternary, SyntaxBase branch)> GetEnclosingTernaryBranches(IBinder binder, SyntaxBase syntax)
    {
        var current = syntax;
        while (binder.GetParent(current) is { } parent)
        {
            if (parent is TernaryOperationSyntax ternary &&
                (ReferenceEquals(current, ternary.TrueExpression) || ReferenceEquals(current, ternary.FalseExpression)))
            {
                yield return (ternary, current);
            }
            current = parent;
        }
    }

    private FlowState ComputeFlowState(SyntaxBase syntax)
    {
        if (binder.GetParent(syntax) is not { } parent)
        {
            return FlowState.Empty;
        }

        // Derive facts from the reference's location, not the order in which types are queried.
        var state = GetFlowState(parent);
        return parent switch
        {
            IfConditionSyntax conditional when ReferenceEquals(syntax, conditional.Body)
                => AddCondition(state, conditional.ConditionExpression, true),
            TernaryOperationSyntax ternary when ReferenceEquals(syntax, ternary.TrueExpression)
                => AddCondition(state, ternary.ConditionExpression, true),
            TernaryOperationSyntax ternary when ReferenceEquals(syntax, ternary.FalseExpression)
                => AddCondition(state, ternary.ConditionExpression, false),
            BinaryOperationSyntax binary when ReferenceEquals(syntax, binary.RightExpression) && binary.Operator is BinaryOperator.LogicalAnd
                => AddCondition(state, binary.LeftExpression, true),
            BinaryOperationSyntax binary when ReferenceEquals(syntax, binary.RightExpression) && binary.Operator is BinaryOperator.LogicalOr
                => AddCondition(state, binary.LeftExpression, false),
            _ => state,
        };
    }

    private FlowState AddCondition(FlowState state, SyntaxBase condition, bool value)
    {
        var (expression, negated) = UnwrapCondition(condition);
        var conditionValue = value != negated;

        if (TryGetComparison(expression) is { } comparison)
        {
            var equality = conditionValue != comparison.Negated;
            if (comparison.Operator == BinaryOperator.Equals &&
                !(equality && comparison.Literal is NullFlowLiteral && ContainsSafeAccess(comparison.Operand)))
            {
                ImmutableDictionary<FlowLiteral, bool> constraints = state.ValueConstraints.GetValueOrDefault(comparison.Reference) ?? [];
                state = state with
                {
                    ValueConstraints = state.ValueConstraints.SetItem(comparison.Reference,
                        constraints.SetItem(comparison.Literal, equality)),
                };
            }
            if (comparison.Literal is NullFlowLiteral)
            {
                state = state with { NonNullReferences = AddNullFact(state.NonNullReferences, comparison, conditionValue) };
            }
            else if (equality)
            {
                state = state with { NonNullReferences = AddNonNullFact(state.NonNullReferences, comparison.Operand, comparison.Reference) };
            }
        }
        else if (!conditionValue && TryGetEmptyCheck(expression) is { } emptyCheck)
        {
            state = state with { NonNullReferences = AddNonNullFact(state.NonNullReferences, emptyCheck.Operand, emptyCheck.Reference) };
        }

        if (TryGetPredicate(expression) is { } predicate)
        {
            var (operand, predicateNegated) = UnwrapPredicate(predicate);
            state = state with { PredicateValues = state.PredicateValues.SetItem(operand, conditionValue != predicateNegated) };
        }

        if (expression is BinaryOperationSyntax { Operator: BinaryOperator.LogicalAnd } and && conditionValue)
        {
            state = AddCondition(state, and.LeftExpression, true);
            state = AddCondition(state, and.RightExpression, true);
        }
        else if (expression is BinaryOperationSyntax { Operator: BinaryOperator.LogicalOr } or && !conditionValue)
        {
            state = AddCondition(state, or.LeftExpression, false);
            state = AddCondition(state, or.RightExpression, false);
        }

        return state;
    }

    private TypeSymbol? NarrowType(TypeSymbol type, FlowReference reference, FlowState state)
    {
        if (state.ValueConstraints.Count == 0 && !state.NonNullReferences.Contains(reference))
        {
            return type;
        }

        if (type is UnionType union)
        {
            var members = union.Members.Select(member => NarrowType(member.Type, reference, state)).OfType<TypeSymbol>().ToArray();
            return members.Length == 0 ? null
                : members.SequenceEqual(union.Members.Select(member => member.Type)) ? type
                : TypeHelper.CreateTypeUnion(members);
        }

        if (type is DiscriminatedObjectType discriminated &&
            state.ValueConstraints.ContainsKey(new PropertyFlowReference(reference, discriminated.DiscriminatorKey)))
        {
            var discriminatorReference = new PropertyFlowReference(reference, discriminated.DiscriminatorKey);
            var members = discriminated.UnionMembersByKey.Values
                .Where(member => NarrowType(member.Properties[discriminated.DiscriminatorKey].TypeReference.Type, discriminatorReference, state) is not null)
                .ToArray();
            if (members.Length == 0)
            {
                return null;
            }

            type = members.Length switch
            {
                1 => members[0].With(validationFlags: members[0].ValidationFlags | discriminated.ValidationFlags),
                _ when members.Length == discriminated.UnionMembersByKey.Count => type,
                _ => new DiscriminatedObjectType(TypeHelper.CreateTypeUnion(members).Name, discriminated.ValidationFlags, discriminated.DiscriminatorKey, members),
            };
        }

        if (type is NullType && state.NonNullReferences.Contains(reference))
        {
            return null;
        }

        if (state.ValueConstraints.TryGetValue(reference, out var constraints))
        {
            foreach (var (constraint, equality) in constraints)
            {
                if (equality)
                {
                    type = (type, constraint) switch
                    {
                        (StringType, StringFlowLiteral literal) => TypeFactory.CreateStringLiteralType(literal.Value, type.ValidationFlags),
                        (IntegerType, IntegerFlowLiteral literal) when literal.Value >= long.MinValue && literal.Value <= long.MaxValue
                            => TypeFactory.CreateIntegerLiteralType((long)literal.Value, type.ValidationFlags),
                        (BooleanType, BooleanFlowLiteral literal) => TypeFactory.CreateBooleanLiteralType(literal.Value, type.ValidationFlags),
                        _ => type,
                    };
                }
                else if (type is BooleanType && constraint is BooleanFlowLiteral boolean)
                {
                    type = TypeFactory.CreateBooleanLiteralType(!boolean.Value, type.ValidationFlags);
                }
            }

            foreach (var (constraint, equality) in constraints)
            {
                if (TryMatchLiteral(type, constraint) is { } matches && matches != equality)
                {
                    return null;
                }
            }
        }

        return type;
    }

    private static bool? TryMatchLiteral(TypeSymbol type, FlowLiteral constraint)
    {
        var literal = type switch
        {
            StringLiteralType value => new StringFlowLiteral(value.RawStringValue),
            IntegerLiteralType value => new IntegerFlowLiteral(value.Value),
            BooleanLiteralType value => new BooleanFlowLiteral(value.Value),
            NullType => (FlowLiteral)NullFlowLiteral.Instance,
            _ => null,
        };
        if (literal is not null)
        {
            return literal == constraint;
        }

        return constraint switch
        {
            NullFlowLiteral when type is not AnyType and not ErrorType => false,
            StringFlowLiteral when type is not StringType and not AnyType and not ErrorType => false,
            IntegerFlowLiteral when type is not IntegerType and not AnyType and not ErrorType => false,
            BooleanFlowLiteral when type is not BooleanType and not AnyType and not ErrorType => false,
            _ => null,
        };
    }

    private static ImmutableHashSet<FlowReference> AddNullFact(ImmutableHashSet<FlowReference> nonNull, FlowComparison comparison, bool conditionValue)
    {
        if (conditionValue != comparison.Negated)
        {
            // A null result doesn't say which part of the path is null, so only the exact reference is forgotten.
            return nonNull.Remove(comparison.Reference);
        }

        return AddNonNullFact(nonNull, comparison.Operand, comparison.Reference);
    }

    private static ImmutableHashSet<FlowReference> AddNonNullFact(ImmutableHashSet<FlowReference> nonNull, SyntaxBase operand, FlowReference reference)
    {
        if (!ContainsSafeAccess(operand))
        {
            return nonNull.Add(reference);
        }

        // A non-null safe-access result proves every reference along the path is non-null.
        for (FlowReference? current = reference; current is not null; current = (current as PropertyFlowReference)?.Parent)
        {
            nonNull = nonNull.Add(current);
        }

        return nonNull;
    }

    private bool? TryGetKnownValue(SyntaxBase condition, FlowState state)
    {
        var (expression, negated) = UnwrapCondition(condition);

        if (TryGetPredicate(expression) is { } predicate)
        {
            var (operand, predicateNegated) = UnwrapPredicate(predicate);
            if (state.PredicateValues.TryGetValue(operand, out var knownValue))
            {
                return knownValue != (negated != predicateNegated);
            }
        }

        bool? result = expression switch
        {
            BooleanLiteralSyntax literal => literal.Value,
            BinaryOperationSyntax { Operator: BinaryOperator.LogicalAnd } and
                => And(TryGetKnownValue(and.LeftExpression, state), TryGetKnownValue(and.RightExpression, state)),
            BinaryOperationSyntax { Operator: BinaryOperator.LogicalOr } or
                => Or(TryGetKnownValue(or.LeftExpression, state), TryGetKnownValue(or.RightExpression, state)),
            _ when TryGetComparison(expression) is { Literal: NullFlowLiteral } nullComparison &&
                state.NonNullReferences.Contains(nullComparison.Reference) => nullComparison.Negated,
            _ when TryGetComparison(expression) is { } comparison &&
                typeManager.GetDeclaredType(comparison.Operand) is { } declaredType &&
                NarrowType(declaredType, comparison.Reference, state) is { } narrowedType
                => TryMatchComparison(narrowedType, comparison),
            _ => null,
        };

        return negated ? Invert(result) : result;
    }

    private static bool? TryMatchComparison(TypeSymbol type, FlowComparison comparison)
    {
        if (comparison.Operator != BinaryOperator.Equals)
        {
            return null;
        }

        var matches = type is UnionType union
            ? union.Members.Select(member => TryMatchLiteral(member.Type, comparison.Literal)).Distinct().ToArray()
            : [TryMatchLiteral(type, comparison.Literal)];
        return matches is [bool value] ? value != comparison.Negated : null;
    }

    private FlowPredicate? TryGetPredicate(SyntaxBase syntax)
    {
        syntax = UnwrapParentheses(syntax);
        switch (syntax)
        {
            case UnaryOperationSyntax { Operator: UnaryOperator.Not } unary:
                return TryGetPredicate(unary.Expression) is { } operand ? new NegatedPredicate(operand) : null;
            case VariableAccessSyntax or AccessExpressionSyntax when TryGetReference(syntax) is { } reference:
                return new BooleanReferencePredicate(reference);
            case FunctionCallSyntaxBase when TryGetEmptyCheck(syntax) is { } emptyCheck:
                return new EmptyPredicate(emptyCheck.Reference);
            case BooleanLiteralSyntax literal:
                return new BooleanLiteralPredicate(literal.Value);
            case BinaryOperationSyntax { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } logical:
                var left = TryGetPredicate(logical.LeftExpression);
                var right = TryGetPredicate(logical.RightExpression);
                return left is not null && right is not null
                    ? new LogicalPredicate(logical.Operator, left, right)
                    : null;
            case BinaryOperationSyntax comparison:
                return TryGetComparisonPredicate(comparison);
            default:
                return null;
        }
    }

    private FlowPredicate? TryGetComparisonPredicate(BinaryOperationSyntax syntax)
    {
        if (TryGetComparison(syntax) is not { } comparison)
        {
            return null;
        }

        FlowPredicate predicate = new LiteralComparisonPredicate(
            comparison.Reference, comparison.Operator, comparison.Literal);
        var negated = comparison.Negated;

        if (comparison.Operator == BinaryOperator.Equals &&
            comparison.Literal is BooleanFlowLiteral { Value: var value } &&
            IsNonNullableBoolean(comparison.Operand))
        {
            predicate = new BooleanReferencePredicate(comparison.Reference);
            negated = value ? negated : !negated;
        }

        return negated ? new NegatedPredicate(predicate) : predicate;
    }

    private (SyntaxBase Operand, FlowReference Reference)? TryGetEmptyCheck(SyntaxBase syntax)
    {
        if (SemanticModelHelper.TryGetNamedFunction(binder, typeManager.GetDeclaredType, SystemNamespaceType.BuiltInName, "empty", syntax)
            is not { Arguments.Length: 1 } functionCall)
        {
            return null;
        }

        var operand = functionCall.Arguments[0].Expression;
        return TryGetReference(operand) is { } reference ? (operand, reference) : null;
    }

    private bool IsNonNullableBoolean(SyntaxBase syntax)
        // Use the declared type to avoid narrowing the operand or making predicate identity location-dependent.
        => typeManager.GetDeclaredType(syntax) is { } type &&
            type is not AnyType &&
            TypeValidator.AreTypesAssignable(type, LanguageConstants.Bool);

    private static (FlowPredicate Operand, bool Negated) UnwrapPredicate(FlowPredicate predicate)
    {
        var negated = false;
        while (predicate is NegatedPredicate negatedPredicate)
        {
            predicate = negatedPredicate.Operand;
            negated = !negated;
        }

        return (predicate, negated);
    }

    private FlowComparison? TryGetComparison(SyntaxBase syntax)
    {
        if (UnwrapParentheses(syntax) is not BinaryOperationSyntax comparison)
        {
            return null;
        }

        var (operation, negated) = comparison.Operator switch
        {
            BinaryOperator.Equals => (BinaryOperator.Equals, false),
            BinaryOperator.NotEquals => (BinaryOperator.Equals, true),
            BinaryOperator.EqualsInsensitive => (BinaryOperator.EqualsInsensitive, false),
            BinaryOperator.NotEqualsInsensitive => (BinaryOperator.EqualsInsensitive, true),
            _ => ((BinaryOperator?)null, false),
        };
        if (operation is not { } normalizedOperation)
        {
            return null;
        }

        var left = UnwrapParentheses(comparison.LeftExpression);
        var right = UnwrapParentheses(comparison.RightExpression);
        if (TryGetReference(left) is { } leftReference && TryGetLiteral(right) is { } rightLiteral)
        {
            return new(left, leftReference, normalizedOperation, rightLiteral, negated);
        }

        if (TryGetReference(right) is { } rightReference && TryGetLiteral(left) is { } leftLiteral)
        {
            return new(right, rightReference, normalizedOperation, leftLiteral, negated);
        }

        return null;
    }

    private FlowReference? TryGetReference(SyntaxBase syntax)
    {
        syntax = UnwrapParentheses(syntax);
        if (TryGetTrackedSymbol(syntax) is { } symbol)
        {
            return new SymbolFlowReference(symbol);
        }

        if (syntax is not AccessExpressionSyntax access ||
            access is not (PropertyAccessSyntax { PropertyName.IsValid: true } or ArrayAccessSyntax { FromEndMarker: null }))
        {
            return null;
        }

        var propertyName = access is ArrayAccessSyntax arrayAccess
            ? (UnwrapParentheses(arrayAccess.IndexExpression) as StringSyntax)?.TryGetLiteralValue()
            : access.TryGetPropertyName();

        return propertyName is not null && TryGetReference(access.BaseExpression) is { } parent
            ? new PropertyFlowReference(parent, propertyName)
            : null;
    }

    private static bool ContainsSafeAccess(SyntaxBase syntax)
    {
        while (UnwrapParentheses(syntax) is AccessExpressionSyntax access)
        {
            if (access.IsSafeAccess)
            {
                return true;
            }

            syntax = access.BaseExpression;
        }

        return false;
    }

    private static FlowLiteral? TryGetLiteral(SyntaxBase syntax) => syntax switch
    {
        StringSyntax value when value.TryGetLiteralValue() is { } literal => new StringFlowLiteral(literal),
        IntegerLiteralSyntax value => new IntegerFlowLiteral(value.Value),
        UnaryOperationSyntax { Operator: UnaryOperator.Minus, Expression: IntegerLiteralSyntax value }
            => new IntegerFlowLiteral(-new BigInteger(value.Value)),
        BooleanLiteralSyntax value => new BooleanFlowLiteral(value.Value),
        NullLiteralSyntax => NullFlowLiteral.Instance,
        _ => null,
    };

    private static bool? And(bool? left, bool? right)
        => (left, right) switch {
            (false, _) => false,
            (_, false) => false,
            (true, true) => true,
            _ => null
        };

    private static bool? Or(bool? left, bool? right)
        => (left, right) switch {
            (true, _) => true,
            (_, true) => true,
            (false, false) => false,
            _ => null
        };

    private static bool? Invert(bool? value) => value is { } known ? !known : null;

    private Symbol? TryGetTrackedSymbol(SyntaxBase syntax)
    {
        if (UnwrapParentheses(syntax) is not VariableAccessSyntax variable)
        {
            return null;
        }

        return binder.GetSymbolInfo(variable) is ParameterSymbol or VariableSymbol or LocalVariableSymbol
            ? binder.GetSymbolInfo(variable)
            : null;
    }

    private static (SyntaxBase expression, bool negated) UnwrapCondition(SyntaxBase syntax)
    {
        var negated = false;
        while (true)
        {
            syntax = UnwrapParentheses(syntax);
            if (syntax is not UnaryOperationSyntax { Operator: UnaryOperator.Not } unary)
            {
                return (syntax, negated);
            }

            negated = !negated;
            syntax = unary.Expression;
        }
    }

    private static SyntaxBase UnwrapParentheses(SyntaxBase syntax)
    {
        while (syntax is ParenthesizedExpressionSyntax parenthesized)
        {
            syntax = parenthesized.Expression;
        }

        return syntax;
    }
}
