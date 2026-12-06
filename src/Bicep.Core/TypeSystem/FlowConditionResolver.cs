// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Numerics;
using Bicep.Core.Semantics;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.TypeSystem;

/// <summary>
/// A check of whether a reference equals a literal value: an exact or case-insensitive comparison, or a bare
/// Boolean reference treated as <c>== true</c>. Inequality operators are represented as negated equality.
/// </summary>
internal readonly record struct FlowEqualityCheck(
    SyntaxBase Operand,
    FlowReference Reference,
    BinaryOperator Operator,
    FlowLiteral Literal,
    bool Negated);

/// <summary>
/// Resolves the parts of a condition's syntax that flow analysis understands into flow terms: tracked references,
/// equality checks, <c>empty()</c> calls, and predicates used to match conditions structurally.
/// </summary>
internal sealed class FlowConditionResolver(IBinder binder, ITypeManager typeManager)
{
    /// <summary>
    /// Returns the condition as an exact equality check of a reference, if it is one. A bare reference is treated as
    /// checking equality with <c>true</c>.
    /// </summary>
    public FlowEqualityCheck? TryGetEqualityCheck(SyntaxBase syntax)
    {
        if (TryGetLiteralComparison(syntax) is { Operator: BinaryOperator.Equals } check)
        {
            return check;
        }

        syntax = UnwrapParentheses(syntax);
        return syntax is VariableAccessSyntax or AccessExpressionSyntax && TryGetReference(syntax) is { } reference
            ? new(syntax, reference, BinaryOperator.Equals, new BooleanFlowLiteral(true), Negated: false)
            : null;
    }

    public (SyntaxBase Operand, FlowReference Reference)? TryGetEmptyCheck(SyntaxBase syntax)
    {
        if (SemanticModelHelper.TryGetNamedFunction(binder, typeManager.GetDeclaredType, SystemNamespaceType.BuiltInName, "empty", syntax)
            is not { Arguments.Length: 1 } functionCall)
        {
            return null;
        }

        var operand = functionCall.Arguments[0].Expression;
        return TryGetReference(operand) is { } reference ? (operand, reference) : null;
    }

    /// <summary>
    /// Returns a structural representation of the condition, so that equivalent conditions (for example, a resource's
    /// condition and a guard) can be matched as a whole.
    /// </summary>
    public FlowPredicate? TryGetPredicate(SyntaxBase syntax)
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

    /// <summary>
    /// Returns a comparison between a reference and a literal, using either exact (<c>==</c>, <c>!=</c>) or
    /// case-insensitive (<c>=~</c>, <c>!~</c>) operators. Only exact comparisons are recorded as value facts.
    /// </summary>
    public FlowEqualityCheck? TryGetLiteralComparison(SyntaxBase syntax)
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

    public FlowReference? TryGetReference(SyntaxBase syntax)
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

    public static bool ContainsSafeAccess(SyntaxBase syntax)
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

    public static (SyntaxBase expression, bool negated) UnwrapCondition(SyntaxBase syntax)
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

    public static (FlowPredicate Operand, bool Negated) UnwrapPredicate(FlowPredicate predicate)
    {
        var negated = false;
        while (predicate is NegatedPredicate negatedPredicate)
        {
            predicate = negatedPredicate.Operand;
            negated = !negated;
        }

        return (predicate, negated);
    }

    private FlowPredicate? TryGetComparisonPredicate(BinaryOperationSyntax syntax)
    {
        if (TryGetLiteralComparison(syntax) is not { } comparison)
        {
            return null;
        }

        FlowPredicate predicate = new LiteralComparisonPredicate(
            comparison.Reference, comparison.Operator, comparison.Literal);
        var negated = comparison.Negated;

        // `x == true` and `x` are the same condition only when x can't be null.
        if (comparison.Operator == BinaryOperator.Equals &&
            comparison.Literal is BooleanFlowLiteral { Value: var value } &&
            IsNonNullableBoolean(comparison.Operand))
        {
            predicate = new BooleanReferencePredicate(comparison.Reference);
            negated = value ? negated : !negated;
        }

        return negated ? new NegatedPredicate(predicate) : predicate;
    }

    private bool IsNonNullableBoolean(SyntaxBase syntax)
        // Use the declared type to avoid narrowing the operand or making predicate identity location-dependent.
        => typeManager.GetDeclaredType(syntax) is { } type &&
            type is not AnyType &&
            TypeValidator.AreTypesAssignable(type, LanguageConstants.Bool);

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

    private Symbol? TryGetTrackedSymbol(SyntaxBase syntax)
    {
        if (UnwrapParentheses(syntax) is not VariableAccessSyntax variable)
        {
            return null;
        }

        // Resource properties and module outputs are stable for the duration of a deployment, so guards on them are
        // reliable. Collections are excluded because their elements are only reachable through numeric indexes.
        return binder.GetSymbolInfo(variable) is ParameterSymbol or VariableSymbol or LocalVariableSymbol
            or ModuleSymbol { IsCollection: false } or ResourceSymbol { IsCollection: false }
            ? binder.GetSymbolInfo(variable)
            : null;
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
