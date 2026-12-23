// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Bicep.Core;
using Bicep.Core.Diagnostics;
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.Cli.Helpers.Repl;

/// <summary>
/// The completions available at the cursor.
/// </summary>
/// <param name="Prefix">The part of the identifier that has already been typed.</param>
/// <param name="Candidates">The sorted names that match the prefix.</param>
public record ReplCompletions(string Prefix, ImmutableArray<string> Candidates)
{
    public static readonly ReplCompletions None = new("", []);
}

/// <summary>
/// Provides basic name completions for the REPL: symbols in scope, functions, types and members.
/// </summary>
public static class ReplCompletionProvider
{
    // Stands in for the name being completed, so that the parser reveals what kind of name is expected at the cursor.
    private const string Placeholder = "__repl_completion";

    private static readonly ImmutableArray<string> ConsoleCommands = ["clear", "exit", "help"];
    private static readonly ImmutableArray<string> DeclarationKeywords = [LanguageConstants.FunctionKeyword, LanguageConstants.TypeKeyword, LanguageConstants.VariableKeyword];
    private static readonly ImmutableArray<string> LiteralKeywords = [LanguageConstants.TrueKeyword, LanguageConstants.FalseKeyword, LanguageConstants.NullKeyword];

    /// <param name="textBeforeCursor">The unsubmitted input, up to the cursor.</param>
    /// <param name="compile">Compiles input together with the session's declarations, returning the offset at which the input starts.</param>
    public static ReplCompletions GetCompletions(string textBeforeCursor, Func<string, (SemanticModel Model, int InputOffset)> compile)
    {
        var prefix = Regex.Match(textBeforeCursor, @"[a-zA-Z_][a-zA-Z0-9_]*\z").Value;
        var prefixStart = textBeforeCursor.Length - prefix.Length;
        var input = textBeforeCursor[..prefixStart] + Placeholder;

        var lexer = new Lexer(new SlidingTextWindow(input), ToListDiagnosticWriter.Create());
        lexer.Lex();
        var tokens = lexer.GetTokens();

        // Without a token of its own, the placeholder is inside a string or a comment.
        if (tokens.FirstOrDefault(x => x.Text == Placeholder) is not { } placeholder)
        {
            return ReplCompletions.None;
        }

        var isStatementStart = tokens.TakeWhile(x => x != placeholder).LastOrDefault() is null or { Type: TokenType.NewLine };
        var (model, inputOffset) = compile(input + GetClosingText(tokens));

        // Look inside the placeholder rather than at its start, where the preceding node also matches.
        IEnumerable<string> names = [
            .. GetNames(model, inputOffset + prefixStart + 1, isStatementStart),
            .. prefixStart == 0 ? ConsoleCommands : [],
        ];

        return new(prefix, [
            .. names
                .Where(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Lexer.IsValidIdentifier(x))
                .Distinct()
                .Order(StringComparer.OrdinalIgnoreCase),
        ]);
    }

    /// <summary>
    /// Gets the text that closes any open brackets and interpolated strings. Without it, the parser discards incomplete
    /// constructs such as "concat(foo" altogether.
    /// </summary>
    private static string GetClosingText(IEnumerable<Token> tokens)
    {
        var closers = new Stack<string>();
        foreach (var token in tokens)
        {
            switch (token.Type)
            {
                case TokenType.LeftParen:
                    closers.Push(")");
                    break;
                case TokenType.LeftSquare:
                    closers.Push("]");
                    break;
                case TokenType.LeftBrace:
                    closers.Push("}");
                    break;
                case TokenType.StringLeftPiece:
                    closers.Push(Lexer.GetStringTokenInfo(token).isMultiLine ? "}'''" : "}'");
                    break;
                case TokenType.RightParen or TokenType.RightSquare or TokenType.RightBrace or TokenType.StringRightPiece:
                    closers.TryPop(out _);
                    break;
            }
        }

        return string.Concat(closers);
    }

