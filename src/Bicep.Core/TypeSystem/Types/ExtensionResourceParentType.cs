// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;

namespace Bicep.Core.TypeSystem.Types;

/// <summary>A resource-specific, compiler-only extension parent and its flat identifier projections.</summary>
public class ExtensionResourceParentType(string resourceType, IReadOnlyDictionary<string, string> identifierBindings)
    : TypeSymbol(resourceType)
{
    public string ResourceType { get; } = resourceType;

    public ImmutableDictionary<string, string> IdentifierBindings { get; } =
        identifierBindings.ToImmutableDictionary(StringComparer.Ordinal);

    public override TypeKind TypeKind => TypeKind.Resource;

    public static ExtensionResourceParentType? TryGet(ResourceType? resourceType)
        => resourceType?.Body.Type is ObjectType body &&
            body.Properties.TryGetValue(LanguageConstants.ResourceParentPropertyName, out var property)
                ? property.TypeReference.Type as ExtensionResourceParentType
                : null;
}
