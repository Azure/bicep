// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.CodeAction;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.Analyzers.Linter.Rules;

/// <summary>
/// Flags null checks, non-null assertions (<c>!</c>), safe access (<c>.?</c>) and null-coalescing (<c>??</c>) operators
/// that are redundant because the type checker (including conditional flow analysis, if enabled) proves the value can
/// never be null.
/// </summary>
public sealed class NoRedundantNullChecksRule : LinterRuleBase
{
    public new const string Code = "no-redundant-null-checks";

    public NoRedundantNullChecksRule() : base(
        code: Code,
        description: CoreResources.NoRedundantNullChecksRule_Description,
        LinterRuleCategory.BestPractice)
    { }

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.ConditionalFlowAnalysisEnabled)
        {
            yield break;
        }

        foreach (var syntax in SyntaxAggregator.Aggregate(model.Root.Syntax, s => s is NonNullAssertionSyntax or AccessExpressionSyntax { IsSafeAccess: true } or BinaryOperationSyntax))
        {
            var diagnostic = syntax switch
            {
                NonNullAssertionSyntax assertion when IsProvablyNonNull(model, assertion.BaseExpression)
                    => CreateRemovalDiagnostic(
                        diagnosticLevel,
                        assertion,
                        assertion.AssertionOperator.Span,
                        CoreResources.NoRedundantNullChecksRule_NonNullAssertionFix,
                        CoreResources.NoRedundantNullChecksRule_NonNullAssertionMessage),
                // A safe access makes the rest of its access chain null-tolerant at runtime (`a.?b.c` is emitted as
                // `tryGet(a, 'b', 'c')`), so it's only redundant if every access it covers is non-null.
                AccessExpressionSyntax { SafeAccessMarker: { } marker } access when IsProvablyNonNull(model, access.BaseExpression) && IsAccessChainNonNull(model, access)
                    => CreateRemovalDiagnostic(
                        diagnosticLevel,
                        access,
                        marker.Span,
                        CoreResources.NoRedundantNullChecksRule_SafeAccessFix,
                        CoreResources.NoRedundantNullChecksRule_SafeAccessMessage),
                BinaryOperationSyntax { Operator: BinaryOperator.Coalesce } coalesce when IsProvablyNonNull(model, coalesce.LeftExpression)
                    => CreateRemovalDiagnostic(
                        diagnosticLevel,
                        coalesce,
                        new TextSpan(coalesce.LeftExpression.GetEndPosition(), coalesce.GetEndPosition() - coalesce.LeftExpression.GetEndPosition()),
                        CoreResources.NoRedundantNullChecksRule_CoalesceFix,
                        CoreResources.NoRedundantNullChecksRule_CoalesceMessage),
                BinaryOperationSyntax { Operator: BinaryOperator.Equals or BinaryOperator.NotEquals } comparison
                    => AnalyzeNullComparison(model, diagnosticLevel, comparison),
                _ => null,
            };

            if (diagnostic is not null)
            {
                yield return diagnostic;
            }
        }
    }

    private Diagnostic CreateRemovalDiagnostic(DiagnosticLevel diagnosticLevel, SyntaxBase syntax, TextSpan toRemove, string fixTitle, string message)
        => CreateDiagnostic(diagnosticLevel, syntax.Span, message) with
        {
            Fixes = [new CodeFix(fixTitle, isPreferred: true, CodeFixKind.QuickFix, new CodeReplacement(toRemove, string.Empty))],
        };

    private Diagnostic? AnalyzeNullComparison(SemanticModel model, DiagnosticLevel diagnosticLevel, BinaryOperationSyntax comparison)
    {
        var operand = (SyntaxHelper.UnwrapParentheses(comparison.LeftExpression), SyntaxHelper.UnwrapParentheses(comparison.RightExpression)) switch
        {
            (NullLiteralSyntax, NullLiteralSyntax) => null,
            (var left, NullLiteralSyntax) => left,
            (NullLiteralSyntax, var right) => right,
            _ => null,
        };

        bool? isNull = operand switch
        {
            null => null,
            _ when IsProvablyNonNull(model, operand) => false,
            _ when ReferenceEquals(model.GetTypeInfo(operand), LanguageConstants.Null) => true,
            _ => null,
        };

        if (isNull is not { } operandIsNull)
        {
            return null;
        }

        var result = operandIsNull == (comparison.Operator == BinaryOperator.Equals);
        var message = string.Format(CoreResources.NoRedundantNullChecksRule_ComparisonMessageFormat, result ? LanguageConstants.TrueKeyword : LanguageConstants.FalseKeyword);

        if (TryGetEnclosingTernary(model, comparison) is not { } ternary)
        {
            return CreateDiagnostic(diagnosticLevel, comparison.Span, message);
        }

        var liveBranch = result ? ternary.TrueExpression : ternary.FalseExpression;
        var liveBranchText = model.SourceFile.Text.Substring(liveBranch.Span.Position, liveBranch.Span.Length);
        return CreateDiagnostic(diagnosticLevel, comparison.Span, message) with
        {
            Fixes = [new CodeFix(CoreResources.NoRedundantNullChecksRule_ComparisonFix, isPreferred: true, CodeFixKind.QuickFix, new CodeReplacement(ternary.Span, liveBranchText))],
        };
    }

    private static TernaryOperationSyntax? TryGetEnclosingTernary(SemanticModel model, SyntaxBase condition)
    {
        var current = condition;
        while (model.Binder.GetParent(current) is ParenthesizedExpressionSyntax parenthesized)
        {
            current = parenthesized;
        }

        return model.Binder.GetParent(current) is TernaryOperationSyntax ternary && ReferenceEquals(ternary.ConditionExpression, current)
            ? ternary
            : null;
    }

    /// <summary>
    /// Returns whether the expression is known to never evaluate to null at runtime. This is stricter than checking that
    /// its type isn't nullable, because the type checker erases nullability after reporting a possibly-null dereference,
    /// and doesn't model the null-tolerance that a safe access gives the rest of its access chain.
    /// </summary>
    private static bool IsProvablyNonNull(SemanticModel model, SyntaxBase expression)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return IsProvablyNonNull(model, parenthesized.Expression);
            case NonNullAssertionSyntax assertion:
                return IsProvablyNonNull(model, assertion.BaseExpression);
            case AccessExpressionSyntax { IsSafeAccess: true }:
                return false;
        }

        var type = model.GetTypeInfo(expression);
        if (!IsKnownNonNullable(type))
        {
            return false;
        }

        return (type, expression) switch
        {
            // `GetSymbolInfo` is null for collection elements such as `res[0]`, which aren't guaranteed to be deployed.
            (ResourceType or ModuleType, _) => model.GetSymbolInfo(expression) is Symbol symbol and (ResourceSymbol or ModuleSymbol) &&
                !SemanticModelHelper.IsPotentiallyDisabledResourceOrModule(model, symbol, expression),
            (_, AccessExpressionSyntax access) => IsProvablyNonNull(model, access.BaseExpression),
            _ => true,
        };
    }

    private static bool IsKnownNonNullable(TypeSymbol type)
        => type is not AnyType and not ErrorType &&
            !ReferenceEquals(type, LanguageConstants.Null) &&
            !TypeHelper.IsNullable(type);

    /// <summary>
    /// Returns whether the given access, and any accesses that are emitted as part of the same access chain (up to the
    /// next safe access), are non-null (assuming the base expression is non-null).
    /// </summary>
    private static bool IsAccessChainNonNull(SemanticModel model, AccessExpressionSyntax access)
    {
        if (!IsNonNullAccess(model, access))
        {
            return false;
        }

        SyntaxBase current = access;
        while (model.Binder.GetParent(current) is { } parent)
        {
            if (parent is AccessExpressionSyntax next)
            {
                if (!ReferenceEquals(next.BaseExpression, current) || !SemanticModelHelper.IsChainedAccessBase(model, current))
                {
                    // the chain ends here
                    return true;
                }

                if (next.IsSafeAccess)
                {
                    // the rest of the chain is covered by this safe access instead
                    return true;
                }

                if (!IsNonNullAccess(model, next))
                {
                    return false;
                }
            }

            current = parent;
        }

        return true;
    }

    /// <summary>
    /// Returns whether the given property access is non-null (assuming the base expression is non-null), because the
    /// property is always present and its type isn't nullable.
    /// </summary>
    private static bool IsNonNullAccess(SemanticModel model, AccessExpressionSyntax access)
    {
        if (access.TryGetPropertyName() is not { } propertyName)
        {
            return false;
        }

        var baseType = model.GetTypeInfo(access.BaseExpression);
        return (TypeHelper.TryRemoveNullability(baseType) ?? baseType) switch
        {
            ObjectType objectType => objectType.Properties.TryGetValue(propertyName, out var property) && TypeHelper.IsRequired(property),
            // Members of a deployed resource or module (e.g. `res.properties` or `mod.outputs`) are treated as present by the type checker.
            ResourceType { Body.Type: ObjectType body } => IsNonNullableMember(body, propertyName),
            ModuleType { Body.Type: ObjectType body } => IsNonNullableMember(body, propertyName),
            _ => false,
        };
    }

    private static bool IsNonNullableMember(ObjectType type, string propertyName)
        => type.Properties.TryGetValue(propertyName, out var property) && IsKnownNonNullable(property.TypeReference.Type);
}
