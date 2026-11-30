// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Numerics;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;

namespace Bicep.Core.TypeSystem;

public record FlowState
{
    internal ImmutableDictionary<FlowPredicate, bool> PredicateValues { get; init; } = [];

    /// <summary>
    /// For each reference, the literal values it is known to equal or not to equal. Each entry maps a literal to
    /// whether the reference is equal to it. A non-null reference is recorded as not equal to <see cref="NullFlowLiteral"/>.
    /// </summary>
    internal ImmutableDictionary<FlowReference, ImmutableDictionary<FlowLiteral, bool>> ValueConstraints { get; init; } = [];

    public static FlowState Empty { get; } = new();
}

/// <summary>
/// A variable, parameter or local, optionally followed by a chain of literal property names.
/// </summary>
public abstract record FlowReference;

public sealed record SymbolFlowReference(Symbol Symbol) : FlowReference;

public sealed record PropertyFlowReference(FlowReference Parent, string PropertyName) : FlowReference;

internal abstract record FlowPredicate;

internal sealed record BooleanReferencePredicate(FlowReference Reference) : FlowPredicate;

internal sealed record BooleanLiteralPredicate(bool Value) : FlowPredicate;

internal sealed record LiteralComparisonPredicate(
    FlowReference Reference,
    BinaryOperator Operator,
    FlowLiteral Literal) : FlowPredicate;

internal sealed record EmptyPredicate(FlowReference Reference) : FlowPredicate;

internal abstract record FlowLiteral;

internal sealed record NullFlowLiteral : FlowLiteral
{
    public static NullFlowLiteral Instance { get; } = new();
}

internal sealed record BooleanFlowLiteral(bool Value) : FlowLiteral;

internal sealed record IntegerFlowLiteral(BigInteger Value) : FlowLiteral;

internal sealed record StringFlowLiteral(string Value) : FlowLiteral;

internal sealed record LogicalPredicate(BinaryOperator Operator, FlowPredicate Left, FlowPredicate Right) : FlowPredicate;

internal sealed record NegatedPredicate(FlowPredicate Operand) : FlowPredicate;
