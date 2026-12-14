// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Syntax;

namespace Bicep.Core.Semantics;

public class ConfigSymbol : DeclaredSymbol
{
    public ConfigSymbol(ISymbolContext context, string name, ConfigDeclarationSyntax declaringSyntax)
        : base(context, name, declaringSyntax, declaringSyntax.Name)
    {
    }

    public ConfigDeclarationSyntax DeclaringConfig => (ConfigDeclarationSyntax)this.DeclaringSyntax;

    public bool IsCollection => DeclaringConfig.Value is ForSyntax;

    public string? TryGetNamespaceName()
    {
        if (DeclaringConfig.TryGetBody()?.TryGetPropertyByName("namespace")?.Value is StringSyntax nsString &&
            nsString.TryGetLiteralValue() is { } literal &&
            !string.IsNullOrEmpty(literal))
        {
            return literal;
        }

        return null;
    }

    public override void Accept(SymbolVisitor visitor) => visitor.VisitConfigSymbol(this);

    public override SymbolKind Kind => SymbolKind.Config;

    public override IEnumerable<Symbol> Descendants
    {
        get
        {
            yield return this.Type;
        }
    }
}
