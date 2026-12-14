// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.Text;

namespace Bicep.Core.Syntax
{
    public class FunctionCallSyntax : FunctionCallSyntaxBase
    {
        public FunctionCallSyntax(IdentifierSyntax name, Token openParen, IEnumerable<SyntaxBase> children, SyntaxBase closeParen)
            : this(name, openChevron: null, typeArgument: null, closeChevron: null, openParen, children, closeParen)
        {
        }

        public FunctionCallSyntax(
            IdentifierSyntax name,
            Token? openChevron,
            SyntaxBase? typeArgument,
            SyntaxBase? closeChevron,
            Token openParen,
            IEnumerable<SyntaxBase> children,
            SyntaxBase closeParen)
            : base(name, openParen, children, closeParen)
        {
            if (openChevron is not null)
            {
                AssertTokenType(openChevron, nameof(openChevron), TokenType.LeftChevron);
            }
            if (closeChevron is not null)
            {
                AssertSyntaxType(closeChevron, nameof(closeChevron), typeof(Token), typeof(SkippedTriviaSyntax));
                AssertTokenType(closeChevron as Token, nameof(closeChevron), TokenType.RightChevron);
            }

            OpenChevron = openChevron;
            TypeArgument = typeArgument;
            CloseChevron = closeChevron;
        }

        public Token? OpenChevron { get; }

        public SyntaxBase? TypeArgument { get; }

        public SyntaxBase? CloseChevron { get; }

        public override void Accept(ISyntaxVisitor visitor) => visitor.VisitFunctionCallSyntax(this);

        public override TextSpan Span => TextSpan.Between(Name, CloseParen);
    }
}
