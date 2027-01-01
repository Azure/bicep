// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Collections.Immutable;
using Bicep.Core.Navigation;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Utils;

namespace Bicep.Core.TypeSystem
{
    public sealed class CyclicCheckVisitor : AstVisitor
    {
        private readonly IReadOnlyDictionary<SyntaxBase, Symbol> bindings;
        private readonly Dictionary<DeclaredSymbol, IList<SyntaxBase>> declarationAccessDict = new();
        private readonly Stack<DeclaredSymbol> currentDeclarations = new();
        private readonly TypeMemberAccessSyntaxResolver memberAccessResolver;
        private readonly HashSet<SyntaxBase> visitingMemberAccesses = new();
        private bool selfReferencePermitted = false;
        private bool insideDeferredMemberAccess = false;

        public static ImmutableDictionary<DeclaredSymbol, ImmutableArray<DeclaredSymbol>> FindCycles(ProgramSyntax programSyntax, IReadOnlyDictionary<SyntaxBase, Symbol> bindings)
        {
            var visitor = new CyclicCheckVisitor(bindings);
            visitor.Visit(programSyntax);

            return visitor.FindCycles();
        }

        private ImmutableDictionary<DeclaredSymbol, ImmutableArray<DeclaredSymbol>> FindCycles()
        {
            var symbolGraph = declarationAccessDict
                .SelectMany(kvp => kvp.Value.Select(x => bindings[x]).OfType<DeclaredSymbol>().Select(x => (kvp.Key, x)))
                .ToLookup(x => x.Item1, x => x.Item2);

            return CycleDetector<DeclaredSymbol>.FindCycles(symbolGraph);
        }

        private CyclicCheckVisitor(IReadOnlyDictionary<SyntaxBase, Symbol> bindings)
        {
            this.bindings = bindings;
            memberAccessResolver = new(syntax => bindings.TryGetValue(syntax, out var symbol) ? symbol : null);
        }

        private void VisitDeclaration<TDeclarationSyntax>(TDeclarationSyntax syntax, Action<TDeclarationSyntax> visitBaseFunc)
            where TDeclarationSyntax : SyntaxBase, INamedDeclarationSyntax
        {
            if (!bindings.TryGetValue(syntax, out var symbol) ||
                symbol is not DeclaredSymbol currentDeclaration ||
                string.IsNullOrEmpty(currentDeclaration.Name) ||
                string.Equals(LanguageConstants.ErrorName, currentDeclaration.Name, StringComparison.Ordinal) ||
                string.Equals(LanguageConstants.MissingName, currentDeclaration.Name, StringComparison.Ordinal))
            {
                // If we've failed to bind the symbol to a name, we should already have an error, and a cycle should not be possible
                return;
            }

            // Maintain the stack of declarations since they can be nested
            declarationAccessDict[currentDeclaration] = new List<SyntaxBase>();
            try
            {
                currentDeclarations.Push(currentDeclaration);
                visitBaseFunc(syntax);
            }
            finally
            {
                currentDeclarations.Pop();
            }
        }

        public override void VisitVariableDeclarationSyntax(VariableDeclarationSyntax syntax)
            => VisitDeclaration(syntax, base.VisitVariableDeclarationSyntax);

        public override void VisitModuleDeclarationSyntax(ModuleDeclarationSyntax syntax)
            => VisitDeclaration(syntax, base.VisitModuleDeclarationSyntax);

        public override void VisitTestDeclarationSyntax(TestDeclarationSyntax syntax)
            => VisitDeclaration(syntax, base.VisitTestDeclarationSyntax);

        public override void VisitOutputDeclarationSyntax(OutputDeclarationSyntax syntax)
            => VisitDeclaration(syntax, base.VisitOutputDeclarationSyntax);

        public override void VisitParameterDeclarationSyntax(ParameterDeclarationSyntax syntax)
            => VisitDeclaration(syntax, base.VisitParameterDeclarationSyntax);

        public override void VisitParameterAssignmentSyntax(ParameterAssignmentSyntax syntax)
            => VisitDeclaration(syntax, base.VisitParameterAssignmentSyntax);

        public override void VisitFunctionDeclarationSyntax(FunctionDeclarationSyntax syntax)
            => VisitDeclaration(syntax, base.VisitFunctionDeclarationSyntax);

        public override void VisitResourceDeclarationSyntax(ResourceDeclarationSyntax syntax)
        {
            // Push this resource onto the stack and process its body (including children).
            //
            // We process *this* resource using postorder because VisitDeclaration will do
            // some initialization.
            VisitDeclaration(syntax, base.VisitResourceDeclarationSyntax);

            // Resources are special because a lexically nested resource implies a dependency
            // They are both a source of declarations and a use of them.
            if (!bindings.TryGetValue(syntax, out var symbol) || symbol is not DeclaredSymbol currentDeclaration)
            {
                // If we've failed to bind the symbol, we should already have an error, and a cycle should not be possible
                return;
            }

            if (declarationAccessDict.TryGetValue(currentDeclaration, out var accesses))
            {
                // Walk all ancestors and add a reference from this resource
                foreach (var ancestor in currentDeclarations.OfType<ResourceSymbol>())
                {
                    accesses.Add(ancestor.DeclaringResource);
                }
            }
        }

        public override void VisitTypeDeclarationSyntax(TypeDeclarationSyntax syntax)
            => VisitDeclaration(syntax, base.VisitTypeDeclarationSyntax);

