// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core;
using Bicep.Core.CodeAction;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.PrettyPrintV2;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;
using Bicep.LanguageServer.Features.Language.Completion;
using Bicep.LanguageServer.Features.Language.Completion.Snippets;
using static Bicep.LanguageServer.Features.Language.CodeAction.TypeStringifier;

namespace Bicep.LanguageServer.Features.Language.CodeAction;

/// <summary>
/// Offers quick fixes to declare missing symbols reported as BCP057 or BCP082.
/// </summary>
public class UndefinedSymbolCodeFixProvider(IReadOnlyList<IDiagnostic> overlappingDiagnostics) : ICodeFixProvider
{
    public IEnumerable<CodeFix> GetFixes(SemanticModel semanticModel, IReadOnlyList<SyntaxBase> matchingNodes)
    {
        var undefinedDiagnostics = overlappingDiagnostics
            .Where(d => d.Code is "BCP057" or "BCP082")
            .ToArray();

        if (undefinedDiagnostics.Length == 0)
        {
            return [];
        }

        var results = new List<CodeFix>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prettyPrintContext = PrettyPrinterV2Context.From(semanticModel);

        foreach (var diagnostic in undefinedDiagnostics)
        {
            var variableAccess = SyntaxMatcher.FindNodesMatchingOffsetExclusive(
                    semanticModel.Root.Syntax,
                    diagnostic.Span.Position)
                .OfType<VariableAccessSyntax>()
                .LastOrDefault();

            if (variableAccess is null || !variableAccess.Span.Equals(diagnostic.Span))
            {
                continue;
            }

            var name = variableAccess.Name.IdentifierName;
            if (!seen.Add(name) || !Lexer.IsValidIdentifier(name))
            {
                continue;
            }

            if (GetTopLevelStatement(semanticModel, variableAccess) is not { } parentStatement)
            {
                continue;
            }

            var declaredAssignment = semanticModel.GetDeclaredTypeAssignment(variableAccess);
            var contextInferredType = InferByContext(semanticModel, variableAccess);
            var effectiveType = NullIfErrorOrAny(declaredAssignment?.Reference.Type)
                ?? NullIfErrorOrAny(semanticModel.GetDeclaredType(variableAccess))
                ?? NullIfErrorOrAny(semanticModel.GetTypeInfo(variableAccess))
                ?? contextInferredType;

            var resourceDerivedType = TryGetModuleResourceDerivedType(semanticModel, variableAccess)
                ?? TryGetResourceInputTypeString(semanticModel, variableAccess);
            var userDefinedTypeName = resourceDerivedType is null
                ? TryGetUserDefinedTypeName(semanticModel, variableAccess, declaredAssignment)
                : null;
            var parameterTypeString = resourceDerivedType
                ?? userDefinedTypeName
                ?? StringifyType(effectiveType);

            var isSecureParameter = userDefinedTypeName is null && IsSecureAttachable(effectiveType);
            var isInsideParameterDefaultValue = IsInsideParameterDefaultValue(semanticModel, variableAccess);

            results.AddRange(CreateQuickFixes(
                semanticModel,
                prettyPrintContext,
                parentStatement,
                name,
                parameterTypeString,
                effectiveType,
                isSecureParameter,
                isInsideParameterDefaultValue));
        }

        return results;
    }

    private static IEnumerable<CodeFix> CreateQuickFixes(
        SemanticModel semanticModel,
        PrettyPrinterV2Context prettyPrintContext,
        StatementSyntax parentStatement,
        string name,
        string parameterTypeString,
        TypeSymbol? effectiveType,
        bool isSecureParameter,
        bool isInsideParameterDefaultValue)
    {
        if (semanticModel.SourceFile is BicepFile)
        {
            SyntaxBase[]? leadingNodes = isSecureParameter
                ? [SyntaxFactory.CreateDecorator(LanguageConstants.ParameterSecurePropertyName), SyntaxFactory.NewlineToken]
                : null;

            yield return CreateDeclarationFix(
                semanticModel.SourceFile,
                prettyPrintContext,
                parentStatement,
                $"Create parameter '{name}'",
                SyntaxFactory.CreateParameterDeclaration(
                    name,
                    new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier(parameterTypeString)),
                    leadingNodes: leadingNodes));
        }

