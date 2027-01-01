// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Semantics;
using Bicep.Core.Syntax;

namespace Bicep.Core.TypeSystem;

/// <summary>
/// Follows local type aliases and member accesses without invoking type resolution.
/// </summary>
internal sealed class TypeMemberAccessSyntaxResolver(Func<SyntaxBase, Symbol?> getSymbolInfo)
{
    public SyntaxBase? TryGetReferencedSyntax(SyntaxBase syntax)
        => TryGetReferencedSyntax(syntax, new HashSet<SyntaxBase>());

    private SyntaxBase? TryGetReferencedSyntax(SyntaxBase syntax, HashSet<SyntaxBase> visited) => syntax switch
    {
        TypePropertyAccessSyntax property => GetProperty(property.BaseExpression, property.PropertyName.IdentifierName, visited),
        TypeArrayAccessSyntax { IndexExpression: StringSyntax index } access when index.TryGetLiteralValue() is { } name
            => GetProperty(access.BaseExpression, name, visited),
        TypeArrayAccessSyntax { IndexExpression: IntegerLiteralSyntax index } access
            when ResolveBase(access.BaseExpression, visited) is TupleTypeSyntax tuple
            => index.Value < (ulong)tuple.Items.Count() ? tuple.Items.ElementAt((int)index.Value).Value : null,
        TypeAdditionalPropertiesAccessSyntax access when ResolveBase(access.BaseExpression, visited) is ObjectTypeSyntax obj
            => obj.AdditionalProperties?.Value,
        TypeItemsAccessSyntax access when ResolveBase(access.BaseExpression, visited) is ArrayTypeSyntax array
            => array.Item.Value,
        _ => null,
    };

    private SyntaxBase? GetProperty(SyntaxBase baseExpression, string name, HashSet<SyntaxBase> visited)
        => ResolveBase(baseExpression, visited) is ObjectTypeSyntax obj
            ? obj.Properties.FirstOrDefault(property => property.TryGetKeyText() == name)?.Value
            : null;

    private SyntaxBase? ResolveBase(SyntaxBase syntax, HashSet<SyntaxBase> visited)
    {
        if (!visited.Add(syntax))
        {
            return null;
        }

        try
        {
            return syntax switch
            {
                TypeVariableAccessSyntax access when getSymbolInfo(access) is TypeAliasSymbol alias
                    => ResolveBase(alias.DeclaringType.Value, visited),
                ParenthesizedTypeSyntax parenthesized => ResolveBase(parenthesized.Expression, visited),
                NullableTypeSyntax nullable => ResolveBase(nullable.Base, visited),
                NonNullableTypeSyntax nonNullable => ResolveBase(nonNullable.Base, visited),
                UnionTypeSyntax union => ResolveNullableUnion(union, visited),
                TypePropertyAccessSyntax or TypeArrayAccessSyntax or TypeAdditionalPropertiesAccessSyntax or TypeItemsAccessSyntax
                    => TryGetReferencedSyntax(syntax, visited) is { } referenced ? ResolveBase(referenced, visited) : null,
                _ => syntax,
            };
        }
        finally
        {
            visited.Remove(syntax);
        }
    }

    private SyntaxBase? ResolveNullableUnion(UnionTypeSyntax union, HashSet<SyntaxBase> visited)
    {
        SyntaxBase? nonNullMember = null;
        foreach (var member in union.Members)
        {
            var resolved = ResolveBase(member.Value, visited);
            if (resolved is NullTypeLiteralSyntax)
            {
                continue;
            }

            if (resolved is null || (nonNullMember is not null && nonNullMember != resolved))
            {
                return null;
            }

            nonNullMember = resolved;
        }

        return nonNullMember;
    }
}
