// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;

namespace Bicep.Core.TypeSystem.Types
{
    public record TypeProperty(
        ITypeReference TypeReference,
        TypePropertyFlags Flags = TypePropertyFlags.None,
        string? Description = null)
    {
        /// <summary>
        /// Where the property was declared. Empty unless the property comes from a user-defined type, and may contain multiple
        /// declarations if the property was combined from multiple types. This has no bearing on assignability.
        /// </summary>
        public ImmutableArray<TypePropertyDeclaration> Declarations { get; init; } = [];

        public TType WithoutFlags<TType>(TypePropertyFlags flagsToRemove) where TType : TypeProperty
            => (TType)this with { Flags = Flags & ~flagsToRemove };

        public TypeProperty WithoutFlags(TypePropertyFlags flagsToRemove) => WithoutFlags<TypeProperty>(flagsToRemove);
    }

    public record NamedTypeProperty(
        string Name,
        ITypeReference TypeReference,
        TypePropertyFlags Flags = TypePropertyFlags.None,
        string? Description = null) : TypeProperty(TypeReference, Flags, Description)
    {
        public new NamedTypeProperty WithoutFlags(TypePropertyFlags flagsToRemove) => WithoutFlags<NamedTypeProperty>(flagsToRemove);
    }
}
