// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem.Types;
using Bicep.Core.Utils;

namespace Bicep.Core.TypeSystem;

public sealed class CyclicTypeCheckVisitor : AstVisitor
{
    private readonly Func<SyntaxBase, TypeSymbol?> getDeclaredType;
    private readonly List<SyntaxBase> declarationAccesses;
    private readonly TypeMemberAccessSyntaxResolver memberAccessResolver;
    private readonly HashSet<SyntaxBase> visitingMemberAccesses = new();

    public static ImmutableDictionary<TypeAliasSymbol, ImmutableArray<TypeAliasSymbol>> FindCycles(IBinder binder, Func<SyntaxBase, TypeSymbol?> getDeclaredType)
    {
        Dictionary<TypeAliasSymbol, IEnumerable<SyntaxBase>> declarationAccessDict = new();
        foreach (var typeAliasSymbol in binder.FileSymbol.TypeDeclarations)
        {
            // Cycles detected from syntax already have diagnostics from the binder.
            if (binder.TryGetCycle(typeAliasSymbol) is not null)
            {
                continue;
            }

            var visitor = new CyclicTypeCheckVisitor(binder, getDeclaredType);
            visitor.VisitTypeDeclarationSyntax(typeAliasSymbol.DeclaringType);
            declarationAccessDict[typeAliasSymbol] = visitor.DeclarationAccesses;
        }

        return FindCycles(binder, declarationAccessDict);
    }

    private static ImmutableDictionary<TypeAliasSymbol, ImmutableArray<TypeAliasSymbol>>
    FindCycles(IBinder binder, IDictionary<TypeAliasSymbol, IEnumerable<SyntaxBase>> declarationAccessDict)
    {
        var symbolGraph = declarationAccessDict
            .SelectMany(kvp => kvp.Value.Select(binder.GetSymbolInfo).OfType<TypeAliasSymbol>().Select(x => (kvp.Key, x)))
            .ToLookup(x => x.Item1, x => x.Item2);

        return CycleDetector<TypeAliasSymbol>.FindCycles(symbolGraph);
    }

    private CyclicTypeCheckVisitor(IBinder binder, Func<SyntaxBase, TypeSymbol?> getDeclaredType)
    {
        memberAccessResolver = new(binder.GetSymbolInfo);
        this.getDeclaredType = getDeclaredType;
        declarationAccesses = new();
    }

    private IEnumerable<SyntaxBase> DeclarationAccesses => declarationAccesses;

    public override void VisitVariableAccessSyntax(VariableAccessSyntax syntax)
        => declarationAccesses.Add(syntax);

    public override void VisitTypeVariableAccessSyntax(TypeVariableAccessSyntax syntax)
        => declarationAccesses.Add(syntax);

    public override void VisitParameterizedTypeInstantiationSyntax(ParameterizedTypeInstantiationSyntax syntax)
    {
        declarationAccesses.Add(syntax);
        base.VisitParameterizedTypeInstantiationSyntax(syntax);
    }

    public override void VisitArrayTypeMemberSyntax(ArrayTypeMemberSyntax syntax)
    {
        VisitContainedTypeSyntax(syntax, base.VisitArrayTypeMemberSyntax);
    }

    public override void VisitObjectTypePropertySyntax(ObjectTypePropertySyntax syntax)
        => VisitContainedTypeSyntax(syntax, base.VisitObjectTypePropertySyntax);

    // An additional properties type notation always permits zero or more additional properties of the specified type, so
    // recursion is permitted here even if the specified type is non-nullable.
    public override void VisitObjectTypeAdditionalPropertiesSyntax(ObjectTypeAdditionalPropertiesSyntax syntax) { }

    public override void VisitTupleTypeItemSyntax(TupleTypeItemSyntax syntax)
        => VisitContainedTypeSyntax(syntax, base.VisitTupleTypeItemSyntax);

    public override void VisitUnionTypeMemberSyntax(UnionTypeMemberSyntax syntax)
        => VisitContainedTypeSyntax(syntax, base.VisitUnionTypeMemberSyntax);

    public override void VisitTypePropertyAccessSyntax(TypePropertyAccessSyntax syntax) => VisitMemberAccess(syntax);

    public override void VisitTypeArrayAccessSyntax(TypeArrayAccessSyntax syntax) => VisitMemberAccess(syntax);

    public override void VisitTypeAdditionalPropertiesAccessSyntax(TypeAdditionalPropertiesAccessSyntax syntax) => VisitMemberAccess(syntax);

    public override void VisitTypeItemsAccessSyntax(TypeItemsAccessSyntax syntax) => VisitMemberAccess(syntax);

    private void VisitMemberAccess(SyntaxBase syntax)
    {
        if (!visitingMemberAccesses.Add(syntax))
        {
            return;
        }

        try
        {
            // Only the selected member is required, not the object or array that declares it.
            if (memberAccessResolver.TryGetReferencedSyntax(syntax) is { } referenced)
            {
                Visit(referenced);
            }
        }
        finally
        {
            visitingMemberAccesses.Remove(syntax);
        }
    }

    private void VisitContainedTypeSyntax<TSyntax>(TSyntax syntax, Action<TSyntax> visitBaseFunc) where TSyntax : SyntaxBase
    {
        var containedType = getDeclaredType(syntax);
        if (containedType is null or ErrorType)
        {
            // if the contained type could not be resolved, stop visiting
            return;
        }

        if (TypeHelper.TryRemoveNullability(containedType) is not null)
        {
            // if the contained type is nullable, any cycle would be *recursive*, not cyclic
            return;
        }

        visitBaseFunc(syntax);
    }
}
