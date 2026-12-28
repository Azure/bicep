// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Core.Semantics
{
    public class PropertySymbol : Symbol
    {
        public PropertySymbol(string name, string? description, TypeSymbol type, ImmutableArray<TypePropertyDeclaration> declarations)
            : base(name)
        {
            Description = description;
            Type = type;
            Declarations = declarations;
        }

        public override SymbolKind Kind => SymbolKind.Property;

        public string? Description { get; }

        public TypeSymbol Type { get; }

        /// <summary>
        /// Where the property was declared, if it belongs to a user-defined type.
        /// </summary>
        public ImmutableArray<TypePropertyDeclaration> Declarations { get; }

        public override void Accept(SymbolVisitor visitor) => visitor.VisitPropertySymbol(this);
    }
}