    private static IEnumerable<string> GetNames(SemanticModel model, int offset, bool isStatementStart)
    {
        var identifier = model.Root.Syntax.TryFindMostSpecificNodeInclusive(offset, x => x is IdentifierSyntax);
        var access = identifier is null ? null : model.Binder.GetParent(identifier);
        var parent = access is null ? null : model.Binder.GetParent(access);

        return (access, parent) switch
        {
            (_, DecoratorSyntax) => [],
            // The parser accepts consecutive expressions, but a name can't directly follow another expression on the same line.
            (VariableAccessSyntax, ProgramSyntax) => isStatementStart ? [.. GetExpressionNames(model, offset), .. DeclarationKeywords] : [],
            (VariableAccessSyntax, _) => GetExpressionNames(model, offset),
            (TypeVariableAccessSyntax, _) => GetTypeNames(model),
            (PropertyAccessSyntax { BaseExpression: var target }, _) => (model.GetDeclaredType(target) ?? model.GetTypeInfo(target)) switch
            {
                // The properties of a namespace are types, which can't be used in an expression.
                NamespaceType @namespace => GetFunctionNames(@namespace),
                var type => GetPropertyNames(type),
            },
            (TypePropertyAccessSyntax { BaseExpression: var target }, _) => GetTypePropertyNames(model.GetDeclaredType(target)),
            _ => [],
        };
    }

    private static IEnumerable<string> GetExpressionNames(SemanticModel model, int offset)
    {
        var resolver = model.Binder.NamespaceResolver;
        var functionNames = resolver.GetNamespaceNames().Select(resolver.TryGetNamespace).SelectMany(GetFunctionNames);

        return [
            // A declaration can't refer to itself.
            .. model.Root.Declarations.Where(x => x is not TypeAliasSymbol && !x.DeclaringSyntax.Span.ContainsInclusive(offset)).Select(x => x.Name),
            .. GetLocalNames(model.Root.LocalScopes, offset),
            .. resolver.GetNamespaceNames(),
            // Declarations hide functions with the same name, even if they can't be used here themselves.
            .. functionNames.Except(model.Root.Declarations.Select(x => x.Name)),
            .. LiteralKeywords,
        ];
    }

    private static IEnumerable<string> GetLocalNames(IEnumerable<LocalScope> scopes, int offset)
        => scopes
            .Where(x => x.BindingSyntax.Span.ContainsInclusive(offset))
            .SelectMany(x => x.Locals.Select(local => local.Name).Concat(GetLocalNames(x.ChildScopes, offset)));

    private static IEnumerable<string> GetTypeNames(SemanticModel model)
        => [
            .. model.Root.TypeDeclarations.Select(x => x.Name),
            .. model.Binder.NamespaceResolver.GetKnownTypes().Select(x => x.Name),
            .. model.Binder.NamespaceResolver.GetNamespaceNames(),
        ];

    private static IEnumerable<string> GetFunctionNames(NamespaceType? type)
        => type?.MethodResolver.GetKnownFunctions().Values
            .Where(x => !x.FunctionFlags.HasFlag(FunctionFlags.ParamDefaultsOnly))
            .Select(x => x.Name) ?? [];

    private static IEnumerable<string> GetTypePropertyNames(TypeSymbol? type)
    {
        var unwrapped = type is TypeType typeType ? typeType.Unwrapped : type;
        var nonNullable = unwrapped is null ? null : TypeHelper.TryRemoveNullability(unwrapped) ?? unwrapped;

        // Unlike values, types only support member access on a single object type.
        return nonNullable is ObjectType ? GetPropertyNames(nonNullable) : [];
    }

    private static IEnumerable<string> GetPropertyNames(TypeSymbol? type)
        => type switch
        {
            // Literal keywords are parsed as values after a dot, so properties with those names need brackets.
            ObjectType objectType => objectType.Properties.Keys.Where(x => !LanguageConstants.NonContextualKeywords.ContainsKey(x)),
            DiscriminatedObjectType discriminated => [discriminated.DiscriminatorProperty.Name],
            // This includes nullable types, which are unions with null.
            UnionType union => union.Members.SelectMany(x => GetPropertyNames(x.Type)),
            _ => [],
        };
}
