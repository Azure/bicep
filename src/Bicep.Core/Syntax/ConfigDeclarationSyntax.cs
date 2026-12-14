// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.Text;

namespace Bicep.Core.Syntax;

public class ConfigDeclarationSyntax : StatementSyntax, ITopLevelNamedDeclarationSyntax
{
    public ConfigDeclarationSyntax(
        IEnumerable<SyntaxBase> leadingNodes,
        Token keyword,
        IdentifierSyntax name,
        SyntaxBase? provider,
        SyntaxBase assignment,
        ImmutableArray<Token> newlines,
        SyntaxBase value)
        : base(leadingNodes)
    {
        AssertKeyword(keyword, nameof(keyword), LanguageConstants.ConfigKeyword);
        if (provider is not null)
        {
            AssertSyntaxType(provider, nameof(provider), typeof(StringSyntax), typeof(SkippedTriviaSyntax));
        }
        AssertSyntaxType(assignment, nameof(assignment), typeof(Token), typeof(SkippedTriviaSyntax));
        AssertTokenType(assignment as Token, nameof(assignment), TokenType.Assignment);
        AssertTokenTypeList(newlines, nameof(newlines), TokenType.NewLine, 0);

        Keyword = keyword;
        Name = name;
        Provider = provider;
        Assignment = assignment;
        Newlines = newlines;
        Value = value;
    }

    public Token Keyword { get; }

    public IdentifierSyntax Name { get; }

    public SyntaxBase? Provider { get; }

    public SyntaxBase Assignment { get; }

    public ImmutableArray<Token> Newlines { get; }

    public SyntaxBase Value { get; }

    public StringSyntax? ProviderString => Provider as StringSyntax;

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitConfigDeclarationSyntax(this);

    public override TextSpan Span => TextSpan.Between(LeadingNodes.FirstOrDefault() ?? Keyword, Value);

    public ObjectSyntax? TryGetBody() => Value switch
    {
        ObjectSyntax body => body,
        IfConditionSyntax { Body: ObjectSyntax body } => body,
        ForSyntax { Body: ObjectSyntax body } => body,
        ForSyntax { Body: IfConditionSyntax { Body: ObjectSyntax body } } => body,
        _ => null,
    };

    public bool HasCondition() => TryGetCondition() is not null;

    public SyntaxBase? TryGetCondition() => Value switch
    {
        IfConditionSyntax ifCondition => ifCondition.ConditionExpression,
        ForSyntax { Body: IfConditionSyntax ifCondition } => ifCondition.ConditionExpression,
        _ => null,
    };
}
