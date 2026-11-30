// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.TypeSystem;

/// <summary>
/// Derives facts from the conditions guarding each syntax location. Only created by the semantic model when
/// conditional flow analysis is enabled.
/// </summary>
/// <remarks>
/// Facts about a reference's value (exact comparisons, bare Boolean references, null checks and <c>!empty()</c>)
/// are recorded as value constraints. Other conditions, such as <c>empty()</c> calls, case-insensitive comparisons
/// and compound conditions that can't be split into their operands (a true <c>||</c> or a false <c>&amp;&amp;</c>),
/// are recorded by identity so that an identical condition can be recognized later.
/// </remarks>
public class FlowAnalyzer(IBinder binder, ITypeManager typeManager)
{
    private readonly FlowConditionResolver resolver = new(binder, typeManager);

    private readonly ConcurrentDictionary<SyntaxBase, FlowState> states = new();

    /// <summary>
    /// Returns whether the condition is known to be true or false at the given location, or null if it is unknown.
    /// </summary>
    public bool? TryGetKnownValue(SyntaxBase condition, SyntaxBase context)
        => TryGetKnownValue(condition, GetFlowState(context));

    internal bool IsKnownNonNull(SyntaxBase syntax)
        => resolver.TryGetReference(syntax) is { } reference &&
            GetFlowState(syntax).ValueConstraints.GetValueOrDefault(reference)?.GetValueOrDefault(NullFlowLiteral.Instance) is false;

    public TypeSymbol NarrowType(SyntaxBase syntax, TypeSymbol type)
    {
        if (type is AnyType or ErrorType || resolver.TryGetReference(syntax) is not { } reference)
        {
            return type;
        }

        // Contradictory paths are not treated as unreachable yet; retain diagnostics rather than returning never.
        return FlowTypeNarrower.TryNarrow(type, reference, GetFlowState(syntax)) ?? type;
    }

    internal FlowState GetFlowState(SyntaxBase syntax) => states.GetOrAdd(syntax, ComputeFlowState);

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
        var (expression, negated) = FlowConditionResolver.UnwrapCondition(condition);
        var isTrue = value != negated;

        // A true `a && b` proves both operands are true, and a false `a || b` proves both are false. The compound
        // condition itself doesn't need recording, because it can be evaluated from its operands.
        if (expression is BinaryOperationSyntax { Operator: BinaryOperator.LogicalAnd } and && isTrue)
        {
            state = AddCondition(state, and.LeftExpression, true);
            return AddCondition(state, and.RightExpression, true);
        }

        if (expression is BinaryOperationSyntax { Operator: BinaryOperator.LogicalOr } or && !isTrue)
        {
            state = AddCondition(state, or.LeftExpression, false);
            return AddCondition(state, or.RightExpression, false);
        }

        if (resolver.TryGetEqualityCheck(expression) is { } check)
        {
            var isEqual = isTrue != check.Negated;
            return AddValueFact(state, check, isEqual);
        }

        if (resolver.TryGetPredicate(expression) is { } predicate)
        {
            var (operand, predicateNegated) = FlowConditionResolver.UnwrapPredicate(predicate);
            state = state with { PredicateValues = state.PredicateValues.SetItem(operand, isTrue != predicateNegated) };

            if (!isTrue && resolver.TryGetEmptyCheck(expression) is { } emptyCheck)
            {
                state = AddNonNullFact(state, emptyCheck.Operand, emptyCheck.Reference);
            }
        }

