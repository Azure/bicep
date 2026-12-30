// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Features;
using Bicep.Core.Syntax;

namespace Bicep.Core.Parsing
{
    public class ParamsParser : BaseParser
    {
        private readonly IFeatureProvider featureProvider;

        public ParamsParser(string text, IFeatureProvider featureProvider) : base(text)
        {
            this.featureProvider = featureProvider;
        }

        public override ProgramSyntax Program()
        {
            var declarationsOrTokens = new List<SyntaxBase>();

            while (!this.IsAtEnd())
            {
                // this produces either a declaration node, skipped tokens node or just a token
                var declarationOrToken = Declaration();
                declarationsOrTokens.Add(declarationOrToken);

                // if skipped node is returned above, the newline is not consumed
                // if newline token is returned, we must not expect another (could be a beginning of a declaration)
                if (declarationOrToken is StatementSyntax)
                {
                    // declarations must be followed by a newline or the file must end
                    var newLine = this.NewLineOrEof();
                    if (newLine != null)
                    {
                        declarationsOrTokens.Add(newLine);
                    }
                }
            }

            var endOfFile = reader.Read();
            var programSyntax = new ProgramSyntax(declarationsOrTokens, endOfFile);

            var parsingErrorVisitor = new ParseDiagnosticsVisitor(this.ParsingErrorTree);
            parsingErrorVisitor.Visit(programSyntax);

            return programSyntax;
        }

        protected override ParseResult ParseDeclaration(string[] expectedKeywords)
        {
            var leadingNodes = DecorableSyntaxLeadingNodes().ToImmutableArray();

            var current = reader.Peek();

            return current.Type switch
            {
                TokenType.Identifier => ValidateKeyword(current.Text) switch
                {
                    LanguageConstants.UsingKeyword => this.UsingDeclaration(leadingNodes),
                    LanguageConstants.ExtendsKeyword => this.ExtendsDeclaration(leadingNodes),
                    LanguageConstants.ParameterKeyword => this.ParameterAssignment(leadingNodes),
                    LanguageConstants.VariableKeyword => this.VariableDeclaration(leadingNodes),
                    LanguageConstants.ImportKeyword => this.CompileTimeImportDeclaration(reader.Read(), leadingNodes),
                    LanguageConstants.ExtensionConfigKeyword => this.ExtensionConfigAssignment(leadingNodes),
                    LanguageConstants.ExtensionKeyword => this.ExtensionDeclaration(reader.Read(), leadingNodes),
                    LanguageConstants.TypeKeyword => this.TypeDeclaration(leadingNodes),
                    _ => Failure(current, b => b.UnrecognizedParamsFileDeclaration(featureProvider.ModuleExtensionConfigsEnabled)),
                },
                TokenType.NewLine => reader.Read(),
                _ => Failure(current, b => b.UnrecognizedParamsFileDeclaration(featureProvider.ModuleExtensionConfigsEnabled)),
            };

            string? ValidateKeyword(string keyword) =>
                expectedKeywords.Length == 0 || expectedKeywords.Contains(keyword) ? keyword : null;
        }

        private ParseResult UsingDeclaration(ImmutableArray<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();

            ParseResult result = reader.Peek().Type switch
            {
                TokenType.Identifier => GetOptionalKeyword(LanguageConstants.NoneKeyword) is { } none
                    ? new NoneLiteralSyntax(none)
                    : ExpectedKeyword(LanguageConstants.NoneKeyword),
                TokenType.StringComplete => RequiredString(b => b.ExpectedFilePathString()),
                _ => SkipEmpty(b => b.ExpectedSymbolListOrWildcard()),
            };

            if (result.Syntax is not { } expression)
            {
                return result;
            }

            var current = this.reader.Peek();
            var withClause = current.Type switch
            {
                TokenType.EndOfFile or
                TokenType.NewLine => this.SkipEmpty(),
                _ => WithRecovery(reader.Position, this.UsingWithClause(), GetSuppressionFlag(expression), TokenType.NewLine),
            };

            return new UsingDeclarationSyntax(leadingNodes, keyword, expression, withClause);
        }

        private ExtendsDeclarationSyntax ExtendsDeclaration(ImmutableArray<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var path = WithRecovery(
                reader.Position,
                RequiredString(b => b.ExtendsPathHasNotBeenSpecified()),
                GetSuppressionFlag(keyword),
                TokenType.NewLine);

            return new ExtendsDeclarationSyntax(leadingNodes, keyword, path);
        }

        private SyntaxBase ParameterAssignment(ImmutableArray<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedParameterIdentifier(), RecoveryFlags.None, TokenType.Identifier, TokenType.NewLine);
            var assignment = WithRecovery(reader.Position, this.Assignment(), GetSuppressionFlag(name), TokenType.NewLine);
            var value = WithRecovery(reader.Position, this.ParseExpression(ExpressionFlags.AllowComplexLiterals), GetSuppressionFlag(assignment), TokenType.NewLine);

            return new ParameterAssignmentSyntax(leadingNodes, keyword, name, assignment, value);
        }

        private ExtensionConfigAssignmentSyntax ExtensionConfigAssignment(IEnumerable<SyntaxBase> leadingNodes)
        {
            var extKeyword = reader.Read();
            var aliasSyntax = this.IdentifierWithRecovery(b => b.ExpectedExtensionAliasName(), RecoveryFlags.None, TokenType.Identifier, TokenType.NewLine);
            var withClause = WithRecovery(reader.Position, this.ExtensionWithClause(), GetSuppressionFlag(aliasSyntax), TokenType.NewLine);

            return new(leadingNodes, extKeyword, aliasSyntax, withClause);
        }

        private ParseResult ExtensionWithClause()
        {
            if (GetOptionalKeyword(LanguageConstants.WithKeyword) is not { } keyword)
            {
                return ExpectedKeyword(LanguageConstants.WithKeyword);
            }

            var config = WithRecovery(reader.Position, this.Object(ExpressionFlags.AllowComplexLiterals), RecoveryFlags.None, TokenType.NewLine);

            return new ExtensionWithClauseSyntax(keyword, config);
        }

        private ParseResult UsingWithClause()
        {
            if (GetOptionalKeyword(LanguageConstants.WithKeyword) is not { } keyword)
            {
                return Failure(reader.Peek(), b => b.ExpectedWithKeywordOrNewLine());
            }

            var config = WithRecovery(reader.Position, this.Object(ExpressionFlags.AllowComplexLiterals), RecoveryFlags.None, TokenType.NewLine);

            return new UsingWithClauseSyntax(keyword, config);
        }
    }
}
