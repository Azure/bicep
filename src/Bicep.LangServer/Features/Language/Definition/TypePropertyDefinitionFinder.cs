// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using Bicep.Core;
using Bicep.Core.Navigation;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;
using Bicep.LanguageServer.Extensions;
using OmniSharp.Extensions.LanguageServer.Protocol;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Bicep.LanguageServer.Features.Language.Definition;

public readonly record struct ImportedBicepDeclaration(SemanticModel Model, DocumentUri Uri, DeclaredSymbol Declaration);

public delegate ImportedBicepDeclaration? ImportedDeclarationLookup(
    SourceFileGrouping grouping, ISemanticModel sourceModel, string? originalSymbolName, IArtifactReferenceSyntax enclosingDeclaration);

/// <summary>
/// Finds where a property is declared in a user-defined type. Types don't record their declaring syntax, so this walks type syntax instead.
/// A property may have several definitions when it belongs to a discriminated union whose variant isn't known.
/// </summary>
public class TypePropertyDefinitionFinder(SemanticModel entrypoint, DocumentUri entrypointUri, ImportedDeclarationLookup tryGetImportedDeclaration)
{
    public readonly record struct PropertyDefinition(DocumentUri Uri, Range Range);

    /// <summary>Type syntax, along with the file that contains it.</summary>
    private readonly record struct TypeCandidate(SemanticModel Model, DocumentUri Uri, SyntaxBase Type);

    private readonly record struct PropertyCandidate(SyntaxBase Key, TypeCandidate Value);

    private delegate string? DiscriminatorLookup(string discriminatorKey);

    private static readonly DiscriminatorLookup UnknownDiscriminator = _ => null;

    /// <param name="syntax">An object property, or a property access on a value or a type.</param>
    public IEnumerable<PropertyDefinition> Find(SyntaxBase syntax)
    {
        var properties = syntax is TypePropertyAccessSyntax typeAccess
            ? FindProperties(InEntrypoint(typeAccess.BaseExpression), typeAccess.PropertyName.IdentifierName, UnknownDiscriminator)
            : FindProperties(syntax);

        return properties
            .Select(property => new PropertyDefinition(property.Value.Uri, property.Key.ToRange(property.Value.Model.SourceFile.LineStarts)))
            .Distinct();
    }

    private IEnumerable<PropertyCandidate> FindProperties(SyntaxBase syntax) => syntax switch
    {
        ObjectPropertySyntax property when entrypoint.Binder.GetParent(property) is ObjectSyntax @object =>
            FindProperties(GetExpectedTypes(@object), property.TryGetKeyText(), key => (@object.TryGetPropertyByName(key)?.Value as StringSyntax)?.TryGetLiteralValue()),
        AccessExpressionSyntax access => FindProperties(GetExpressionTypes(access.BaseExpression), access),
        _ => [],
    };

    private IEnumerable<PropertyCandidate> FindProperties(IEnumerable<TypeCandidate> baseTypes, AccessExpressionSyntax access)
        => FindProperties(baseTypes, GetPropertyName(access), key => GetDiscriminatorValue(entrypoint.GetTypeInfo(access.BaseExpression), key));

    private IEnumerable<PropertyCandidate> FindProperties(IEnumerable<TypeCandidate> types, string? name, DiscriminatorLookup getDiscriminator)
    {
        foreach (var candidate in Resolve(types, getDiscriminator))
        {
            if (candidate.Type is not ObjectTypeSyntax type)
            {
                continue;
            }

            if (name is not null && type.Properties.FirstOrDefault(property => property.TryGetKeyText() == name) is { } property)
            {
                yield return new(property.Key, candidate with { Type = property.Value });
            }
            else if (type.AdditionalProperties is { } additionalProperties)
            {
                yield return new(additionalProperties.Asterisk, candidate with { Type = additionalProperties.Value });
            }
        }
    }

    /// <summary>Gets the types declared for the value of an expression.</summary>
    private IEnumerable<TypeCandidate> GetExpressionTypes(SyntaxBase expression) => SyntaxHelper.UnwrapParenthesesAndNonNullAssertions(expression) switch
    {
        ArrayAccessSyntax access => GetArrayAccessTypes(access),
        PropertyAccessSyntax access => FindProperties(access).Select(property => property.Value).Concat(GetModuleOutputTypes(access)),
        VariableAccessSyntax variable => entrypoint.GetSymbolInfo(variable) switch
        {
            ParameterSymbol parameter => InEntrypoint(parameter.DeclaringParameter.Type),
            VariableSymbol { DeclaringVariable.Type: { } type } => InEntrypoint(type),
            LocalVariableSymbol { DeclaredTypeSyntax: { } type } => InEntrypoint(type),
            LocalVariableSymbol { LocalKind: LocalKind.ForExpressionItemVariable } item when TryGetLoop(item) is { } loop => GetItemTypes(GetExpressionTypes(loop.Expression)),
            _ => [],
        },
        _ => [],
    };

