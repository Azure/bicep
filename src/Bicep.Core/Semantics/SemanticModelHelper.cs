// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Navigation;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;
using Bicep.Core.Utils;

namespace Bicep.Core.Semantics
{
    public static class SemanticModelHelper
    {
        public static IEnumerable<FunctionCallSyntaxBase> GetFunctionsByName(SemanticModel model, string @namespace, string functionName, SyntaxBase syntax)
        {
            return SyntaxAggregator.AggregateByType<FunctionCallSyntaxBase>(syntax)
                .Where(s => s.NameEquals(functionName))
                .Where(s => SemanticModelHelper.TryGetFunctionInNamespace(model, @namespace, s) is { });
        }

        public static FunctionCallSyntaxBase? TryGetNamedFunction(SemanticModel model, string @namespace, string functionName, SyntaxBase syntax)
            => TryGetNamedFunction(model.Binder, model.TypeManager.GetDeclaredType, @namespace, functionName, syntax);

        public static FunctionCallSyntaxBase? TryGetNamedFunction(IBinder binder, Func<SyntaxBase, TypeSymbol?> getDeclaredTypeFunc, string @namespace, string functionName, SyntaxBase syntax)
        {
            if (syntax is FunctionCallSyntaxBase functionCall &&
                functionCall.NameEquals(functionName) &&
                TryGetFunctionInNamespace(binder, getDeclaredTypeFunc, @namespace, functionCall) is { })
            {
                return functionCall;
            }

            return null;
        }

        public static FunctionCallSyntaxBase? TryGetFunctionInNamespace(SemanticModel semanticModel, string @namespace, SyntaxBase syntax)
            => TryGetFunctionInNamespace(semanticModel.Binder, semanticModel.TypeManager.GetDeclaredType, @namespace, syntax);

        private static FunctionCallSyntaxBase? TryGetFunctionInNamespace(IBinder binder, Func<SyntaxBase, TypeSymbol?> getDeclaredTypeFunc, string @namespace, SyntaxBase syntax)
        {
            if (SymbolHelper.TryGetSymbolInfo(binder, getDeclaredTypeFunc, syntax) is FunctionSymbol function &&
                function.DeclaringObject is NamespaceType namespaceType &&
                LanguageConstants.IdentifierComparer.Equals(namespaceType.ExtensionName, @namespace))
            {
                return syntax as FunctionCallSyntaxBase;
            }

            return null;
        }

        public static DecoratorSyntax? TryGetDecoratorInNamespace(SemanticModel semanticModel, DecorableSyntax syntax, string @namespace, string decoratorName)
            => TryGetDecoratorInNamespace(semanticModel.Binder, semanticModel.TypeManager.GetDeclaredType, syntax, @namespace, decoratorName);

        public static DecoratorSyntax? TryGetDecoratorInNamespace(IBinder binder, Func<SyntaxBase, TypeSymbol?> getDeclaredTypeFunc, DecorableSyntax syntax, string @namespace, string decoratorName)
        {
            return syntax.Decorators.FirstOrDefault(decorator =>
            {
                if (SymbolHelper.TryGetSymbolInfo(binder, getDeclaredTypeFunc, decorator.Expression) is not FunctionSymbol functionSymbol ||
                    functionSymbol.DeclaringObject is not NamespaceType namespaceType)
                {
                    return false;
                }

                return LanguageConstants.IdentifierComparer.Equals(namespaceType.ExtensionName, @namespace) &&
                    LanguageConstants.IdentifierComparer.Equals(functionSymbol.Name, decoratorName);
            });
        }

        /// <summary>
        /// Returns whether an access expression with the given base is emitted as a continuation of the base's access chain.
        /// If so, a safe access (<c>.?</c>) earlier in the chain also short-circuits this access: <c>a.?b.c</c> is emitted as
        /// <c>tryGet(a, 'b', 'c')</c>. Non-null assertions and <c>any()</c> have no runtime representation and are looked through,
        /// but parentheses end the chain: <c>(a.?b).c</c> is emitted as <c>tryGet(a, 'b').c</c>.
        /// </summary>
        public static bool IsChainedAccessBase(SemanticModel model, SyntaxBase baseExpression) => baseExpression switch
        {
            AccessExpressionSyntax => true,
            NonNullAssertionSyntax nonNullAssertion => IsChainedAccessBase(model, nonNullAssertion.BaseExpression),
            _ when TryGetFunctionInNamespace(model, SystemNamespaceType.BuiltInName, baseExpression) is { } functionCall &&
                functionCall.NameEquals(LanguageConstants.AnyFunction) &&
                functionCall.Arguments.Length == 1 => IsChainedAccessBase(model, functionCall.Arguments[0].Expression),
            _ => false,
        };

        /// <summary>
        /// Returns whether the given resource or module might not be deployed when referenced at the given location.
        /// Uses conditional flow analysis, if enabled, to check whether the location is guarded by the deployment condition.
        /// </summary>
        public static bool IsPotentiallyDisabledResourceOrModule(SemanticModel model, Symbol? symbol, SyntaxBase context) => symbol switch
        {
            ResourceSymbol resource => !IsResourceEnabled(model, resource, context),
            ModuleSymbol module => module.DeclaringModule.TryGetCondition() is { } condition &&
                IsConditionPotentiallyFalse(model, condition, module.IsCollection, context),
            _ => false,
        };

        private static bool IsConditionPotentiallyFalse(SemanticModel model, SyntaxBase condition, bool isCollection, SyntaxBase context)
            => model.GetTypeInfo(condition) switch
            {
                BooleanLiteralType { Value: true } => false,
                BooleanLiteralType { Value: false } => true,
                _ => isCollection || model.FlowAnalyzer?.TryGetKnownValue(condition, context) is not true,
            };

        private static bool IsResourceEnabled(SemanticModel model, ResourceSymbol resource, SyntaxBase context)
        {
            // Resources with @nullIfNotFound() decorator may not exist at deployment time
            if (resource.DeclaringResource.IsExistingResource() &&
                TryGetDecoratorInNamespace(model, resource.DeclaringResource, SystemNamespaceType.BuiltInName, LanguageConstants.NullIfNotFoundDecoratorName) is not null)
            {
                return false;
            }

            if (resource.DeclaringResource.TryGetCondition() is { } condition &&
                model.GetTypeInfo(condition) is BooleanLiteralType or BooleanType &&
                IsConditionPotentiallyFalse(model, condition, resource.IsCollection, context))
            {
                return false;
            }

            // nested resource conditions stack, so check the parent too
            return TryGetEnclosingResource(model.Binder, resource.DeclaringResource) is not { } syntacticAncestor ||
                IsResourceEnabled(model, syntacticAncestor, context);
        }

        private static ResourceSymbol? TryGetEnclosingResource(IBinder binder, SyntaxBase syntax) => binder.GetParent(syntax) switch
        {
            ResourceDeclarationSyntax rds => binder.GetSymbolInfo(rds) as ResourceSymbol,
            SyntaxBase otherwise => TryGetEnclosingResource(binder, otherwise),
            _ => null,
        };
    }
}
