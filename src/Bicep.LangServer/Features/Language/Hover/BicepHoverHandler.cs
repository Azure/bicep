// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using Bicep.Core;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;
using Bicep.LanguageServer.Compilation;
using Bicep.LanguageServer.Features.Language.Completion;
using Bicep.LanguageServer.Features.Language.Definition;
using Bicep.LanguageServer.Utils;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspClientCapabilities = OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities.ClientCapabilities;
using LspHover = OmniSharp.Extensions.LanguageServer.Protocol.Models.Hover;

namespace Bicep.LanguageServer.Features.Language.Hover
{
    public class BicepHoverHandler : HoverHandlerBase
    {
        private readonly OciArtifactRegistry ociRegistry;
        private readonly ISymbolResolver symbolResolver;
        private readonly ICompilationManager compilationManager;
        private readonly DocumentSelectorFactory documentSelectorFactory;

        public BicepHoverHandler(
            OciArtifactRegistry ociRegistry,
            ISymbolResolver symbolResolver,
            ICompilationManager compilationManager,
            DocumentSelectorFactory documentSelectorFactory)
        {
            this.ociRegistry = ociRegistry;
            this.symbolResolver = symbolResolver;
            this.compilationManager = compilationManager;
            this.documentSelectorFactory = documentSelectorFactory;
        }

        public override async Task<LspHover?> Handle(HoverParams request, CancellationToken cancellationToken)
        {
            // ResolveSymbol returns null over a resource type string; fall back to show the resource hover there.
            var result = this.symbolResolver.ResolveSymbol(request.TextDocument.Uri, request.Position)
                ?? TryResolveResourceTypeSymbol(request)
                ?? TryResolveFlowPropertySymbol(request);
            if (result == null)
            {
                return null;
            }

            var markdown = await GetMarkdown(request, result, this.ociRegistry);
            if (markdown == null)
            {
                return null;
            }

            return new LspHover
            {
                Contents = markdown,
                Range = PositionHelper.GetNameRange(result.Context.LineStarts, result.Origin)
            };
        }

        // A resource type string is a type reference, not a symbol reference, so ResolveSymbol returns
        // null over it. We handle it here rather than in ResolveSymbol because that resolver also backs
        // rename, go-to-definition, find-references, and highlight, which shouldn't act on the resource
        // from its type string. Resolving the enclosing declaration binds to the same symbol as a hover
        // over the resource name.
        private SymbolResolutionResult? TryResolveResourceTypeSymbol(HoverParams request)
        {
            var context = this.compilationManager.GetCompilation(request.TextDocument.Uri);
            if (context is null)
            {
                return null;
            }

            var offset = PositionHelper.GetOffset(context.LineStarts, request.Position);
            var matchingNodes = SyntaxMatcher.FindNodesMatchingOffset(context.ProgramSyntax, offset);

            if (SyntaxMatcher.GetTailMatch<ResourceDeclarationSyntax, StringSyntax, Token>(matchingNodes) is not (var resourceDeclaration, var typeString, _) ||
                resourceDeclaration.Type != typeString ||
                context.Compilation.GetEntrypointSemanticModel().GetSymbolInfo(resourceDeclaration) is not ResourceSymbol resource)
            {
                return null;
            }

            // Report the type string as the origin so the hover highlights it (rather than the name).
            return new SymbolResolutionResult(typeString, resource, context);
        }

        private SymbolResolutionResult? TryResolveFlowPropertySymbol(HoverParams request)
        {
            var context = compilationManager.GetCompilation(request.TextDocument.Uri);
            if (context is null || !context.Compilation.GetEntrypointSemanticModel().Features.ConditionalFlowAnalysisEnabled)
            {
                return null;
            }

            var offset = PositionHelper.GetOffset(context.LineStarts, request.Position);
            if (context.ProgramSyntax.TryFindMostSpecificNodeInclusive(offset, node => node is not IdentifierSyntax and not Token)
                is not PropertyAccessSyntax { PropertyName.IsValid: true } access)
            {
                return null;
            }

            var model = context.Compilation.GetEntrypointSemanticModel();
            if (model.GetTypeInfo(access) is AnyType or ErrorType)
            {
                return null;
            }

            var description = model.GetTypeInfo(access.BaseExpression) is ObjectType objectType &&
                objectType.Properties.TryGetValue(access.PropertyName.IdentifierName, out var property)
                    ? property.Description
                    : null;
            return new SymbolResolutionResult(access,
                new PropertySymbol(access.PropertyName.IdentifierName, description, model.GetTypeInfo(access)), context);
        }

