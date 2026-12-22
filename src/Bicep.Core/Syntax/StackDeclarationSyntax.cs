// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Artifacts;
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.Text;

namespace Bicep.Core.Syntax;

public class StackDeclarationSyntax : StatementSyntax, ITopLevelNamedDeclarationSyntax, IArtifactReferenceSyntax
{
    public StackDeclarationSyntax(IEnumerable<SyntaxBase> leadingNodes, Token keyword, IdentifierSyntax name, SyntaxBase path, SyntaxBase assignment, ImmutableArray<Token> newlines, SyntaxBase value)
        : base(leadingNodes)
    {
        AssertKeyword(keyword, nameof(keyword), LanguageConstants.ComponentKeyword);
        AssertSyntaxType(path, nameof(path), typeof(StringSyntax), typeof(SkippedTriviaSyntax));
        AssertSyntaxType(assignment, nameof(assignment), typeof(Token), typeof(SkippedTriviaSyntax));
        AssertTokenType(assignment as Token, nameof(assignment), TokenType.Assignment);
        AssertTokenTypeList(newlines, nameof(newlines), TokenType.NewLine, 0);
        AssertSyntaxType(value, nameof(value), typeof(SkippedTriviaSyntax), typeof(ObjectSyntax), typeof(IfConditionSyntax), typeof(ForSyntax));

        Keyword = keyword;
        Name = name;
        Path = path;
        Assignment = assignment;
        Newlines = newlines;
        Value = value;
    }

    public Token Keyword { get; }

    public IdentifierSyntax Name { get; }

    public SyntaxBase Path { get; }

    public SyntaxBase Assignment { get; }

    public ImmutableArray<Token> Newlines { get; }

    public SyntaxBase Value { get; }

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitStackDeclarationSyntax(this);

    public override TextSpan Span => TextSpan.Between(LeadingNodes.FirstOrDefault() ?? Keyword, Value);

    SyntaxBase IArtifactReferenceSyntax.SourceSyntax => Path;

    public ObjectSyntax? TryGetBody() => Value switch
    {
        ObjectSyntax body => body,
        IfConditionSyntax { Body: ObjectSyntax body } => body,
        ForSyntax { Body: ObjectSyntax body } => body,
        ForSyntax { Body: IfConditionSyntax { Body: ObjectSyntax body } } => body,
        _ => null,
    };

    public ObjectSyntax GetBody() =>
        TryGetBody() ?? throw new InvalidOperationException($"A valid stack body is not available on this stack due to errors. Use {nameof(TryGetBody)}() instead.");

    public bool HasCondition() => TryGetCondition() is not null;

    public SyntaxBase? TryGetCondition() => Value switch
    {
        IfConditionSyntax ifCondition => ifCondition.ConditionExpression,
        ForSyntax { Body: IfConditionSyntax ifCondition } => ifCondition.ConditionExpression,
        _ => null,
    };

    public ArtifactType GetArtifactType() => ArtifactType.Module;
}