    private IEnumerable<TypeCandidate> GetArrayAccessTypes(ArrayAccessSyntax access)
    {
        // Evaluate the base once. Doing so for each lookup would take exponential time for chained accesses.
        var baseTypes = GetExpressionTypes(access.BaseExpression).ToArray();

        // The base is either an array or an object, so at most one of these applies to each candidate.
        return GetItemTypes(baseTypes).Concat(FindProperties(baseTypes, access).Select(property => property.Value));
    }

    /// <summary>Gets the types declared for the position that a value occupies.</summary>
    private IEnumerable<TypeCandidate> GetExpectedTypes(SyntaxBase value) => entrypoint.Binder.GetParent(value) switch
    {
        ParameterDeclarationSyntax parameter => InEntrypoint(parameter.Type),
        OutputDeclarationSyntax output => InEntrypoint(output.Type),
        VariableDeclarationSyntax { Type: { } type } => InEntrypoint(type),
        TypedLambdaSyntax lambda when lambda.Body == value => InEntrypoint(lambda.ReturnType),
        ParameterAssignmentSyntax assignment => GetParameterTypes(entrypoint.Root.TryGetBicepFileSemanticModelViaUsing().TryUnwrap(), assignment.Name.IdentifierName),
        ParameterDefaultValueSyntax defaultValue => GetExpectedTypes(defaultValue),
        ParenthesizedExpressionSyntax parenthesized => GetExpectedTypes(parenthesized),
        TernaryOperationSyntax ternary when ternary.ConditionExpression != value => GetExpectedTypes(ternary),
        ForSyntax @for when @for.Body == value => GetItemTypes(GetExpectedTypes(@for)),
        ArrayItemSyntax item when entrypoint.Binder.GetParent(item) is ArraySyntax array => GetItemTypes(GetExpectedTypes(array)),
        ObjectPropertySyntax property => FindProperties(property).Select(candidate => candidate.Value).Concat(GetModuleParameterTypes(property)),
        _ => [],
    };

    private static IEnumerable<TypeCandidate> GetParameterTypes(ISemanticModel? model, string? name)
        => model is SemanticModel bicepModel && bicepModel.Root.ParameterDeclarations.FirstOrDefault(parameter => parameter.Name == name) is { } parameter
            ? InFile(bicepModel, parameter.DeclaringParameter.Type)
            : [];

    // module.outputs.<name> or modules[index].outputs.<name>
    private IEnumerable<TypeCandidate> GetModuleOutputTypes(PropertyAccessSyntax access)
    {
        if (SyntaxHelper.UnwrapParenthesesAndNonNullAssertions(access.BaseExpression) is not PropertyAccessSyntax { PropertyName.IdentifierName: LanguageConstants.ModuleOutputsPropertyName } outputs)
        {
            return [];
        }

        var module = SyntaxHelper.UnwrapParenthesesAndNonNullAssertions(outputs.BaseExpression);
        if (module is ArrayAccessSyntax item)
        {
            module = SyntaxHelper.UnwrapParenthesesAndNonNullAssertions(item.BaseExpression);
        }

        return TryGetModuleModel(module) is SemanticModel model &&
            model.Root.OutputDeclarations.FirstOrDefault(output => output.Name == access.PropertyName.IdentifierName) is { } output
            ? InFile(model, output.DeclaringOutput.Type)
            : [];
    }

    // module foo '...' = { params: { <name>: ... } }
    private IEnumerable<TypeCandidate> GetModuleParameterTypes(ObjectPropertySyntax property)
    {
        if (entrypoint.Binder.GetParent(property) is not ObjectSyntax @params ||
            entrypoint.Binder.GetParent(@params) is not ObjectPropertySyntax paramsProperty ||
            paramsProperty.TryGetKeyText() != LanguageConstants.ModuleParamsPropertyName ||
            entrypoint.Binder.GetParent(paramsProperty) is not ObjectSyntax body)
        {
            return [];
        }

        var parent = entrypoint.Binder.GetParent(body);
        while (parent is ForSyntax or IfConditionSyntax or ParenthesizedExpressionSyntax)
        {
            parent = entrypoint.Binder.GetParent(parent);
        }

        return parent is ModuleDeclarationSyntax module ? GetParameterTypes(TryGetModuleModel(module), property.TryGetKeyText()) : [];
    }

    private ISemanticModel? TryGetModuleModel(SyntaxBase module)
        => (entrypoint.GetSymbolInfo(module) as ModuleSymbol)?.TryGetSemanticModel().TryUnwrap();