        if (!isInsideParameterDefaultValue)
        {
            yield return CreateDeclarationFix(
                semanticModel.SourceFile,
                prettyPrintContext,
                parentStatement,
                $"Create variable '{name}'",
                SyntaxFactory.CreateVariableDeclaration(name, GetDefaultInitializer(effectiveType, [])));
        }
    }

    private static bool IsSecureAttachable(TypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        var nonNullable = TypeHelper.TryRemoveNullability(type) ?? type;
        return nonNullable.ValidationFlags.HasFlag(TypeSymbolValidationFlags.IsSecure)
            && TypeHelper.TryGetArmPrimitiveType(nonNullable) is StringType or ObjectType;
    }

    private static bool IsInsideParameterDefaultValue(SemanticModel semanticModel, SyntaxBase node)
    {
        for (var current = semanticModel.Binder.GetParent(node); current is not null; current = semanticModel.Binder.GetParent(current))
        {
            if (current is ParameterDefaultValueSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private static CodeFix CreateDeclarationFix(
        BicepSourceFile sourceFile,
        PrettyPrinterV2Context prettyPrintContext,
        StatementSyntax parentStatement,
        string title,
        StatementSyntax declarationSyntax)
    {
        var (offset, insertBefore, insertAfter) = DeclarationInsertionHelper.FindOffsetToInsertNewDeclaration(
            sourceFile,
            parentStatement,
            parentStatement.Span.Position,
            declarationSyntax.GetType());

        var text = FormatDeclaration(declarationSyntax, prettyPrintContext, insertBefore, insertAfter);
        return new CodeFix(title, isPreferred: false, CodeFixKind.QuickFix, new CodeReplacement(new TextSpan(offset, 0), text));
    }

    private static string FormatDeclaration(
        StatementSyntax declarationSyntax,
        PrettyPrinterV2Context prettyPrintContext,
        bool insertNewlineBefore,
        bool insertNewlineAfter)
    {
        var rawText = PrettyPrinterV2.Print(declarationSyntax, prettyPrintContext);
        var reparsed = new Parser(rawText).Program();
        var declarationText = PrettyPrinterV2.Print(reparsed, prettyPrintContext).TrimEnd() + prettyPrintContext.Newline;

        if (insertNewlineBefore)
        {
            declarationText = prettyPrintContext.Newline + declarationText;
        }

        if (insertNewlineAfter)
        {
            declarationText += prettyPrintContext.Newline;
        }

        return declarationText;
    }

    private static string StringifyType(TypeSymbol? type) =>
        Stringify(type, typeProperty: null, Strictness.Medium, removeTopLevelNullability: true);

    private static SyntaxBase GetDefaultInitializer(TypeSymbol? type, HashSet<TypeSymbol> visited)
    {
        if (type is null)
        {
            return SyntaxFactory.CreateStringLiteral(string.Empty);
        }

        if (!visited.Add(type))
        {
            return SyntaxFactory.CreateObject([]);
        }

        try
        {
            if (TypeHelper.TryRemoveNullability(type) is { } nonNullable)
            {
                return GetDefaultInitializer(nonNullable, visited);
            }

            return type switch
            {
                BooleanLiteralType lit => SyntaxFactory.CreateBooleanLiteral(lit.Value),
                BooleanType => SyntaxFactory.CreateBooleanLiteral(false),
                IntegerLiteralType lit => SyntaxFactory.CreatePositiveOrNegativeInteger(lit.Value),
                IntegerType => SyntaxFactory.CreateIntegerLiteral(0),
                StringLiteralType lit => SyntaxFactory.CreateStringLiteral(lit.RawStringValue),
                StringType => SyntaxFactory.CreateStringLiteral(string.Empty),
                ArrayType => SyntaxFactory.CreateArray([]),
                ObjectType obj => RequiredPropertiesSyntaxBuilder.Build(obj, (prop, _) => GetDefaultInitializer(prop.TypeReference.Type, visited)),
                DiscriminatedObjectType disc when disc.UnionMembersByKey.OrderBy(kvp => kvp.Key, StringComparer.Ordinal).FirstOrDefault().Value is { } member =>
                    GetDefaultInitializer(member, visited),
                DiscriminatedObjectType disc => RequiredPropertiesSyntaxBuilder.Build(disc, () => SyntaxFactory.CreateStringLiteral(string.Empty)),
                UnionType union when union.Members.FirstOrDefault(m => m.Type is not NullType)?.Type is { } member => GetDefaultInitializer(member, visited),
                UnionType => SyntaxFactory.CreateNullLiteral(),
                _ => SyntaxFactory.CreateStringLiteral(string.Empty),
            };
        }
        finally
        {
            visited.Remove(type);
        }
    }

    private static StatementSyntax? GetTopLevelStatement(SemanticModel semanticModel, SyntaxBase node)
    {
        StatementSyntax? topLevel = null;
        for (SyntaxBase? current = node; current is not null; current = semanticModel.Binder.GetParent(current))
        {
            if (current is StatementSyntax statement)
            {
                topLevel = statement;
            }
        }

        return topLevel;
    }

    private static SyntaxBase UnwrapParentheses(SemanticModel semanticModel, SyntaxBase node)
    {
        var current = node;
        while (semanticModel.Binder.GetParent(current) is ParenthesizedExpressionSyntax parenthesized)
        {
            current = parenthesized;
        }

        return current;
    }

    private static string? TryGetResourceInputTypeString(SemanticModel semanticModel, VariableAccessSyntax variableAccess)
    {
        var unwrapped = UnwrapParentheses(semanticModel, variableAccess);
        return semanticModel.Binder.GetParent(unwrapped) is ObjectPropertySyntax parentProperty && ReferenceEquals(parentProperty.Value, unwrapped)
            ? TryGetResourceDerivedTypeName(semanticModel, parentProperty, includeUnionTypes: true)
            : null;
    }

    private static string? TryGetUserDefinedTypeName(SemanticModel semanticModel, VariableAccessSyntax variableAccess, DeclaredTypeAssignment? assignment)
    {
        if (TryGetTypeAliasName(semanticModel, assignment?.DeclaringSyntax) is { } declaredTypeName)
        {
            return declaredTypeName;
        }

        var unwrapped = UnwrapParentheses(semanticModel, variableAccess);
        return semanticModel.Binder.GetParent(unwrapped) switch
        {
            OutputDeclarationSyntax output when ReferenceEquals(output.Value, unwrapped) => TryGetTypeAliasName(semanticModel, output.Type),
            VariableDeclarationSyntax variable when ReferenceEquals(variable.Value, unwrapped) => TryGetTypeAliasName(semanticModel, variable.Type),
            ParameterDefaultValueSyntax defaultVal when ReferenceEquals(defaultVal.DefaultValue, unwrapped) &&
                semanticModel.Binder.GetParent(defaultVal) is ParameterDeclarationSyntax param => TryGetTypeAliasName(semanticModel, param.Type),
            _ => null,
        };
    }

    private static string? TryGetTypeAliasName(SemanticModel semanticModel, SyntaxBase? typeSyntax) => typeSyntax switch
    {
        NullableTypeSyntax nullable => TryGetTypeAliasName(semanticModel, nullable.Base) is { } inner ? $"{inner}?" : null,
        TypeVariableAccessSyntax access when semanticModel.Binder.GetSymbolInfo(access) is TypeAliasSymbol or ImportedTypeSymbol => access.Name.IdentifierName,
        _ => null,
    };

    private static string? TryGetModuleResourceDerivedType(SemanticModel semanticModel, VariableAccessSyntax variableAccess)
    {
        var unwrapped = UnwrapParentheses(semanticModel, variableAccess);
        if (semanticModel.Binder.GetParent(unwrapped) is not ObjectPropertySyntax paramProp ||
            !ReferenceEquals(paramProp.Value, unwrapped) ||
            paramProp.TryGetKeyText() is not { } moduleParamName ||
            semanticModel.Binder.GetParent(paramProp) is not ObjectSyntax paramsObj ||
            semanticModel.Binder.GetParent(paramsObj) is not ObjectPropertySyntax paramsProp ||
            !ReferenceEquals(paramsProp.Value, paramsObj) ||
            !LanguageConstants.IdentifierComparer.Equals(paramsProp.TryGetKeyText(), LanguageConstants.ModuleParamsPropertyName) ||
            semanticModel.Binder.GetParent(paramsProp) is not ObjectSyntax moduleBody)
        {
            return null;
        }

        var bodyParent = semanticModel.Binder.GetParent(moduleBody);
        while (bodyParent is IfConditionSyntax or ForSyntax)
        {
            bodyParent = semanticModel.Binder.GetParent(bodyParent);
        }

        if (bodyParent is not ModuleDeclarationSyntax moduleDecl ||
            semanticModel.Binder.GetSymbolInfo(moduleDecl) is not ModuleSymbol moduleSymbol ||
            !moduleSymbol.TryGetSemanticModel().IsSuccess(out var targetModel, out _) ||
            targetModel is not SemanticModel bicepModuleModel ||
            bicepModuleModel.SourceFile is not BicepSourceFile moduleFile)
        {
            return null;
        }

        var paramSyntax = moduleFile.ProgramSyntax.Declarations
            .OfType<ParameterDeclarationSyntax>()
            .FirstOrDefault(p => LanguageConstants.IdentifierComparer.Equals(p.Name.IdentifierName, moduleParamName));

        if (paramSyntax?.Type is not { } typeSyntax ||
            !SyntaxAggregator.AggregateByType<ParameterizedTypeInstantiationSyntaxBase>(typeSyntax).Any() ||
            SyntaxAggregator.AggregateByType<TypeVariableAccessSyntax>(typeSyntax).Any(t => bicepModuleModel.Binder.GetSymbolInfo(t) is TypeAliasSymbol or ImportedTypeSymbol))
        {
            return null;
        }

        var text = moduleFile.Text.Substring(typeSyntax.Span.Position, typeSyntax.Span.Length).Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static TypeSymbol? InferByContext(SemanticModel semanticModel, VariableAccessSyntax variableAccess)
    {
        var unwrapped = UnwrapParentheses(semanticModel, variableAccess);
        return semanticModel.Binder.GetParent(unwrapped) switch
        {
            BinaryOperationSyntax binary => binary.Operator switch
            {
                BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr => LanguageConstants.Bool,
                BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply or BinaryOperator.Divide or BinaryOperator.Modulo => LanguageConstants.Int,
                BinaryOperator.LessThan or BinaryOperator.LessThanOrEqual or BinaryOperator.GreaterThan or BinaryOperator.GreaterThanOrEqual =>
                    GetOtherOperandPrimitiveType(semanticModel, binary, unwrapped) is (StringType or IntegerType) and var primitive ? primitive : null,
                BinaryOperator.Equals or BinaryOperator.NotEquals or BinaryOperator.EqualsInsensitive or BinaryOperator.NotEqualsInsensitive =>
                    GetOtherOperandPrimitiveType(semanticModel, binary, unwrapped) is (StringType or IntegerType or BooleanType) and var primitive ? primitive : null,
                _ => null,
            },
            UnaryOperationSyntax { Operator: UnaryOperator.Not } => LanguageConstants.Bool,
            UnaryOperationSyntax { Operator: UnaryOperator.Minus } => LanguageConstants.Int,
            TernaryOperationSyntax ternary when ReferenceEquals(ternary.ConditionExpression, unwrapped) => LanguageConstants.Bool,
            IfConditionSyntax ifCond when ReferenceEquals(ifCond.ConditionExpression, unwrapped) => LanguageConstants.Bool,
            StringSyntax str when str.Expressions.Any(e => ReferenceEquals(e, unwrapped)) => LanguageConstants.String,
            ForSyntax forSyntax when ReferenceEquals(forSyntax.Expression, unwrapped) => LanguageConstants.Array,
            ObjectPropertySyntax prop when ReferenceEquals(prop.Value, unwrapped) => NullIfErrorOrAny(semanticModel.GetDeclaredType(prop)),
            ArrayItemSyntax item when ReferenceEquals(item.Value, unwrapped) => NullIfErrorOrAny(semanticModel.GetDeclaredType(item)),
            OutputDeclarationSyntax output when ReferenceEquals(output.Value, unwrapped) => NullIfErrorOrAny(semanticModel.GetDeclaredType(output)),
            VariableDeclarationSyntax variable when ReferenceEquals(variable.Value, unwrapped) => NullIfErrorOrAny(semanticModel.GetDeclaredType(variable)),
            ParameterDefaultValueSyntax defaultVal when ReferenceEquals(defaultVal.DefaultValue, unwrapped) &&
                semanticModel.Binder.GetParent(defaultVal) is ParameterDeclarationSyntax param => NullIfErrorOrAny(semanticModel.GetDeclaredType(param)),
            _ => NullIfErrorOrAny(semanticModel.GetDeclaredType(unwrapped)),
        };
    }

    private static TypeSymbol? GetOtherOperandPrimitiveType(SemanticModel semanticModel, BinaryOperationSyntax binary, SyntaxBase currentOperand) =>
        TypeHelper.TryGetArmPrimitiveType(
            semanticModel.GetTypeInfo(ReferenceEquals(binary.LeftExpression, currentOperand) ? binary.RightExpression : binary.LeftExpression));
}
