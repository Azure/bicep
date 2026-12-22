// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Bicep.Core.Semantics.Metadata;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.Emit;

/// <summary>Validates opt-in relationships before the emitter can project compiler-owned identifiers.</summary>
public static class ExtensionResourceParentValidator
{
    public static void Validate(SemanticModel model, IDiagnosticWriter diagnostics)
    {
        foreach (var resource in model.DeclaredResources.Where(resource => !resource.IsAzResource))
        {
            if (resource.Type.Body.Type is not ObjectType bodyType ||
                resource.Symbol.DeclaringResource.TryGetBody() is not { } body)
            {
                continue;
            }

            var parentType = ExtensionResourceParentType.TryGet(resource.Type);
            var explicitParent = body.TryGetPropertyByName(LanguageConstants.ResourceParentPropertyName);
            if (parentType is null)
            {
                // Historical extension types already support lexical nesting. Without the
                // resource-specific marker, leave their body and relationship semantics alone.
                if (resource.Parent is { IsNested: false } unoptedParent)
                {
                    diagnostics.Write(explicitParent?.Value ?? resource.Symbol.DeclaringResource.Type, x =>
                        x.ResourceTypeIsNotValidParent(resource.TypeReference.Type, unoptedParent.Metadata.TypeReference.Type));
                }
                continue;
            }

            if (parentType.IdentifierBindings.Keys.Any(target =>
                target is LanguageConstants.ResourceParentPropertyName or LanguageConstants.ResourceDependsOnPropertyName))
            {
                diagnostics.Write(resource.Symbol.DeclaringResource.Type, x =>
                    x.ResourceTypeIsNotValidParent(resource.TypeReference.Type, parentType.ResourceType));
                continue;
            }

            foreach (var target in parentType.IdentifierBindings.Keys)
            {
                if (body.TryGetPropertyByName(target) is { } assignment)
                {
                    // Never downgrade this to a provider-schema warning, including for permissive bodies.
                    diagnostics.Write(assignment, x => x.CannotAssignToReadOnlyProperty(false, target, false));
                }
            }

            if (resource.Parent is not { Metadata: DeclaredResourceMetadata parent } relationship)
            {
                if (explicitParent is not null || bodyType.Properties[LanguageConstants.ResourceParentPropertyName].Flags.HasFlag(TypePropertyFlags.Required))
                {
                    diagnostics.Write(explicitParent?.Value ?? (SyntaxBase)body, x => x.InvalidValueForParentProperty());
                }
                continue;
            }

            if (relationship.IsNested && explicitParent is not null)
            {
                diagnostics.Write(explicitParent, x => x.CannotAssignToReadOnlyProperty(false, LanguageConstants.ResourceParentPropertyName, false));
            }

            if (resource.Type.DeclaringNamespace != parent.Type.DeclaringNamespace)
            {
                diagnostics.Write(explicitParent?.Value ?? resource.Symbol.DeclaringResource.Type, x =>
                    x.ParentResourceInDifferentNamespace(resource.Type.DeclaringNamespace.Name, parent.Type.DeclaringNamespace.Name));
                continue;
            }

            if (!LanguageConstants.ResourceTypeComparer.Equals(parent.TypeReference.Type, parentType.ResourceType) ||
                parent.Type.Body.Type is not ObjectType parentBody ||
                parentType.IdentifierBindings.Any(binding => !IsValidBinding(model, binding.Key, binding.Value, bodyType, parentBody, parent)))
            {
                diagnostics.Write(explicitParent?.Value ?? resource.Symbol.DeclaringResource.Type, x =>
                    x.ResourceTypeIsNotValidParent(resource.TypeReference.Type, parent.TypeReference.Type));
            }
        }
    }

    private static bool IsValidBinding(SemanticModel model, string target, string source, ObjectType body, ObjectType parentBody, DeclaredResourceMetadata parent)
        => target is not (LanguageConstants.ResourceParentPropertyName or LanguageConstants.ResourceDependsOnPropertyName) &&
            parentBody.Properties.TryGetValue(source, out var identifier) &&
            identifier.Flags.HasFlag(TypePropertyFlags.Required | TypePropertyFlags.ResourceIdentifier) &&
            !identifier.Flags.HasFlag(TypePropertyFlags.WriteOnly) &&
            TypeHelper.SatisfiesCondition(identifier.TypeReference.Type, type => type is StringType or StringLiteralType or IntegerType or IntegerLiteralType or BooleanType or BooleanLiteralType) &&
            parent.Symbol.TryGetBodyPropertyValue(source) is { } value &&
            model.GetTypeInfo(value) is not (AnyType or ErrorType) &&
            TypeValidator.AreTypesAssignable(model.GetTypeInfo(value), identifier.TypeReference.Type) &&
            (!body.Properties.TryGetValue(target, out var targetProperty) ||
                TypeValidator.AreTypesAssignable(identifier.TypeReference.Type, targetProperty.TypeReference.Type));
}