        private static string? TryGetDescription(SymbolResolutionResult result, DeclaredSymbol symbol)
        {
            if (symbol.DeclaringSyntax is DecorableSyntax decorableSyntax)
            {
                return DescriptionHelper.TryGetFromDecorator(result.Context.Compilation.GetEntrypointSemanticModel(), decorableSyntax);
            }

            return null;
        }

        private static string? TryGetDescription(SymbolResolutionResult result, WildcardImportSymbol symbol)
            => DescriptionHelper.TryGetFromDecorator(result.Context.Compilation.GetEntrypointSemanticModel(), symbol.EnclosingDeclaration);

        private static async Task<MarkedStringsOrMarkupContent?> GetMarkdown(
            HoverParams request,
            SymbolResolutionResult result,
            OciArtifactRegistry ociRegistry)
        {
            // all of the generated markdown includes the language id to avoid VS code rendering
            // with multiple borders
            switch (result.Symbol)
            {
                case ExtensionNamespaceSymbol extension:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        $"{LanguageConstants.ExtensionKeyword} {extension.Name}", TryGetDescription(result, extension)));

                case MetadataSymbol metadata:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        $"metadata {metadata.Name}: {metadata.Type}", TryGetDescription(result, metadata)));

                case ParameterSymbol parameter:
                    var parameterType = GetTypeAtOrigin(result, parameter.Type);
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        WithTypeModifiers($"param {parameter.Name}: {parameterType}", parameterType), TryGetDescription(result, parameter)));

                case TypeAliasSymbol declaredType:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        WithTypeModifiers($"type {declaredType.Name}: {declaredType.Type}", declaredType.Type), TryGetDescription(result, declaredType)));

                case ImportedTypeSymbol importedType:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        WithTypeModifiers($"type {importedType.Name}: {importedType.Type}", importedType.Type),
                        importedType.Description));

                case ImportedVariableSymbol importedVariable:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription($"var {importedVariable.Name}: {importedVariable.Type}", importedVariable.Description));

                case AmbientTypeSymbol ambientType:
                    return AsMarkdown(MarkdownHelper.CodeBlock(WithTypeModifiers($"type {ambientType.Name}: {ambientType.Type}", ambientType.Type)));

                case VariableSymbol variable:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription($"var {variable.Name}: {GetTypeAtOrigin(result, variable.Type)}", TryGetDescription(result, variable)));

                case ResourceSymbol resource:
                    var docsSuffix = TryGetTypeDocumentationLink(resource) is { } typeDocsLink ? MarkdownHelper.GetDocumentationLink(typeDocsLink) : "";
                    var description = TryGetDescription(result, resource);
                    var descriptionWithDocs = string.IsNullOrEmpty(docsSuffix)
                        ? MarkdownHelper.AppendNewline(description)
                        : MarkdownHelper.JoinWithBlankLine([description, docsSuffix]);

                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        $"resource {resource.Name} {(resource.Type is ResourceType ? $"'{resource.Type}'" : resource.Type)}",
                        descriptionWithDocs));

                case ModuleSymbol module:
                    return await GetModuleMarkdown(request, result, ociRegistry, module);

                case TestSymbol test:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription($"test {test.Name}", TryGetDescription(result, test)));
                case OutputSymbol output:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        WithTypeModifiers($"output {output.Name}: {output.Type}", output.Type), TryGetDescription(result, output)));

                case BuiltInNamespaceSymbol builtInNamespace:
                    return AsMarkdown(MarkdownHelper.CodeBlock($"{builtInNamespace.Name} namespace"));

                case WildcardImportSymbol wildcardImport:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription($"{wildcardImport.Name} namespace", TryGetDescription(result, wildcardImport)));

                case IFunctionSymbol function when result.Origin is FunctionCallSyntaxBase functionCall:
                    // it's not possible for a non-function call syntax to resolve to a function symbol
                    // but this simplifies the checks
                    return GetFunctionMarkdown(function, functionCall, result.Context.Compilation.GetEntrypointSemanticModel());

                case DeclaredFunctionSymbol function:
                    return AsMarkdown(GetFunctionOverloadMarkdown(function.Overload));

                case ImportedFunctionSymbol importedFunction:
                    return AsMarkdown(GetFunctionOverloadMarkdown(importedFunction.Overload));

                case PropertySymbol property:
                    var propertyType = GetTypeAtOrigin(result, property.Type);
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(WithTypeModifiers($"{property.Name}: {propertyType}", propertyType), property.Description));

                case LocalVariableSymbol local:
                    return AsMarkdown(MarkdownHelper.CodeBlock($"{local.Name}: {GetTypeAtOrigin(result, local.Type)}"));

                case ParameterAssignmentSymbol parameterAssignment:
                    if (GetBicepFileSemanticModelOrDefault(parameterAssignment)?.Parameters.TryGetValue(parameterAssignment.Name, out var declaredParamMetadata) is not true)
                    {
                        return null;
                    }

                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription(
                        WithTypeModifiers($"param {parameterAssignment.Name}: {declaredParamMetadata.TypeReference.Type}", declaredParamMetadata.TypeReference.Type), declaredParamMetadata.Description));

                case ExtensionConfigAssignmentSymbol extensionConfigAssignment:
                    if (GetBicepFileSemanticModelOrDefault(extensionConfigAssignment)?.Extensions.TryGetValue(extensionConfigAssignment.Name, out var declaredExtMetadata) is not true || declaredExtMetadata.ConfigType is null)
                    {
                        return null;
                    }

                    return AsMarkdown(MarkdownHelper.CodeBlock(WithTypeModifiers($"{LanguageConstants.ExtensionConfigKeyword} {declaredExtMetadata.Alias}: {declaredExtMetadata.ConfigType}", declaredExtMetadata.ConfigType)));
                case AssertSymbol assert:
                    return AsMarkdown(MarkdownHelper.CodeBlockWithDescription($"assert {assert.Name}: {assert.Type}", TryGetDescription(result, assert)));

                default:
                    return null;
            }
        }

        private static async Task<MarkedStringsOrMarkupContent> GetModuleMarkdown(
            HoverParams request,
            SymbolResolutionResult result,
            OciArtifactRegistry ociRegistry,
            ModuleSymbol module)
        {
            var filePath = module.DeclaringModule.TryGetPath()?.TryGetLiteralValue() is string modulePath ? modulePath : string.Empty;
            var descriptionLines = new List<string?>
            {
                TryGetDescription(result, module)
            };

            switch (module.Context.SourceFileLookup.TryGetArtifactReference(module.DeclaringModule))
            {
                case OciArtifactReference moduleReference:
                    try
                    {
                        descriptionLines.Add(await ociRegistry.TryGetModuleDescription(module, moduleReference));
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        if (ociRegistry.TryGetDocumentationUri(moduleReference) is string documentationUri && !string.IsNullOrEmpty(documentationUri))
                        {
                            descriptionLines.Add(MarkdownHelper.GetDocumentationLink(documentationUri));
                        }
                    }
                    catch
                    {
                        // ignore
                    }

                    break;
                case ArtifactReference when module.TryGetSemanticModel().TryUnwrap() is { } model:
                    descriptionLines.Add(DescriptionHelper.TryGetFromSemanticModel(model));
                    break;
            }

            var descriptions = MarkdownHelper.JoinWithBlankLine(descriptionLines);
            return AsMarkdown(MarkdownHelper.CodeBlockWithDescription($"module {module.Name} '{filePath}'", descriptions));
        }

        private static ISemanticModel? GetBicepFileSemanticModelOrDefault(DeclaredSymbol symbol)
            => symbol.Context.Binder.FileSymbol.TryGetBicepFileSemanticModelViaUsing().IsSuccess(out var bicepFileModel) ? bicepFileModel : null;

        private static string WithTypeModifiers(string coreContent, TypeSymbol type)
        {
            type = UnwrapType(type);

            StringBuilder contentBuilder = new();
            switch (type)
            {
                case IntegerType integer:
                    if (integer.MinValue.HasValue)
                    {
                        contentBuilder.Append("@minValue(").Append(integer.MinValue.Value).Append(")\n");
                    }
                    if (integer.MaxValue.HasValue)
                    {
                        contentBuilder.Append("@maxValue(").Append(integer.MaxValue.Value).Append(")\n");
                    }
                    break;
                case StringType @string:
                    if (@string.MinLength.HasValue)
                    {
                        contentBuilder.Append("@minLength(").Append(@string.MinLength.Value).Append(")\n");
                    }
                    if (@string.MaxLength.HasValue)
                    {
                        contentBuilder.Append("@maxLength(").Append(@string.MaxLength.Value).Append(")\n");
                    }
                    break;
                case ArrayType array when array is not TupleType:
                    if (array.MinLength.HasValue)
                    {
                        contentBuilder.Append("@minLength(").Append(array.MinLength.Value).Append(")\n");
                    }
                    if (array.MaxLength.HasValue)
                    {
                        contentBuilder.Append("@maxLength(").Append(array.MaxLength.Value).Append(")\n");
                    }
                    break;
            }

            if (type.ValidationFlags.HasFlag(TypeSymbolValidationFlags.IsSecure))
            {
                contentBuilder.Append("@secure()\n");
            }

            contentBuilder.Append(coreContent);

            return contentBuilder.ToString();
        }

        private static TypeSymbol GetTypeAtOrigin(SymbolResolutionResult result, TypeSymbol declaredType)
        {
            var model = result.Context.Compilation.GetEntrypointSemanticModel();
            if (!model.Features.ConditionalFlowAnalysisEnabled)
            {
                return declaredType;
            }

            if (result.Origin is VariableAccessSyntax reference &&
                model.GetTypeInfo(reference) is not ErrorType and var referenceType)
            {
                return referenceType;
            }

            if (result.Origin is AccessExpressionSyntax access)
            {
                var narrowedType = new FlowAnalyzer(model.Binder, model.TypeManager).NarrowType(access, declaredType);
                if (TypeHelper.TryRemoveNullability(narrowedType) is { } nonNullable &&
                    model.GetTypeInfo(access) is not (AnyType or ErrorType) and var assignedType &&
                    !TypeHelper.IsNullable(assignedType) &&
                    TypeValidator.AreTypesAssignable(assignedType, nonNullable))
                {
                    return nonNullable;
                }

                return narrowedType;
            }

            return declaredType;
        }

        private static TypeSymbol UnwrapType(TypeSymbol type) => type switch
        {
            TypeType tt => UnwrapType(tt.Unwrapped),
            _ when TypeHelper.TryRemoveNullability(type) is { } nonNullable => UnwrapType(nonNullable),
            _ => type,
        };

        private static MarkedStringsOrMarkupContent GetFunctionMarkdown(IFunctionSymbol function, FunctionCallSyntaxBase functionCall, SemanticModel model)
        {
            if (model.TypeManager.GetMatchedFunctionOverload(functionCall) is { } matchedOverload)
            {
                return AsMarkdown(GetFunctionOverloadMarkdown(matchedOverload));
            }

            var potentialMatches =
                function.Overloads
                .Select(overload => (overload, matchType:
                    overload.Match(functionCall.Arguments.Select(model.GetTypeInfo).ToList(), out _, out _)))
                .Where(t => t.matchType == FunctionMatchResult.Match || t.matchType == FunctionMatchResult.PotentialMatch)
                .Select(t => t.overload)
                .ToList();

            // If there are no potential matches, just show all overloads
            IEnumerable<FunctionOverload> toShow = potentialMatches.Count > 0 ? potentialMatches : function.Overloads;

            return AsMarkdown(toShow.Select(GetFunctionOverloadMarkdown));
        }

        private static string GetFunctionOverloadMarkdown(FunctionOverload overload)
            => MarkdownHelper.CodeBlockWithDescription($"function {overload.Name}{overload.TypeSignature}", overload.Description);

        private static string? TryGetTypeDocumentationLink(ResourceSymbol resource)
        {
            if (resource.TryGetResourceType() is { } resourceType &&
                resourceType.DeclaringNamespace.ExtensionNameEquals(AzNamespaceType.BuiltInName) &&
                resourceType.DeclaringNamespace.ResourceTypeProvider.HasDefinedType(resourceType.TypeReference))
            {
                var typeReference = resourceType.TypeReference;
                var provider = typeReference.TypeSegments.First().ToLowerInvariant();
                var typePath = string.Join('/', typeReference.TypeSegments.Skip(1).Select(x => x.ToLowerInvariant()));

                // Learn hosts a page per API version alongside a versionless page for the latest, so link
                // to the pinned version's page to match the resource. ApiVersion is null only if no version
                // was given, in which case we fall back to the versionless URL.
                var apiVersion = typeReference.ApiVersion;
                var versionSegment = string.IsNullOrEmpty(apiVersion)
                    ? ""
                    : $"{apiVersion.ToLowerInvariant()}/";

                return $"https://learn.microsoft.com/azure/templates/{provider}/{versionSegment}{typePath}?pivots=deployment-language-bicep";
            }

            return null;
        }

        private static MarkedStringsOrMarkupContent AsMarkdown(string markdown) => new(new MarkupContent
        {
            Kind = MarkupKind.Markdown,
            Value = markdown,
        });

        private static MarkedStringsOrMarkupContent AsMarkdown(IEnumerable<string> markdown)
            => new(markdown.Select(md => new MarkedString(md)));

        protected override HoverRegistrationOptions CreateRegistrationOptions(HoverCapability capability, LspClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = documentSelectorFactory.CreateForBicepAndParams()
        };
    }
}