        return state;
    }

    private static FlowState AddValueFact(FlowState state, FlowEqualityCheck check, bool isEqual)
    {
        var isNullCheck = check.Literal is NullFlowLiteral;
        if (isNullCheck && isEqual && FlowConditionResolver.ContainsSafeAccess(check.Operand))
        {
            // A null safe-access result doesn't say which part of the path is null, so only the exact reference is forgotten.
            return SetConstraints(state, check.Reference, constraints => constraints.Remove(NullFlowLiteral.Instance));
        }

        state = SetConstraints(state, check.Reference, constraints => constraints.SetItem(check.Literal, isEqual));

        var provesNonNull = isNullCheck ? !isEqual : isEqual;
        return provesNonNull ? AddNonNullFact(state, check.Operand, check.Reference) : state;
    }

    private static FlowState AddNonNullFact(FlowState state, SyntaxBase operand, FlowReference reference)
    {
        state = SetNonNull(state, reference);

        // A non-null safe-access result proves every reference along the path is non-null.
        if (FlowConditionResolver.ContainsSafeAccess(operand))
        {
            while (reference is PropertyFlowReference { Parent: var parent })
            {
                state = SetNonNull(state, parent);
                reference = parent;
            }
        }

        return state;
    }

    private static FlowState SetNonNull(FlowState state, FlowReference reference)
        => SetConstraints(state, reference, constraints => constraints.SetItem(NullFlowLiteral.Instance, false));

    private static FlowState SetConstraints(
        FlowState state,
        FlowReference reference,
        Func<ImmutableDictionary<FlowLiteral, bool>, ImmutableDictionary<FlowLiteral, bool>> update)
        => state with
        {
            ValueConstraints = state.ValueConstraints.SetItem(reference, update(state.ValueConstraints.GetValueOrDefault(reference) ?? [])),
        };

    private bool? TryGetKnownValue(SyntaxBase condition, FlowState state)
    {
        var (expression, negated) = FlowConditionResolver.UnwrapCondition(condition);

        bool? result = expression switch
        {
            BooleanLiteralSyntax literal => literal.Value,
            _ when resolver.TryGetEqualityCheck(expression) is { } check => TryGetKnownEqualityCheck(check, state),
            _ when TryGetKnownPredicate(expression, state) is { } known => known,
            BinaryOperationSyntax { Operator: BinaryOperator.LogicalAnd } and
                => And(TryGetKnownValue(and.LeftExpression, state), TryGetKnownValue(and.RightExpression, state)),
            BinaryOperationSyntax { Operator: BinaryOperator.LogicalOr } or
                => Or(TryGetKnownValue(or.LeftExpression, state), TryGetKnownValue(or.RightExpression, state)),
            _ => null,
        };

        return negated ? Invert(result) : result;
    }

    /// <summary>
    /// Returns whether a condition recorded by identity is known to be true or false, or null if it is unknown.
    /// </summary>
    private bool? TryGetKnownPredicate(SyntaxBase expression, FlowState state)
    {
        if (resolver.TryGetPredicate(expression) is not { } predicate)
        {
            return null;
        }

        var (operand, negated) = FlowConditionResolver.UnwrapPredicate(predicate);
        return state.PredicateValues.TryGetValue(operand, out var value) ? value != negated : null;
    }

    /// <summary>
    /// Returns whether an equality check is known to be true or false, or null if it is unknown.
    /// </summary>
    private bool? TryGetKnownEqualityCheck(FlowEqualityCheck check, FlowState state)
    {
        if (state.ValueConstraints.GetValueOrDefault(check.Reference)?.TryGetValue(check.Literal, out var isEqual) is true)
        {
            return isEqual != check.Negated;
        }

        // Otherwise, the check is known if every remaining value of the reference gives the same result.
        if (typeManager.GetDeclaredType(check.Operand) is not { } declaredType ||
            FlowTypeNarrower.TryNarrow(declaredType, check.Reference, state) is not { } narrowedType)
        {
            return null;
        }

        var matches = narrowedType is UnionType union
            ? union.Members.Select(member => FlowTypeNarrower.MatchesLiteral(member.Type, check.Literal)).Distinct().ToArray()
            : [FlowTypeNarrower.MatchesLiteral(narrowedType, check.Literal)];
        return matches is [bool matched] ? matched != check.Negated : null;
    }

    private static bool? And(bool? left, bool? right) => (left, right) switch
    {
        (false, _) or (_, false) => false,
        (true, true) => true,
        _ => null,
    };

    private static bool? Or(bool? left, bool? right) => (left, right) switch
    {
        (true, _) or (_, true) => true,
        (false, false) => false,
        _ => null,
    };

    private static bool? Invert(bool? value) => value is { } known ? !known : null;
}