        public override void VisitVariableAccessSyntax(VariableAccessSyntax syntax)
        {
            if (!currentDeclarations.TryPeek(out var currentDeclaration))
            {
                // we're not inside a declaration, so there should be no risk of a cycle
                return;
            }

            if (!selfReferencePermitted)
            {
                declarationAccessDict[currentDeclaration].Add(syntax);
            }
            base.VisitVariableAccessSyntax(syntax);
        }

        public override void VisitTypeVariableAccessSyntax(TypeVariableAccessSyntax syntax)
        {
            if (!currentDeclarations.TryPeek(out var currentDeclaration))
            {
                return;
            }

            if (!selfReferencePermitted)
            {
                declarationAccessDict[currentDeclaration].Add(syntax);
            }

            base.VisitTypeVariableAccessSyntax(syntax);
        }

        public override void VisitResourceAccessSyntax(ResourceAccessSyntax syntax)
        {
            if (!currentDeclarations.TryPeek(out var currentDeclaration))
            {
                // we're not inside a declaration, so there should be no risk of a cycle
                return;
            }

            declarationAccessDict[currentDeclaration].Add(syntax);
            base.VisitResourceAccessSyntax(syntax);
        }

        public override void VisitFunctionCallSyntax(FunctionCallSyntax syntax)
        {
            if (!currentDeclarations.TryPeek(out var currentDeclaration))
            {
                // we're not inside a declaration, so there should be no risk of a cycle
                return;
            }

            declarationAccessDict[currentDeclaration].Add(syntax);
            base.VisitFunctionCallSyntax(syntax);
        }

        public override void VisitParameterizedTypeInstantiationSyntax(ParameterizedTypeInstantiationSyntax syntax)
        {
            if (!currentDeclarations.TryPeek(out var currentDeclaration))
            {
                // we're not inside a declaration, so there should be no risk of a cycle
                return;
            }

            declarationAccessDict[currentDeclaration].Add(syntax);
            base.VisitParameterizedTypeInstantiationSyntax(syntax);
        }

        public override void VisitArrayTypeMemberSyntax(ArrayTypeMemberSyntax syntax)
            => WithSelfReferencePermitted(() => base.VisitArrayTypeMemberSyntax(syntax), selfReferencePermitted: true);

        public override void VisitObjectTypePropertySyntax(ObjectTypePropertySyntax syntax)
            => WithSelfReferencePermitted(() => base.VisitObjectTypePropertySyntax(syntax), selfReferencePermitted: true);

        public override void VisitObjectTypeAdditionalPropertiesSyntax(ObjectTypeAdditionalPropertiesSyntax syntax)
            => WithSelfReferencePermitted(() => base.VisitObjectTypeAdditionalPropertiesSyntax(syntax), selfReferencePermitted: true);

        public override void VisitTupleTypeItemSyntax(TupleTypeItemSyntax syntax)
            => WithSelfReferencePermitted(() => base.VisitTupleTypeItemSyntax(syntax), selfReferencePermitted: true);

        public override void VisitArrayAccessSyntax(ArrayAccessSyntax syntax)
            => WithSelfReferencePermitted(() => base.VisitArrayAccessSyntax(syntax), selfReferencePermitted: false);

        public override void VisitPropertyAccessSyntax(PropertyAccessSyntax syntax)
            => WithSelfReferencePermitted(() => base.VisitPropertyAccessSyntax(syntax), selfReferencePermitted: false);

        public override void VisitTypePropertyAccessSyntax(TypePropertyAccessSyntax syntax)
            => VisitMemberAccess(syntax, () => base.VisitTypePropertyAccessSyntax(syntax));

        public override void VisitTypeAdditionalPropertiesAccessSyntax(TypeAdditionalPropertiesAccessSyntax syntax)
            => VisitMemberAccess(syntax, () => base.VisitTypeAdditionalPropertiesAccessSyntax(syntax));

        public override void VisitTypeArrayAccessSyntax(TypeArrayAccessSyntax syntax)
            => VisitMemberAccess(syntax, () => base.VisitTypeArrayAccessSyntax(syntax));

        public override void VisitTypeItemsAccessSyntax(TypeItemsAccessSyntax syntax)
            => VisitMemberAccess(syntax, () => base.VisitTypeItemsAccessSyntax(syntax));

        private void VisitMemberAccess(SyntaxBase syntax, Action visitBase)
        {
            if (!visitingMemberAccesses.Add(syntax))
            {
                return;
            }

            var previousInsideDeferredMemberAccess = insideDeferredMemberAccess;
            insideDeferredMemberAccess |= selfReferencePermitted;
            try
            {
                WithSelfReferencePermitted(() =>
                {
                    // Keep the base dependency, but don't eagerly follow members inside a type container.
                    // Preserve this distinction for every access in a chain such as A.x.name.
                    visitBase();
                    if (!insideDeferredMemberAccess && memberAccessResolver.TryGetReferencedSyntax(syntax) is { } referenced)
                    {
                        Visit(referenced);
                    }
                }, selfReferencePermitted: false);
            }
            finally
            {
                insideDeferredMemberAccess = previousInsideDeferredMemberAccess;
                visitingMemberAccesses.Remove(syntax);
            }
        }

        private void WithSelfReferencePermitted(Action action, bool selfReferencePermitted)
        {
            var previousSelfReferencePermissionState = this.selfReferencePermitted;
            this.selfReferencePermitted = selfReferencePermitted;
            action();
            this.selfReferencePermitted = previousSelfReferencePermissionState;
        }

        public override void VisitImportedSymbolsListItemSyntax(ImportedSymbolsListItemSyntax syntax)
            => VisitDeclaration(syntax, base.VisitImportedSymbolsListItemSyntax);
    }
}