    private IEnumerable<TypeCandidate> GetItemTypes(IEnumerable<TypeCandidate> types)
    {
        foreach (var candidate in Resolve(types, UnknownDiscriminator))
        {
            if (candidate.Type is ArrayTypeSyntax array)
            {
                yield return candidate with { Type = array.Item.Value };
            }
        }
    }

    private IEnumerable<TypeCandidate> Resolve(IEnumerable<TypeCandidate> types, DiscriminatorLookup getDiscriminator)
        => types.SelectMany(type => Resolve(type, getDiscriminator)).Distinct();

    /// <summary>Follows aliases, type accesses and unions until reaching the underlying type syntax.</summary>
    private IEnumerable<TypeCandidate> Resolve(TypeCandidate candidate, DiscriminatorLookup getDiscriminator)
    {
        TypeCandidate With(SyntaxBase type) => candidate with { Type = type };

        return candidate.Type switch
        {
            NullableTypeSyntax nullable => Resolve(With(nullable.Base), getDiscriminator),
            NonNullableTypeSyntax nonNullable => Resolve(With(nonNullable.Base), getDiscriminator),
            ParenthesizedTypeSyntax parenthesized => Resolve(With(parenthesized.Expression), getDiscriminator),
            TypeVariableAccessSyntax or TypePropertyAccessSyntax when TryResolveAlias(candidate) is { } aliased => Resolve(aliased, getDiscriminator),
            TypePropertyAccessSyntax access => Resolve(
                FindProperties([With(access.BaseExpression)], access.PropertyName.IdentifierName, UnknownDiscriminator).Select(property => property.Value), getDiscriminator),
            UnionTypeSyntax union when candidate.Model.GetDeclaredType(union) is DiscriminatedObjectType { DiscriminatorKey: var key } =>
                SelectVariants(Resolve(union.Members.Select(member => With(member.Value)), getDiscriminator), key, getDiscriminator(key)),
            _ => [candidate],
        };
    }

    private static IEnumerable<TypeCandidate> SelectVariants(IEnumerable<TypeCandidate> variants, string discriminatorKey, string? discriminatorValue)
        => discriminatorValue is null
            ? variants
            : variants.Where(variant => GetDiscriminatorValue(variant.Model.GetDeclaredType(variant.Type), discriminatorKey) == discriminatorValue);

    private TypeCandidate? TryResolveAlias(TypeCandidate candidate)
    {
        var model = candidate.Model;
        var symbol = model.GetSymbolInfo(candidate.Type);
        var imported = candidate.Type switch
        {
            TypeVariableAccessSyntax when symbol is ImportedTypeSymbol named =>
                tryGetImportedDeclaration(model.SourceFileGrouping, named.SourceModel, named.OriginalSymbolName, named.EnclosingDeclaration),
            TypePropertyAccessSyntax access when model.GetSymbolInfo(access.BaseExpression) is WildcardImportSymbol wildcard =>
                tryGetImportedDeclaration(model.SourceFileGrouping, wildcard.SourceModel, access.PropertyName.IdentifierName, wildcard.EnclosingDeclaration),
            _ => null,
        };

        if (imported is { } target)
        {
            candidate = candidate with { Model = target.Model, Uri = target.Uri };
            symbol = target.Declaration;
        }

        // Following an alias that is part of a cycle would never terminate.
        return symbol is TypeAliasSymbol alias && candidate.Model.Binder.TryGetCycle(alias) is null
            ? candidate with { Type = alias.Value }
            : null;
    }

    private static IEnumerable<TypeCandidate> InFile(SemanticModel model, SyntaxBase type) => [new(model, model.SourceFile.FileHandle.Uri.ToDocumentUri(), type)];

    private IEnumerable<TypeCandidate> InEntrypoint(SyntaxBase type) => [new(entrypoint, entrypointUri, type)];

    private ForSyntax? TryGetLoop(LocalVariableSymbol item) => entrypoint.Binder.GetParent(item.DeclaringSyntax) switch
    {
        // [for (item, index) in items: ...]
        VariableBlockSyntax block => entrypoint.Binder.GetParent(block) as ForSyntax,
        var parent => parent as ForSyntax,
    };

    private static string? GetDiscriminatorValue(TypeSymbol? type, string discriminatorKey)
        => ((type as ObjectType)?.Properties.GetValueOrDefault(discriminatorKey)?.TypeReference.Type as StringLiteralType)?.RawStringValue;

    private static string? GetPropertyName(AccessExpressionSyntax access) => access switch
    {
        PropertyAccessSyntax property => property.PropertyName.IdentifierName,
        _ => (access.IndexExpression as StringSyntax)?.TryGetLiteralValue(),
    };
}
