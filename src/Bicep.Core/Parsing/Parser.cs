// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Navigation;
using Bicep.Core.Syntax;

namespace Bicep.Core.Parsing
{
    public class Parser(string text) : BaseParser(text)
    {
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
                if (declarationOrToken is ITopLevelDeclarationSyntax)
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
                    LanguageConstants.TargetScopeKeyword => this.TargetScope(leadingNodes),
                    LanguageConstants.MetadataKeyword => this.MetadataDeclaration(leadingNodes),
                    LanguageConstants.TypeKeyword => this.TypeDeclaration(leadingNodes),
                    LanguageConstants.ParameterKeyword => this.ParameterDeclaration(leadingNodes),
                    LanguageConstants.VariableKeyword => this.VariableDeclaration(leadingNodes),
                    LanguageConstants.FunctionKeyword => this.FunctionDeclaration(leadingNodes),
                    LanguageConstants.ResourceKeyword => this.ResourceDeclaration(leadingNodes),
                    LanguageConstants.OutputKeyword => this.OutputDeclaration(leadingNodes),
                    LanguageConstants.ModuleKeyword => this.ModuleDeclaration(leadingNodes),
                    LanguageConstants.TestKeyword => this.TestDeclaration(leadingNodes),
                    LanguageConstants.ImportKeyword => this.ImportDeclaration(leadingNodes),
                    LanguageConstants.ExtensionKeyword => this.ExtensionDeclaration(reader.Read(), leadingNodes),
                    LanguageConstants.AssertKeyword => this.AssertDeclaration(leadingNodes),
                    _ => leadingNodes.Length > 0
                        ? new MissingDeclarationSyntax(leadingNodes)
                        : Failure(current, b => b.UnrecognizedDeclaration()),
                },
                TokenType.NewLine => reader.Read(),

                _ => leadingNodes.Length > 0
                    ? new MissingDeclarationSyntax(leadingNodes)
                    : Failure(current, b => b.UnrecognizedDeclaration()),
            };

            string? ValidateKeyword(string keyword) =>
                expectedKeywords.Length == 0 || expectedKeywords.Contains(keyword) ? keyword : null;
        }

        private SyntaxBase TargetScope(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var assignment = WithRecovery(reader.Position, this.Assignment(), RecoveryFlags.None, TokenType.NewLine);
            var value = WithRecovery(reader.Position, this.ParseExpression(ExpressionFlags.AllowComplexLiterals), RecoveryFlags.None, TokenType.NewLine);

            return new TargetScopeSyntax(leadingNodes, keyword, assignment, value);
        }

        private SyntaxBase MetadataDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedMetadataIdentifier(), RecoveryFlags.None, TokenType.Assignment, TokenType.NewLine);
            var assignment = WithRecovery(reader.Position, this.Assignment(), GetSuppressionFlag(name), TokenType.NewLine);
            var value = WithRecovery(reader.Position, this.ParseExpression(ExpressionFlags.AllowComplexLiterals), GetSuppressionFlag(assignment), TokenType.NewLine);

            return new MetadataDeclarationSyntax(leadingNodes, keyword, name, assignment, value);
        }

        private SyntaxBase ParameterDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedParameterIdentifier(), RecoveryFlags.None, TokenType.Identifier, TokenType.NewLine);
            var type = WithRecovery(reader.Position, Type(allowOptionalResourceType: false), GetSuppressionFlag(name), TokenType.Assignment, TokenType.LeftBrace, TokenType.NewLine);

            // TODO: Need a better way to choose the terminating token
            SyntaxBase? modifier = reader.Peek().Type switch
            {
                TokenType.NewLine or TokenType.EndOfFile => null,
                TokenType.Assignment => this.ParameterDefaultValue(),
                _ => WithRecovery(reader.Position, Failure(reader.Peek(), b => b.ExpectedParameterContinuation()), GetSuppressionFlag(type), TokenType.NewLine),
            };

            return new ParameterDeclarationSyntax(leadingNodes, keyword, name, type, modifier);
        }

        private SyntaxBase ParameterDefaultValue()
        {
            var assignmentToken = reader.Read();
            SyntaxBase defaultValue = WithRecovery(reader.Position, this.ParseExpression(ExpressionFlags.AllowComplexLiterals), RecoveryFlags.None, TokenType.NewLine);

            return new ParameterDefaultValueSyntax(assignmentToken, defaultValue);
        }

        private SyntaxBase OutputDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedOutputIdentifier(), RecoveryFlags.None, TokenType.Identifier, TokenType.NewLine);
            var type = WithRecovery(reader.Position, Type(allowOptionalResourceType: true), GetSuppressionFlag(name), TokenType.Assignment, TokenType.NewLine);
            var assignment = WithRecovery(reader.Position, this.Assignment(), GetSuppressionFlag(type), TokenType.NewLine);
            var value = WithRecovery(reader.Position, this.ParseExpression(ExpressionFlags.AllowComplexLiterals), GetSuppressionFlag(assignment), TokenType.NewLine);

            return new OutputDeclarationSyntax(leadingNodes, keyword, name, type, assignment, value);
        }

        private SyntaxBase ResourceDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedResourceIdentifier(), RecoveryFlags.None, TokenType.StringComplete, TokenType.StringLeftPiece, TokenType.NewLine);

            // TODO: Unify StringSyntax with TypeSyntax
            var type = WithRecovery(
                reader.Position,
                RequiredString(b => b.ExpectedResourceTypeString()),
                GetSuppressionFlag(name),
                TokenType.Assignment, TokenType.NewLine);

            var existingKeyword = GetOptionalKeyword(LanguageConstants.ExistingKeyword);
            var assignment = WithRecovery(reader.Position, this.Assignment(), GetSuppressionFlag(type), TokenType.LeftBrace, TokenType.NewLine);

            var newlines = !assignment.IsSkipped && reader.Peek(skipNewlines: true).IsKeyword(LanguageConstants.IfKeyword)
                ? this.NewLines().ToImmutableArray()
                : [];

            var current = reader.Peek();
            var value = WithRecovery(
                reader.Position,
                current.Type switch
                {
                    TokenType.Identifier when current.Text == LanguageConstants.IfKeyword => this.IfCondition(ExpressionFlags.AllowResourceDeclarations | ExpressionFlags.AllowComplexLiterals, insideForExpression: false),
                    TokenType.LeftBrace => this.Object(ExpressionFlags.AllowResourceDeclarations | ExpressionFlags.AllowComplexLiterals),
                    TokenType.LeftSquare => this.ForExpression(ExpressionFlags.AllowResourceDeclarations | ExpressionFlags.AllowComplexLiterals, isResourceOrModuleContext: true),
                    _ => Failure(current, b => b.ExpectBodyStartOrIfOrLoopStart())
                },
                GetSuppressionFlag(assignment),
                TokenType.NewLine);

            return new ResourceDeclarationSyntax(leadingNodes, keyword, name, type, existingKeyword, assignment, newlines, value);
        }

        private SyntaxBase ModuleDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedModuleIdentifier(), RecoveryFlags.None, TokenType.StringComplete, TokenType.StringLeftPiece, TokenType.NewLine);

            // TODO: Unify StringSyntax with TypeSyntax
            var path = WithRecovery(
                reader.Position,
                RequiredString(b => b.ExpectedModulePathString()),
                GetSuppressionFlag(name),
                TokenType.Assignment, TokenType.NewLine);

            var assignment = WithRecovery(reader.Position, this.Assignment(), GetSuppressionFlag(path), TokenType.LeftBrace, TokenType.NewLine);
            var newlines = reader.Peek(skipNewlines: true).IsKeyword(LanguageConstants.IfKeyword)
                ? this.NewLines().ToImmutableArray()
                : [];

            var current = reader.Peek();
            var value = WithRecovery(
                reader.Position,
                current.Type switch
                {
                    TokenType.Identifier when current.Text == LanguageConstants.IfKeyword => this.IfCondition(ExpressionFlags.AllowComplexLiterals, insideForExpression: false),
                    TokenType.LeftBrace => this.Object(ExpressionFlags.AllowComplexLiterals),
                    TokenType.LeftSquare => this.ForExpression(ExpressionFlags.AllowComplexLiterals, isResourceOrModuleContext: true),
                    _ => Failure(current, b => b.ExpectBodyStartOrIfOrLoopStart())
                },
                GetSuppressionFlag(assignment),
                TokenType.NewLine);

            return new ModuleDeclarationSyntax(leadingNodes, keyword, name, path, assignment, newlines, value);
        }
        private SyntaxBase TestDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedTestIdentifier(), RecoveryFlags.None, TokenType.StringComplete, TokenType.StringLeftPiece, TokenType.NewLine);

            // TODO: Unify StringSyntax with TypeSyntax
            var path = WithRecovery(
                reader.Position,
                RequiredString(b => b.ExpectedTestPathString()),
                GetSuppressionFlag(name),
                TokenType.Assignment, TokenType.NewLine);

            var assignment = WithRecovery(reader.Position, this.Assignment(), GetSuppressionFlag(path), TokenType.LeftBrace, TokenType.NewLine);

            var current = reader.Peek();
            var value = WithRecovery(
                reader.Position,
                current.Type switch
                {
                    TokenType.LeftBrace => this.Object(ExpressionFlags.AllowComplexLiterals),
                    _ => Failure(current, b => b.ExpectedCharacter("{"))
                },
                GetSuppressionFlag(assignment),
                TokenType.NewLine);

            return new TestDeclarationSyntax(leadingNodes, keyword, name, path, assignment, value);
        }

        private ParseResult ImportDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();

            // Provider namespace declarations use the `provider` keyword as of Bicep 0.23, but to avoid breaking
            // extensibility users without warning, the `import` keyword is shared between provider declarations and
            // compile-time imports. If the token following the keyword is a string, assume the statement is a provider
            // declaration.
            // TODO(extensibility): Consider removing this
            return reader.Peek().Type switch
            {
                TokenType.StringLeftPiece or
                TokenType.StringComplete => ExtensionDeclaration(keyword, leadingNodes),
                _ => CompileTimeImportDeclaration(keyword, leadingNodes),
            };
        }

        private SyntaxBase AssertDeclaration(IEnumerable<SyntaxBase> leadingNodes)
        {
            var keyword = reader.Read();
            var name = this.IdentifierWithRecovery(b => b.ExpectedAssertIdentifier(), RecoveryFlags.None, TokenType.Assignment, TokenType.NewLine);
            var assignment = WithRecovery(reader.Position, this.Assignment(), GetSuppressionFlag(name), TokenType.NewLine);
            var value = WithRecovery(reader.Position, this.ParseExpression(ExpressionFlags.AllowComplexLiterals), GetSuppressionFlag(assignment), TokenType.NewLine);

            return new AssertDeclarationSyntax(leadingNodes, keyword, name, assignment, value);
        }
    }
}
