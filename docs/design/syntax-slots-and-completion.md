# Grammar-driven parser, syntax tree and completion

Status: draft, not scheduled.

Scope: the Bicep parser (`BaseParser`, `Parser`, `ParamsParser`, `ReplParser`), the syntax tree under `src/Bicep.Core/Syntax`, the visitors and rewriters over it, and how the language server works out the completion context (`BicepCompletionContext`, `SyntaxMatcher`, `SyntaxPatterns`). The lexer stays as it is.

Non-goals:

- **A fully newline-insensitive grammar.** Newlines stay meaningful (section 8, decision 7).
- **Incremental parsing or lexing**, or a Roslyn-style red/green tree. Nodes stay immutable, parents are still found through `SyntaxHierarchy`, and only the edited file is relexed and reparsed. Lexing is a small share of per-keystroke work, and Bicep's lexer state (string interpolation, multi-line strings, block comments) makes resuming mid-file error-prone. The lexer should keep its mode as an explicit value so it could restart from a given point if numbers ever justify it.
- **Symbol tables and name binding.** A scope-chain redesign is separate.
- **Building completion items.** `BicepCompletionProvider`, snippets and module references keep producing the items; only how the context is found changes.

---

## 1. Problem

The parser knows what it expects at every position, but that knowledge lives only in its control flow. Everything downstream reconstructs it, each in its own way.

**What a node contains is written down four times.** For `ResourceDeclarationSyntax`, the order and types of its parts appear in:

1. the parser method that builds it (`BaseParser`, 1,854 lines);
2. the node's constructor and properties, with runtime type checks (`AssertSyntaxType`, about 55 slots);
3. `CstVisitor` and `AstVisitor`, which list its children in order;
4. `SyntaxRewriteVisitor` (about 1,460 lines), which rebuilds it.

The completion code adds a fifth, implicit copy as tree-shape patterns.

**Missing and unexpected input look the same, and neither says what was expected.**

- Recovery puts a `SkippedTriviaSyntax` in the slot. It holds skipped text and a diagnostic, but not what the slot needed.
- `Expect(TokenType type, ...)` throws an `ExpectedTokenException` that carries only the diagnostic. `WithRecovery` catches it, rewinds to where the construct started, and skips to a sync token. One missing token can turn a mostly valid construct into skipped text.
- `IdentifierSyntax` hides a skipped child behind `IsValid`.
- `SkippedTriviaSyntax` is checked by hand about 80 times outside the parser and syntax folders, and `IsValid` about 30 times.

**Child lists mix tokens and nodes.** `ProgramSyntax.Children`, `ObjectSyntax.Children` and `ArraySyntax.Children` are `ImmutableArray<SyntaxBase>` holding nodes and `NewLine` tokens. Consumers filter with `OfType<...>()`.

**Completion reconstructs the context from the tree's shape.** `BicepCompletionContext` (about 1,500 lines) computes 57 `BicepCompletionContextKind` flags with about 40 `IsXxxContext` predicates and 212 `SyntaxMatcher.IsTailMatch` calls, plus by-example patterns (`SyntaxPattern`, `CompositeSyntaxPattern`) for `extension` declarations. One context often needs several patterns:

```csharp
private static bool IsResourceTypeContext(IList<SyntaxBase> matchingNodes, int offset) =>
    // resource foo | =
    SyntaxMatcher.IsTailMatch<ResourceDeclarationSyntax>(matchingNodes, resource => IsBetweenNodes(offset, resource.Name, resource.Type)) ||
    // resource foo 'f|oo'
    SyntaxMatcher.IsTailMatch<ResourceDeclarationSyntax, StringSyntax, Token>(matchingNodes, (resource, @string, _) => resource.Type == @string) ||
    // resource foo fo|o
    SyntaxMatcher.IsTailMatch<ResourceDeclarationSyntax, SkippedTriviaSyntax, Token>(matchingNodes, (resource, skipped, _) => resource.Type == skipped);
```

All three mean "the cursor is in the resource type slot".

**Why the earlier, incremental version of this design wasn't enough.** Typed slots alone, with the parser left as is, can't give completion a clean API. Completion needs "which slot is the cursor in, and what does it expect", for filled and missing slots alike, plus "what can come after this slot". With a hand-written parser, that information either has to be duplicated (a hand-written slot list per node, a sixth copy) or is lost (completing on a plain child node, which can't say which slot it fills). The only way to have it once is to make the grammar data.

---

## 2. Approach

**The grammar is a value.** Each node type is defined once, by a combinator expression that lists its fields in order. From that one definition we get:

| From the grammar | Replaces |
|---|---|
| The parser | `BaseParser`'s hand-written methods, `WithRecovery`, `ExpectedTokenException` |
| Error recovery that never throws (FIRST/FOLLOW sets) | Rewind-and-skip recovery |
| Each node's fields, in order, with names, accessors and what they expect (`SyntaxRule.Fields`) | `GetSlots()`-style metadata, `AssertSyntaxType` |
| Generic child enumeration and rebuilding | Most of `CstVisitor` and `SyntaxRewriteVisitor` |
| What's expected at, and after, any position | `IsXxxContext` predicates, `SyntaxMatcher`, `SyntaxPatterns` |

**The syntax tree borrows from Roslyn.** Missing pieces are zero-width placeholders that record what was expected. Skipped tokens are trivia, not nodes. Parse diagnostics live next to the tree, not in it.

### How Roslyn and TypeScript compare

| | Roslyn | TypeScript | This design |
|---|---|---|---|
| Grammar | Hand-written parser; node shapes generated from `Syntax.xml` | Hand-written parser; node shapes are TS interfaces | Combinator grammar; parser and shapes both derived from it |
| Slot types | Generated, single base type per slot | Union types | C# 15 unions (`SyntaxSlot<...>`) |
| Missing pieces | Zero-width missing tokens; missing expressions are identifier nodes around a missing token | `createMissingNode(kind)` | One `MissingSyntax` for missing tokens and nodes; what was expected comes from the grammar |
| Skipped tokens | Trivia on the next token | Diagnostics only | Trivia on the next token |
| Completion context | Token left of the cursor plus hand-written context flags and keyword recommenders | Preceding token plus hand-written switches | SyntaxToken left of the cursor plus slot lookup from node shapes; "what comes next" derived from the grammar |

The main difference: both compilers still hand-write "what can follow here" for completion. Deriving it from the grammar is what makes Bicep's completion context mostly generic.

---

## 3. Architecture

```mermaid
flowchart LR
    L["Lexer<br/>(unchanged)"] --> R["TokenReader<br/>(index over the token array)"]
    G["Grammar<br/>(static combinators, analyzed once)"] --> P["Parse(tokens)"]
    R --> P
    P --> T["ParseResult&lt;ProgramSyntax&gt;<br/>tree + diagnostics"]
    G --> S["Fields<br/>(ordered fields, expectations, FIRST/FOLLOW)"]
    S --> V["Generic visitors and rewriter"]
    S --> C["Completion<br/>(SlotFinder + switch)"]
    T --> V
    T --> C
```

---

## 4. Syntax tree model

### 4.1 Nodes, tokens and lists

```csharp
public abstract class SyntaxNode : IPositionable { ... }      // everything in the tree; renamed from SyntaxBase

public class SyntaxToken : SyntaxNode                           // renamed from Token; a node with no children, with trivia
{
    public TokenType Type { get; }
    public TextSpan Span { get; }
    public virtual string Text { get; }
    public ImmutableArray<SyntaxTrivia> LeadingTrivia { get; }
    public ImmutableArray<SyntaxTrivia> TrailingTrivia { get; }
}

public readonly struct SyntaxList<T> where T : SyntaxNode { ... }
public sealed class SeparatedSyntaxList<T> where T : SyntaxNode      // T is a specific type or category, never SyntaxNode itself
{
    public ImmutableArray<T> Items { get; }
    public ImmutableArray<SyntaxSlot<SyntaxToken>> Separators { get; }   // Separators.Length == Math.Max(Items.Length - 1, 0)
    public IEnumerable<SyntaxNode> GetWithSeparators();             // item, separator, item, ... in source order
}
```

Tokens stay nodes, as in TypeScript and SwiftSyntax. Roslyn separates them mainly for performance: its public tokens are structs, so it doesn't allocate an object per token. Bicep has no red/green split and its tokens are already objects, so that reason doesn't apply. Keeping tokens apart from non-terminals isn't needed either: slots and lists are typed with specific node types or categories (`StringSyntax`, `ExpressionSyntax`, `StatementSyntax`), which a token can't match. Generic code (walking, `SyntaxHierarchy`, finding the node at an offset) works on `SyntaxNode` and includes tokens; `AstVisitor` and `CstVisitor` keep today's split between skipping and visiting tokens.

Node classes keep the `XxxSyntax` naming. Dropping the suffix would clash with `System` types (`String`, `Object`, `Array`) and blur the line with semantic types (`ResourceSymbol`), and `XxxSyntaxNode` only makes names longer.

Mixed child lists go away. `ObjectSyntax`, `ArraySyntax`, `ProgramSyntax` and argument lists hold separated lists that strictly alternate item, separator, item, as Roslyn's `SeparatedSyntaxList` does. Each separator is a `,` or `NewLine` token, or `MissingSyntax` where one should be.

**Newlines have two roles, and they're represented differently.** Bicep is newline-sensitive on purpose: newlines end statements and members, and they bound error recovery. But some newlines carry no meaning; the grammar only allows them for layout.

- **Separator newlines stay `NewLine` tokens.** They are separators in the lists above, stay in recovery sets, and single-token deletion never skips them. The lexer already merges consecutive line breaks into one `NewLine` token.
- **Layout newlines become trivia** (`SyntaxTriviaType.NewLine`) on the next token, like Roslyn's end-of-line trivia. The grammar says where they're allowed (`AllowNewLines()`, section 5.4). This replaces the newline fields nodes carry today only to stay lossless (`TernaryOperationSyntax`'s `newlinesBeforeQuestion`, `ForSyntax`'s `openNewlines`, `LambdaSyntax`'s `newlinesBeforeBody`, newlines mixed into argument lists).
- **Everywhere else a newline is a recovery point,** as today. `resource foo` followed by `'type'` on the next line still ends the declaration at the newline.

The rules per list match today's parser (`HandleArrayOrObjectElements`, `HandleFunctionElements`):

| List | Items | Separator | Layout newlines |
|---|---|---|---|
| `ProgramSyntax` | declarations | `NewLine` | none |
| `ObjectSyntax` | properties, nested resources | `NewLine` or a single `,` | right after `{` and right before `}` |
| `ArraySyntax` | items | `NewLine` or a single `,` | right after `[` and right before `]` |
| Function arguments | expressions | `,` | anywhere between arguments; no trailing comma |

- **A missing separator** is `MissingSyntax`, inserted when an item ends and the next token can start another item: `[a b]`, `{ a: 1 b: 2 }`, `f(a` ⏎ `b)`. The diagnostic is today's ("expected newline or comma", "expected comma"), and the next item is parsed normally, so it keeps its structure for completion and checking.
- **An extra separator** is a skipped token with a diagnostic: the newline in `a,` ⏎ `b` inside an object (today's `UnexpectedNewLineAfterCommaSeparator`), or the second comma in `a,,b`. This keeps `Items` and `Separators` aligned.

### 4.2 Missing pieces

Missing pieces are a parser concept: the lexer only produces tokens for text that is there, and "something should be here" is a judgment the parser makes from the grammar. So there's one placeholder for missing tokens and missing nodes, and it belongs to the syntax tree, not to `SyntaxToken`:

```csharp
public sealed class MissingSyntax(int position) : SyntaxNode     // zero-width marker, nothing else
{
    public override TextSpan Span { get; } = new(position, 0);
}
```

- **Every `SyntaxToken` is real text from the lexer.** Code that works on tokens (formatter, semantic tokens, `SyntaxStringifier`) never meets an empty placeholder token. Lexer errors (unrecognized characters, unterminated strings) are still real text, so they stay tokens.
- **`MissingSyntax` doesn't record what was expected.** The field's parser already knows (section 5.5): the node types, the token kind and any contextual keyword such as `existing`. Storing it on the placeholder would duplicate the grammar and only cover missing fields, not filled ones.
- **It is always zero-width;** skipped text never sits inside it (section 4.3).
- Roslyn uses missing *tokens* instead, so that typed token slots stay non-nullable without unions. `SyntaxSlot<SyntaxToken>` gives Bicep the same typing.

### 4.3 Skipped tokens

Tokens the parser can't use become trivia on the next real token, including `EndOfFile`:

```csharp
public sealed class SkippedTokensSyntaxTrivia(TextSpan span, ImmutableArray<SyntaxToken> tokens)
    : SyntaxTrivia(SyntaxTriviaType.SkippedTokens, span, string.Concat(tokens.Select(t => t.ToString())))
{
    public ImmutableArray<SyntaxToken> Tokens { get; } = tokens;
}
```

- The tree stays lossless: each skipped token keeps its own trivia, and `SyntaxStringifier` already prints leading trivia.
- `SkippedTriviaSyntax` and `IdentifierSyntax.IsValid` are retired. `IdentifierSyntax` holds only a real identifier token; a missing identifier is `MissingSyntax` in its slot.
- Skipped text no longer widens a slot's span, so `resource foo fo|o =` has a zero-width missing type slot before the skipped `foo`, and section 7.1 maps the cursor back to it.

### 4.4 Trivia and token text stay as they are

Tokens keep their text, and whitespace, comments and pragmas stay `SyntaxTrivia` on tokens. Two ways to store less were considered and deferred until measurement shows syntax allocations matter:

1. **Whitespace as a string on the token** instead of a trivia object, with the lexer sharing common runs.
2. **Tokens pointing into the source text** (span plus a source reference) instead of holding strings, as TypeScript does. Built tokens (`SyntaxFactory`, the decompiler, code fixes) would still hold their own text, and identifier names would need interning, because binding reads `IdentifierName` constantly.

Both are likely small next to semantic models and type data, and the second adds invariants (a token's span must point into its own source; built tokens take a different path). Comments and pragmas stay stored in any case: `#disable-next-line` is read on every compile, the decompiler creates comments that have no source text, and the formatter places comments.

A cheap change that needs no redesign can happen at any time: the lexer reuses shared strings for common whitespace runs instead of allocating one per run.

### 4.5 Diagnostics next to the tree

```csharp
public sealed record ParseResult<T>(T Root, ImmutableArray<IDiagnostic> Diagnostics) where T : SyntaxNode;
```

- Every entry point returns a `ParseResult`: whole files (`ProgramSyntax`), the REPL, and partial parses (single expressions, snippets parsed by tests or code fixes). Partial parses have no `ProgramSyntax`, which is why diagnostics don't live on it.
- `BicepSourceFile` keeps the `ParseResult` alongside today's lexing errors. `ParseDiagnosticsVisitor` is retired.
- Rewriters produce trees, not parse results. Rewritten trees are for emitting text (formatting, code fixes), and their text is reparsed when diagnostics are needed, as today.

### 4.6 Typed slots

A field is one of three kinds, each represented once:

| Kind | Type | Example |
|---|---|---|
| Always present (how the node was recognized) | plain type | `SyntaxToken Keyword` |
| Optional | nullable | `SyntaxToken? ExistingKeyword` |
| Required, possibly missing | `SyntaxSlot<...>` | `SyntaxSlot<SyntaxToken> Assignment`, `SyntaxSlot<StringSyntax> Type` |

`SyntaxSlot` is a C# 15 union of the accepted types plus `MissingSyntax`. Because `SyntaxToken` is a `SyntaxNode`, required tokens use the same union as required nodes.

```csharp
public union SyntaxSlot<T>(T, MissingSyntax) : IPositionable where T : SyntaxNode
{
    public bool IsMissing => this is MissingSyntax;
    public T? GetValueOrDefault() => this is T value ? value : null;
    public bool TryGetValue(out T value) { ... }   // also a union pattern member, used by the compiler for 'is T'
    public SyntaxNode Node => ...;                  // T or MissingSyntax, for generic walking
    public TextSpan Span => Node.Span;
}
// Plus SyntaxSlot<T1, T2> and SyntaxSlot<T1, T2, T3>, with the same members.
```

`SyntaxSlot` carries no metadata; expectations come from the grammar (section 5.5).

```csharp
public sealed class ResourceDeclarationSyntax : StatementSyntax
{
    public SyntaxList<DecoratorSyntax> Decorators { get; }
    public SyntaxToken Keyword { get; }
    public SyntaxSlot<IdentifierSyntax> Name { get; }
    public SyntaxSlot<StringSyntax> Type { get; }
    public SyntaxToken? ExistingKeyword { get; }
    public SyntaxSlot<SyntaxToken> Assignment { get; }
    public SyntaxSlot<ObjectSyntax, IfConditionSyntax, ForSyntax> Value { get; }
}

var body = resource.Value switch     // exhaustive
{
    ObjectSyntax obj => obj,
    IfConditionSyntax ifCondition => ifCondition.Body as ObjectSyntax,
    ForSyntax loop => loop.Body as ObjectSyntax,
    MissingSyntax => null,
};

if (resource.Assignment.IsMissing) { ... }
var assignment = resource.Assignment.GetValueOrDefault();   // SyntaxToken?; nullable analysis forces the check
```

Keeping reads cheap:

- **Members modelled on `Nullable<T>`** (`IsMissing`, `GetValueOrDefault()`, `TryGetValue`) keep most reads to one step, with the missing case visible. The check isn't named `HasValue`: in the C# 15 union pattern, `HasValue` means "`Value` isn't null", a different question.
- **Spans need no unwrapping.** `SyntaxSlot` implements `IPositionable`, so `TextSpan.Between(...)`, diagnostic positions and cursor checks take it directly; a missing slot is zero-width at the right position.
- **Building trees needs no extra code.** Each case type converts to the union implicitly, so `SyntaxFactory`, rewriters and code fixes keep passing a `SyntaxToken` or node.
- **The formatter**, the main reader of punctuation, lays out slots through one helper that skips `MissingSyntax`.
- **No `SyntaxSlot<SyntaxToken>.Text` returning `""` when missing.** That would bring back the silent behavior a placeholder token has.

Single-type slots whose type is a category stay as unions too (`SyntaxSlot<ExpressionSyntax>`, `SyntaxSlot<TypeSyntax>`), so every required field has the same shape.

---

## 5. Grammar

The code below was compiled and run as a prototype on .NET 10, with simplified stand-ins for Bicep's syntax types (spans as tuples, diagnostics as strings) and the hand-written struct version of `SyntaxSlot`. It's shown here with Bicep's real types. Results are in section 5.8.

### 5.1 Names

The vocabulary follows common combinator libraries (Parsec, Pidgin, and [this introduction](https://gist.github.com/yelouafi/556e5159e869952335e01f6b473c4ec1)), plus *field*, the name grammar tools for syntax trees use for a node's named children (tree-sitter's `field(...)`, Roslyn's `Syntax.xml`, Python's `ast._fields`).

| Combinator | Produces | Purpose |
|---|---|---|
| `Token(type)` | `Parser<SyntaxToken>` | One token of a type |
| `Keyword("text")` | `Parser<SyntaxToken>` | An identifier token with that text; Bicep keywords are contextual |
| `Optional(p)` | `Parser<T?>` | A field that may be absent. Required is the default (section 5.5) |
| `OneOf(p1, p2)` | `Parser<SyntaxSlot<T1, T2>>` | Alternatives in a field; dispatches on FIRST sets |
| `OneOf<TBase>(p1, p2)` | `Parser<TBase>` | Alternatives with a shared base, for list items (statements, expressions); never missing |
| `item.SeparatedBy(separator)` | `Parser<SeparatedSyntaxList<T>>` | Program, object and array bodies, argument lists |
| `p.AllowNewLines()`, `p.AllowNewLinesBefore()` | `Parser<T>` | Newlines anywhere inside `p`, or only before it, are layout trivia (section 4.1) |
| `Rule<TNode>().Field(x => x.Prop, p)...Build(...)` | `SyntaxRule<TNode>` | A grammar rule: a sequence of named fields that builds one node type (the gist's `apply`). Each `SyntaxField` names the node property it fills |
| `p.Labeled(b => ...)` | `Parser<T>` | The "expected ..." diagnostic when `p` is missing; the gist's `label`. Tokens and keywords get one automatically (section 5.6) |
| `p.Map(f)` | `Parser<TResult>` | Wraps a result (`SyntaxToken` to `IdentifierSyntax`) |
| `p.When(context => ...)` | `Parser<T>` | A guard for `OneOf` alternatives whose FIRST sets overlap (LL(k) lookahead) |
| `Lazy(() => p)` | `Parser<T>` | Recursion |
| `Operators(primary).Prefix(...).Infix(...).Postfix(...)` | `Parser<ExpressionSyntax>` | Expressions with a Pratt parser: prefix, infix and postfix operators, access chains and the ternary (section 5.10) |
| `Custom(...)` | `Parser<T>` | A hand-written parser with a declared FIRST set: the bridge to `BaseParser`, and lambdas |

Combinators that describe the grammar are static (`Token`, `Keyword`, `Optional`, `OneOf`, `Rule`, `Lazy`); ones that transform or configure a single parser are postfix (`Labeled`, `Map`, `When`, `SeparatedBy`, `AllowNewLines`). `SeparatedBy` is a C# 14 extension member because it needs `T : SyntaxNode`.

Not adopted: generator- or LINQ-style sequencing (the gist's `go`). It hides each next parser inside a callback, so FIRST sets, FOLLOW sets and fields couldn't be computed. Brackets need no `Between`: an object is a `Rule` whose last field is a required `}` (a `SyntaxSlot<SyntaxToken>` property).

### 5.2 Token sets and parse context

```csharp
// FIRST and recovery sets. Fixed size, so unions don't allocate.
public readonly record struct TokenSet(ulong Types, ulong Keywords, bool StatementStarts = false)
{
    public static TokenSet Of(TokenType type) => new(1UL << (int)type, 0);
    public static TokenSet OfKeyword(string keyword) => new(0, 1UL << KeywordTable.IndexOf(keyword));   // contextual keywords, numbered once
    public static TokenSet StatementStart => new(0, 0, StatementStarts: true);

    public static TokenSet operator |(TokenSet a, TokenSet b) =>
        new(a.Types | b.Types, a.Keywords | b.Keywords, a.StatementStarts || b.StatementStarts);

    public bool Contains(TokenType type) => (Types & (1UL << (int)type)) != 0;

    public bool Contains(SyntaxToken token) =>
        (Types & (1UL << (int)token.Type)) != 0 ||
        (token.Type == TokenType.Identifier && KeywordTable.TryGetIndex(token.Text, out var i) && (Keywords & (1UL << i)) != 0);

    // A keyword is an identifier token, so a keyword set overlaps any set that accepts identifiers.
    public bool Overlaps(TokenSet other) =>
        (Types & other.Types) != 0 || (Keywords & other.Keywords) != 0 ||
        (Keywords != 0 && other.Contains(TokenType.Identifier)) || (other.Keywords != 0 && Contains(TokenType.Identifier));

    public IEnumerable<TokenType> TokenTypes => ...;      // for completion
    public IEnumerable<string> KeywordNames => ...;
}

public sealed class ParseContext(ImmutableArray<SyntaxToken> tokens)
{
    private readonly List<SyntaxToken> skipped = [];
    private int position;

    public ImmutableArray<IDiagnostic>.Builder Diagnostics { get; } = ImmutableArray.CreateBuilder<IDiagnostic>();
    public int PreviousEnd { get; private set; }             // where a missing piece goes: right after the last real token
    public bool HasSkipped => skipped.Count > 0;

    public SyntaxToken Peek(int offset = 0) => tokens[Math.Clamp(position + offset, 0, tokens.Length - 1)];

    public SyntaxToken Read()
    {
        var token = tokens[position++];
        PreviousEnd = token.Span.End;
        if (skipped.Count == 0) return token;

        // Skipped tokens become trivia on the next real token.
        var withSkipped = token.WithLeadingTrivia([new SkippedTokensSyntaxTrivia([.. skipped]), .. token.LeadingTrivia]);
        skipped.Clear();
        return withSkipped;
    }

    public void Skip()
    {
        if (Peek().Type != TokenType.EndOfFile) skipped.Add(tokens[position++]);
    }

    public bool IsRecoveryPoint(TokenSet recovery) =>
        Peek().Type == TokenType.EndOfFile || recovery.Contains(Peek()) || (recovery.StatementStarts && IsAtStatementStart());

    // Derived by Grammar.Analyze from the statement list (section 5.6): each statement rule's keyword,
    // and the tokens its second field can start with.
    private readonly FrozenDictionary<string, TokenSet> statementStarts;

    // A statement keyword at the start of a line, followed by what that statement expects next, starts a new statement.
    public bool IsAtStatementStart(int offset = 0) =>
        Peek(offset) is { Type: TokenType.Identifier } token &&
        statementStarts.TryGetValue(token.Text, out var next) &&
        (position + offset == 0 || Peek(offset - 1).Type == TokenType.NewLine) &&
        next.Contains(Peek(offset + 1));
}
```

### 5.3 Parsers

```csharp
public abstract class Parser
{
    public TokenSet First { get; internal set; }        // computed by Grammar.Analyze (section 5.7)
    public bool IsNullable { get; internal set; }
    public virtual DiagnosticBuilder.DiagnosticBuilderDelegate? Label => null;
    public virtual ImmutableArray<Type> Produces => [];  // node types this parser can produce; completion uses it
    internal virtual bool CanBeMissing => false;

    // Whether this parser starts at the next token. AllowNewLines overrides it to look past newlines.
    internal virtual bool Matches(ParseContext context) => First.Contains(context.Peek());

    internal abstract IEnumerable<Parser> Children { get; }
    internal abstract (TokenSet First, bool IsNullable) ComputeFirst();
    internal virtual void Analyze() { }
    internal virtual void Validate(List<string> errors) { }
}

public abstract class Parser<T> : Parser
{
    // Never fails and never throws. Precondition: First contains the next token, or IsNullable.
    // Nodes and lists check that before calling, which is where recovery happens.
    internal abstract T Parse(ParseContext context, TokenSet recovery);

    // Only Required and OneOf can be missing.
    internal virtual T CreateMissing(int position) => throw new InvalidOperationException($"{GetType().Name} can't be missing.");

    public Parser<T> Labeled(DiagnosticBuilder.DiagnosticBuilderDelegate label) => new LabeledParser<T>(this, label);
    public Parser<TResult> Map<TResult>(Func<T, TResult> map) => new MapParser<T, TResult>(this, map);
    public Parser<T> When(Func<ParseContext, bool> guard) => new GuardedParser<T>(this, guard);
}
```

The leaf and wrapper parsers are small:

```csharp
sealed class TokenParser(TokenSet first) : Parser<SyntaxToken>
{
    internal override IEnumerable<Parser> Children => [];
    internal override (TokenSet, bool) ComputeFirst() => (first, false);
    internal override SyntaxToken Parse(ParseContext context, TokenSet recovery) => context.Read();
}

sealed class RequiredParser<T>(Parser<T> inner) : Parser<SyntaxSlot<T>> where T : SyntaxNode
{
    public override DiagnosticBuilder.DiagnosticBuilderDelegate? Label => inner.Label;
    public override ImmutableArray<Type> Produces => inner.Produces.IsEmpty ? [typeof(T)] : inner.Produces;
    internal override bool CanBeMissing => true;
    internal override IEnumerable<Parser> Children => [inner];
    internal override (TokenSet, bool) ComputeFirst() => (inner.First, false);
    internal override SyntaxSlot<T> Parse(ParseContext context, TokenSet recovery) => inner.Parse(context, recovery);
    internal override SyntaxSlot<T> CreateMissing(int position) => new MissingSyntax(position);
}

sealed class OptionalParser<T>(Parser<T> inner) : Parser<T?> where T : class
{
    public override ImmutableArray<Type> Produces => inner.Produces;
    internal override IEnumerable<Parser> Children => [inner];
    internal override (TokenSet, bool) ComputeFirst() => (inner.First, true);
    internal override T? Parse(ParseContext context, TokenSet recovery) =>
        inner.Matches(context) ? inner.Parse(context, recovery) : null;
}

sealed class OneOfParser<T1, T2, TResult>(
    Parser<T1> first, Parser<T2> second,
    Func<T1, TResult> from1, Func<T2, TResult> from2,
    Func<int, TResult>? missing) : Parser<TResult>
{
    public override ImmutableArray<Type> Produces => [.. first.Produces, .. second.Produces];
    internal override bool CanBeMissing => missing is not null;
    internal override IEnumerable<Parser> Children => [first, second];
    internal override (TokenSet, bool) ComputeFirst() => (first.First | second.First, false);

    // Alternatives are tried in order. Where FIRST sets overlap, the earlier one must be guarded.
    internal override TResult Parse(ParseContext context, TokenSet recovery) =>
        first.Matches(context) && (first is not GuardedParser<T1> guarded || guarded.Matches(context))
            ? from1(first.Parse(context, recovery))
            : from2(second.Parse(context, recovery));

    internal override TResult CreateMissing(int position) => missing!(position);

    internal override void Validate(List<string> errors)
    {
        if (first.First.Overlaps(second.First) && first is not GuardedParser<T1>)
        {
            errors.Add($"OneOf alternatives overlap ({first.First} / {second.First}); guard the first with When(...).");
        }
    }
}
```

`RequiredParser` is internal: `Field` wraps a parser in it when the property is a `SyntaxSlot<T>` (section 5.5). `LabeledParser`, `MapParser`, `GuardedParser` and `LazyParser` forward everything to their inner parser and override one member each (`Label`, the result, `Matches`, and resolving the target on first use).

The entry points:

```csharp
public static partial class Grammar
{
    public static Parser<SyntaxToken> Token(TokenType type) => new TokenParser(TokenSet.Of(type));
    public static Parser<SyntaxToken> Keyword(string text) => new TokenParser(TokenSet.OfKeyword(text));
    public static Parser<T?> Optional<T>(Parser<T> parser) where T : class => new OptionalParser<T>(parser);
    public static Parser<T> Lazy<T>(Func<Parser<T>> factory) => new LazyParser<T>(factory);

    public static Parser<SyntaxSlot<T1, T2>> OneOf<T1, T2>(Parser<T1> first, Parser<T2> second)
        where T1 : SyntaxNode where T2 : SyntaxNode =>
        new OneOfParser<T1, T2, SyntaxSlot<T1, T2>>(first, second, v => v, v => v, position => new MissingSyntax(position));

    public static Parser<TBase> OneOf<TBase, T1, T2>(Parser<T1> first, Parser<T2> second) where T1 : TBase where T2 : TBase =>
        new OneOfParser<T1, T2, TBase>(first, second, v => v, v => v, missing: null);
    // Plus overloads for three or more alternatives (statements and primary expressions need about a dozen).
}
```

### 5.4 Lists

```csharp
sealed class SeparatedByParser<T>(Parser<T> item, Parser<SyntaxToken> separator, TokenSet itemRecovery)
    : Parser<SeparatedSyntaxList<T>> where T : SyntaxNode
{
    internal override IEnumerable<Parser> Children => [item, separator];

    // A list never starts with a separator: the newline after `{` is layout on the first item.
    internal override (TokenSet, bool) ComputeFirst() => (item.First, true);

    internal override SeparatedSyntaxList<T> Parse(ParseContext context, TokenSet recovery)
    {
        var items = ImmutableArray.CreateBuilder<T>();
        var separators = ImmutableArray.CreateBuilder<SyntaxSlot<SyntaxToken>>();
        var itemRecoverySet = recovery | separator.First | itemRecovery;

        if (!item.Matches(context))
        {
            return new([], []);   // empty list; the caller decides whether that's an error
        }
        items.Add(item.Parse(context, itemRecoverySet));

        while (true)
        {
            if (recovery.StatementStarts && context.IsAtStatementStart())
            {
                break;   // an unclosed bracket ends where the next statement starts
            }

            if (separator.Matches(context))
            {
                // Consume a separator only when an item follows it. Otherwise leave it for the enclosing
                // construct: the newline before `}` is layout on `}`, and a newline before a statement start
                // separates statements.
                if (!item.First.Contains(context.Peek(1)) || (recovery.StatementStarts && context.IsAtStatementStart(offset: 1)))
                {
                    break;
                }
                separators.Add(separator.Parse(context, recovery));
                items.Add(item.Parse(context, itemRecoverySet));
            }
            else if (item.Matches(context))
            {
                // Two items with nothing between them: insert a missing separator and keep going.
                context.Diagnostics.Add(ExpectedDiagnostic(separator, context.Peek().Span));
                separators.Add(new MissingSyntax(context.PreviousEnd));
                items.Add(item.Parse(context, itemRecoverySet));
            }
            else if (context.IsRecoveryPoint(recovery))
            {
                break;   // the enclosing node's closing bracket, or end of file
            }
            else
            {
                // Junk, or an extra separator (`a,,b`): skipped, so items and separators stay aligned.
                context.Diagnostics.Add(UnexpectedDiagnostic(context.Peek()));
                context.Skip();
            }
        }
        return new(items.ToImmutable(), separators.ToImmutable());
    }
}

public static class ParserExtensions
{
    extension<T>(Parser<T> item) where T : SyntaxNode
    {
        public Parser<SeparatedSyntaxList<T>> SeparatedBy(Parser<SyntaxToken> separator, TokenSet itemRecovery = default) =>
            new SeparatedByParser<T>(item, separator, itemRecovery);
    }
}
```

Two combinators mark where line breaks are layout. `p.AllowNewLines()` makes newlines anywhere inside `p` layout; `p.AllowNewLinesBefore()` only those before `p` starts. Inside the scope, `Peek` and `Read` look past `NewLine` tokens; newlines are consumed only together with the next token read inside the scope, and become that token's leading trivia (`SyntaxTriviaType.NewLine`). If the scope ends without reading a token, nothing was consumed, so the grammar sees the newline as usual and nothing has to be rewound.

```bicep
var x = concat(
  'a',
  'b'
)

var y = cond
  ? 'a'
  : 'b'
```

```csharp
static readonly SyntaxRule<FunctionCallSyntax> FunctionCall = Rule<FunctionCallSyntax>()
    .Field(x => x.Name, Identifier)
    .Field(x => x.OpenParen, Token(TokenType.LeftParen))
    .Field(x => x.Arguments, Expression.SeparatedBy(Token(TokenType.Comma)).AllowNewLines())
    .Field(x => x.CloseParen, Token(TokenType.RightParen).AllowNewLinesBefore())
    .Build((name, open, arguments, close) => new(name, open, arguments, close));

// In the ternary rule:
    .Field(x => x.Question, Token(TokenType.Question).AllowNewLinesBefore())
    .Field(x => x.Colon, Token(TokenType.Colon).AllowNewLinesBefore())

// Objects: newlines separate members, but the ones after `{` and before `}` are layout.
static readonly SyntaxRule<ObjectSyntax> Object = Rule<ObjectSyntax>()
    .Field(x => x.OpenBrace, Token(TokenType.LeftBrace))
    .Field(x => x.Properties, ObjectMember.AllowNewLinesBefore().SeparatedBy(NewLineOrComma))
    .Field(x => x.CloseBrace, Token(TokenType.RightBrace).AllowNewLinesBefore())
    .Build((open, properties, close) => new(open, properties, close));
```

The newlines in `concat(` ⏎ `'a',` ⏎ `'b'` ⏎ `)` become trivia on `'a'`, `'b'` and `)`; the node holds only its name, brackets and the separated arguments. The ternary's newlines become trivia on `?` and `:`, replacing `newlinesBeforeQuestion` and `newlinesBeforeColon`. Recovery stays newline-bounded:

| Input | What happens |
|---|---|
| `var x = cond` ⏎ `var y = 1` | The ternary looks past the newline for `?`, sees `var`, and doesn't match. The newline was never consumed, so it separates the statements |
| `f(a` ⏎ `var y = 1` | The arguments scope looks past the newline, sees a statement start and stops; `)` is missing after `a`. The newline still separates the statements |
| `f(a` ⏎ `b)` | `b` can start an argument: the newline becomes trivia on `b`, and the separator is missing ("expected comma", as today) |

So that look-ahead decisions respect the scope, `Optional`, `OneOf` and `ParseField` ask `parser.Matches(context)` instead of `parser.First.Contains(context.Peek())`. The default is exactly that check; `AllowNewLinesParser` overrides it to look past newlines. In the object rule, `AllowNewLinesBefore()` on the item lets every item look past newlines, but a separator newline is consumed by the list before the next item is parsed, so in practice only the newline after `{` becomes layout. The list leaves the newline before `}` unconsumed (no item follows it), and `}` takes it as layout.

The program's statement list passes `itemRecovery: TokenSet.StatementStart`. Everything parsed inside a statement then stops at the next line's declaration keyword, which is what ends an unclosed `{` early.

The prototype in section 5.8 didn't yet insert missing separators or hold back separators with no item after them; the loop above does. Holding them back is what keeps `resource a 't' = {` ⏎ `x: y` ⏎ `resource b ...` from swallowing the newline that separates the two statements.

### 5.5 Nodes and fields

A `SyntaxField` pairs a parser with the node property it fills; it isn't a parser itself. The property expression is read once, when the grammar is built, for the name and a compiled getter; it never runs during parsing.

```csharp
public abstract class SyntaxField
{
    public required string Name { get; init; }
    public abstract Parser Parser { get; }
    public TokenSet Follow { get; internal set; }       // FIRST of the following fields, up to and including the first required one
    public bool IsOptional => Parser.IsNullable;
    public abstract IEnumerable<SyntaxNode> GetChildren(SyntaxNode node);
}

public sealed class SyntaxField<TNode, T> : SyntaxField where TNode : SyntaxNode
{
    public required Parser<T> TypedParser { get; init; }
    public required Func<TNode, T> GetValue { get; init; }
    public override Parser Parser => TypedParser;

    public override IEnumerable<SyntaxNode> GetChildren(SyntaxNode node) => GetValue((TNode)node) switch
    {
        null => [],
        SyntaxNode child => [child],
        ISyntaxSlot slot => [slot.Node],
        ISeparatedSyntaxList list => list.ItemsAndSeparators,
        var other => throw new InvalidOperationException($"Unsupported field value {other.GetType()}."),
    };
}

// Fields are added through SyntaxRuleBuilder (below); see there for the two Field overloads.
```

`SyntaxRule<TNode>` holds the fields and the recovery loop that every node shares:

```csharp
public interface ISyntaxRule
{
    Type NodeType { get; }
    ImmutableArray<SyntaxField> Fields { get; }
}

public abstract class SyntaxRule<TNode>(ImmutableArray<SyntaxField> fields) : Parser<TNode>, ISyntaxRule where TNode : SyntaxNode
{
    public Type NodeType => typeof(TNode);
    public ImmutableArray<SyntaxField> Fields { get; } = fields;
    public override ImmutableArray<Type> Produces => [typeof(TNode)];
    internal override IEnumerable<Parser> Children => Fields.Select(f => f.Parser);

    internal override (TokenSet, bool) ComputeFirst()
    {
        var first = default(TokenSet);
        foreach (var field in Fields)
        {
            first |= field.Parser.First;
            if (!field.Parser.IsNullable) return (first, false);
        }
        return (first, true);
    }

    internal override void Analyze()
    {
        for (var i = 0; i < Fields.Length; i++)
        {
            var follow = default(TokenSet);
            for (var j = i + 1; j < Fields.Length; j++)
            {
                follow |= Fields[j].Parser.First;
                if (!Fields[j].Parser.IsNullable) break;
            }
            Fields[i].Follow = follow;
        }
    }

    internal override void Validate(List<string> errors)
    {
        // The first field is how the node was recognized. Every later field must be able to be absent or missing.
        foreach (var field in Fields.Skip(1).Where(f => !f.Parser.IsNullable && !f.Parser.CanBeMissing))
        {
            errors.Add($"{typeof(TNode).Name}.{field.Name} must be a SyntaxSlot, Optional(...) or a list.");
        }
        foreach (var field in Fields.Where(f => f.Parser.IsNullable && f.Parser.First.Overlaps(f.Follow)))
        {
            errors.Add($"{typeof(TNode).Name}.{field.Name} is optional but overlaps with what follows it ({field.Follow}).");
        }
    }

    protected T ParseField<T>(ParseContext context, int index, Parser<T> parser, TokenSet recovery)
    {
        var fieldRecovery = Fields[index].Follow | recovery;
        while (true)
        {
            // 1. The field starts here.
            if (parser.Matches(context))
            {
                ReportSkipped(context, parser);
                return parser.Parse(context, fieldRecovery);
            }

            // 2. The field is optional or a list: absent is fine.
            if (parser.IsNullable)
            {
                return parser.Parse(context, fieldRecovery);
            }

            // 3. Single-token deletion: one unexpected token, followed by what this field wants
            //    (`resource foo 'type' xyz = {}`). Never skips a hard recovery point.
            if (parser.First.Contains(context.Peek(1)) && !context.IsRecoveryPoint(recovery))
            {
                context.Skip();
                continue;
            }

            // 4. A later field, the enclosing node or the statement takes over: this field is missing.
            if (context.IsRecoveryPoint(fieldRecovery))
            {
                if (!ReportSkipped(context, parser))
                {
                    context.Diagnostics.Add(ExpectedDiagnostic(parser, context.Peek().Span));
                }
                return parser.CreateMissing(context.PreviousEnd);
            }

            // 5. Nobody wants this token: skip it.
            context.Skip();
        }
    }

    private static bool ReportSkipped(ParseContext context, Parser parser) { ... }   // one diagnostic over the skipped run
}
```

Each arity gets a small sealed class that keeps field values in typed locals, so slots (structs) are never boxed:

```csharp
sealed class SyntaxRule<TNode, T1, T2, T3>(
    SyntaxField<TNode, T1> f1, SyntaxField<TNode, T2> f2, SyntaxField<TNode, T3> f3,
    Func<T1, T2, T3, TNode> build) : SyntaxRule<TNode>([f1, f2, f3]) where TNode : SyntaxNode
{
    internal override TNode Parse(ParseContext context, TokenSet recovery)
    {
        var v1 = ParseField(context, 0, f1.TypedParser, recovery);
        var v2 = ParseField(context, 1, f2.TypedParser, recovery);
        var v3 = ParseField(context, 2, f3.TypedParser, recovery);
        return build(v1, v2, v3);
    }
}
```

Rules are written with a builder that names the node type once. C# infers type arguments for each call separately, so a standalone `Field(x => x.Keyword, ...)` couldn't infer `x`; the builder carries `TNode`, and each `.Field` returns a builder that has collected the field types so far, so `Build` takes a fully typed delegate:

```csharp
public static SyntaxRuleBuilder<TNode> Rule<TNode>() where TNode : SyntaxNode => new();

public sealed class SyntaxRuleBuilder<TNode, T1, T2> where TNode : SyntaxNode
{
    internal SyntaxField<TNode, T1> F1 { get; init; }
    internal SyntaxField<TNode, T2> F2 { get; init; }

    // Plain fields, lists, Optional(...) and OneOf(...) (which already produces a SyntaxSlot).
    public SyntaxRuleBuilder<TNode, T1, T2, T3> Field<T3>(Expression<Func<TNode, T3>> property, Parser<T3> parser) =>
        new() { F1 = F1, F2 = F2, F3 = SyntaxField.Create(property, parser) };

    // The property is SyntaxSlot<T3> but the parser produces T3: the field is required, so wrap it.
    public SyntaxRuleBuilder<TNode, T1, T2, SyntaxSlot<T3>> Field<T3>(Expression<Func<TNode, SyntaxSlot<T3>>> property, Parser<T3> parser) where T3 : SyntaxNode =>
        new() { F1 = F1, F2 = F2, F3 = SyntaxField.Create(property, new RequiredParser<T3>(parser)) };

    public SyntaxRule<TNode> Build(Func<T1, T2, TNode> build) => new SyntaxRule<TNode, T1, T2>(F1, F2, build);
}
```

- **Required is inferred from the property type.** A `SyntaxSlot<T>` property with a `Parser<T>` picks the second overload. The first can't apply, because it would need the parser to produce `SyntaxSlot<T>` itself.
- **Optional stays explicit,** matching grammar notation (everything is required unless marked `?`). `SyntaxToken?` and `SyntaxToken` are the same runtime type, so it couldn't be inferred anyway. Analysis reads the property's nullability with `NullabilityInfoContext` and reports `Optional(...)` on a non-nullable property, or a nullable property without it.
- The `SyntaxRuleBuilder` and `SyntaxRule` classes for 1 to about 10 fields are generated (a T4 template or a small source generator); they differ only in arity.

### 5.6 Error recovery

Every decision is in two loops: `ParseField` for a node's fields, and `SeparatedByParser` for lists. For field `i`, in order:

1. **The next token can start the field:** parse it. Any tokens skipped on the way get one diagnostic.
2. **The field is optional or a list:** parse it; absent is fine.
3. **Single-token deletion:** if the token after the next one can start the field, skip one token. This is ANTLR's rule; it makes `resource foo 'type' xyz = {}` skip `xyz` instead of treating it as the value and reporting `=` missing.
4. **The next token is a recovery point** (it can start a later field, it's in the caller's recovery set, it's end of file, or it's a statement start when that rule is on): the field is missing. Report "expected ..." from its label, and put a zero-width `MissingSyntax` right after the last real token.
5. **Otherwise:** skip the token into the buffer, where it becomes `SkippedTokensSyntaxTrivia` on the next token read.

**Labels.** Tokens and keywords get their diagnostic automatically: punctuation gets today's `ExpectedCharacter` (BCP018) from `SyntaxFacts.GetText`, and keywords get `ExpectedKeyword` (BCP012). In today's parser that's 42 of the 97 labeled call sites plus 27 unlabeled `ExpectKeyword` calls, with the same codes and text. `.Labeled(...)` is only needed where the message depends on context: declaration names (`ExpectedResourceIdentifier`, `ExpectedVariableIdentifier`, about 15 kinds), strings with help text (`ExpectedResourceTypeString`, `ExpectedModulePathString`), and alternatives that have their own code today (`ExpectedWithOrAsKeywordOrNewLine`, `ExpectedNewLineOrCommaSeparator`). Analysis reports any required field with neither a label nor an automatic one, so nothing falls back to a vague message unnoticed.

The recovery set passed down is the field's FOLLOW set plus the caller's, so a deeply nested parser knows every point where an enclosing construct can take over. Three Bicep-specific inputs make it robust:

- **Newlines bound statements.** The program's list separator is `NewLine`, so it's in the recovery set of everything inside a statement. A broken declaration never consumes the next line, and single-token deletion never skips a newline.
- **Statement starts.** A statement keyword at the start of a line, followed by a token that statement's second field accepts, ends anything still open. That's what keeps `var x =` from swallowing the next line's `param y string`, and closes an unclosed `{`. The keywords and what follows them aren't listed by hand: `Analyze` reads them from the statement list's rules, so `.bicep` and `.bicepparam` each get their own set from their own top-level grammar (`param y string` and `var x =` in both, `resource x '...'` only in `.bicep`, `using 'main.bicep'` with a string after the keyword in `.bicepparam`). The real rule also requires the keyword's indentation to be no deeper than the open bracket's line.
- **Missing pieces go right after the last real token.** For `resource foo | =`, the missing type sits at the end of `foo`, so completion finds it from the cursor (section 7.1).

### 5.7 Grammar analysis

`Grammar.Analyze(root)` runs once, from the grammar's static constructor, before any parse; it throws if it finds errors, and a unit test asserts there are none. Parsing only reads the precomputed FIRST sets, nullability and FOLLOW sets; the one thing computed per parse is the recovery set each caller passes down.

```csharp
public static (ImmutableArray<string> Errors, ImmutableDictionary<Type, ISyntaxRule> Rules) Analyze(Parser root)
{
    // Collect every parser reachable from the root.
    var all = new List<Parser>();
    var seen = new HashSet<Parser>(ReferenceEqualityComparer.Instance);
    var stack = new Stack<Parser>([root]);
    while (stack.TryPop(out var parser))
    {
        if (!seen.Add(parser)) continue;
        all.Add(parser);
        foreach (var child in parser.Children) stack.Push(child);
    }

    // FIRST sets and nullability, to a fixed point: Lazy makes the grammar cyclic.
    for (var changed = true; changed;)
    {
        changed = false;
        foreach (var parser in all)
        {
            var (first, nullable) = parser.ComputeFirst();
            if (first != parser.First || nullable != parser.IsNullable)
            {
                (parser.First, parser.IsNullable, changed) = (first, nullable, true);
            }
        }
    }

    foreach (var parser in all) parser.Analyze();          // FOLLOW sets per field

    var errors = new List<string>();
    foreach (var parser in all) parser.Validate(errors);   // OneOf overlaps, optional/follow overlaps, fields that can't be missing

    // A node type can have several rules (ForSyntax has one for resource and module bodies and one for
    // expressions) as long as they share field names and order; the walker only needs those.
    var rules = all.OfType<ISyntaxRule>().GroupBy(r => r.NodeType).ToImmutableDictionary(g => g.Key, g => g.First());
    ValidateSameFields(all.OfType<ISyntaxRule>(), errors);
    // For completion, each field records which rule produces each node type it can hold, so the exact rule
    // for a node is found by following fields down from the root (section 7.1).
    foreach (var field in all.OfType<ISyntaxRule>().SelectMany(r => r.Fields)) field.ComputeRulesByNodeType();
    return ([.. errors], rules);
}

public static ISyntaxRule RuleFor(SyntaxNode node) => rules[node.GetType()];
```

### 5.8 Example and prototype results

```csharp
static readonly Parser<IdentifierSyntax> Identifier =
    Token(TokenType.Identifier).Map(t => new IdentifierSyntax(t)).Labeled(b => b.ExpectedIdentifier());

static readonly SyntaxRule<ResourceDeclarationSyntax> Resource = Rule<ResourceDeclarationSyntax>()
    .Field(x => x.Keyword, Keyword("resource"))
    .Field(x => x.Name, Identifier.Labeled(b => b.ExpectedResourceIdentifier()))
    .Field(x => x.Type, String.Labeled(b => b.ExpectedResourceTypeString()))
    .Field(x => x.ExistingKeyword, Optional(Keyword("existing")))
    .Field(x => x.Assignment, Token(TokenType.Assignment))
    .Field(x => x.Value, OneOf(Object, IfCondition, For))
    .Build((keyword, name, type, existing, assignment, value) => new(keyword, name, type, existing, assignment, value));

static readonly Parser<SeparatedSyntaxList<ExpressionSyntax>> Arguments =
    Expression.SeparatedBy(Token(TokenType.Comma)).AllowNewLines();

static readonly Parser<SeparatedSyntaxList<StatementSyntax>> Statements =
    Statement.SeparatedBy(Token(TokenType.NewLine), itemRecovery: TokenSet.StatementStart);
```

- The `Build` delegate is fully typed: a field with the wrong type doesn't compile, and C# infers every type argument from `Rule<ResourceDeclarationSyntax>()`.
- Decorators are parsed by a wrapper rule that then dispatches on the declaration keyword, so the keyword stays the first field (section 5.9).
- A unit test checks that each node's `Field`s cover all its slot properties, in declaration order.

The prototype used the earlier `Node(Field(...), ..., build)` form with explicit lambda parameter types and an explicit `Required(...)`; the builder form and inferred required fields haven't been compiled yet. It implemented resource and variable declarations, objects and properties, with these results:

| Input | Tree | Diagnostics |
|---|---|---|
| `resource foo 'type' = {⏎a: b⏎}` | complete | none |
| `resource foo 'type' {⏎}` | `Assignment` missing; the object is parsed | expected `=` |
| `resource foo 'type' xyz = {}` | `xyz` skipped into the trivia of `=`; complete otherwise | one, over `xyz` |
| `resource foo existing = {}` | `Type` missing; `existing`, `=` and the object are parsed | expected string |
| `var x =⏎resource y 't' = {}` | `var` with a missing value; the `resource` on the next line is intact | expected identifier |
| `resource a 't' = {⏎x: y⏎resource b 't' = {}` | first object's `}` missing; second resource intact | expected `}` |

Analysis computed `Resource.Type`'s FOLLOW set as `= | 'existing'` and `Resource.Value`'s expectation as `ObjectSyntax, IdentifierSyntax` starting with `{ | identifier`. It rejected a deliberately ambiguous `OneOf(Identifier, Variable)` (both start with an identifier) until the first alternative is guarded. Printing used only `Fields` and `GetChildren`, with no per-node code.

### 5.9 Places that need care

| Construct | Why | Handling |
|---|---|---|
| Lambdas: `(a, b) => ...` vs. `(a + b)` | Unbounded lookahead | Cover grammar in a `Custom` parser: parse a parenthesized list, decide on `=>`, as `ParenthesizedExpressionOrLambda` does today |
| Nested resources vs. property keys: `resource` inside an object | `resource:` is a key; `resource foo '...'` is a declaration | `NestedResource.When(c => c.Peek(1).Type == TokenType.Identifier)` before `Property` in the `OneOf` |
| Decorators before declarations | `@description(...)` comes before the keyword that decides the node type | A `Decorated` rule parses decorators, then dispatches on the keyword; with no keyword it produces today's `MissingDeclarationSyntax` |
| Contextual keywords as names and keys: `{ type: 'x' }`, `foo.type` | Keywords are identifiers | `Keyword` only matches where the grammar asks for one; elsewhere they're identifiers |
| Operators, access chains, the ternary | Precedence and associativity | `Operators(...)`, a Pratt parser (below) |
| Newlines inside expressions | Allowed only in specific places (inside brackets, around lambda arrows) | Explicit `Optional(NewLines)` in those fields; elsewhere a newline ends the expression |
| `.bicepparam` and REPL | Different top-level grammars | Separate top-level rules sharing expression and type rules (replaces `ParamsParser`, `ReplParser`) |

### 5.10 Expressions: Pratt parsing

Expressions use one combinator, a [Pratt parser](https://matklad.github.io/2020/04/13/simple-but-powerful-pratt-parsing.html) ("top-down operator precedence"). Today's `BinaryExpression(flags, precedence)` is precedence climbing, which is Pratt restricted to binary operators; Pratt adds prefix and postfix operators to the same loop, and expresses associativity with a left and right *binding power* per operator (`(10, 11)` is left-associative, `(11, 10)` right-associative).

```csharp
static readonly Parser<ExpressionSyntax> Expression = Operators(Primary)
    .Prefix(TokenType.Exclamation, 80, (op, operand) => new UnaryOperationSyntax(op, operand))
    .Prefix(TokenType.Minus, 80, (op, operand) => new UnaryOperationSyntax(op, operand))
    .Infix(TokenType.DoubleQuestion, 10, 11, Binary)
    .Infix(TokenType.LogicalOr, 20, 21, Binary)
    .Infix(TokenType.LogicalAnd, 30, 31, Binary)
    // ... comparison, additive and multiplicative operators, from today's TokenTypeHelper.GetOperatorPrecedence
    .Ternary(TokenType.Question, TokenType.Colon, 5, 4)         // right-associative; newlines allowed before `?` and `:`
    .Postfix(TokenType.Dot, 100, PropertyAccessTail)            // `.name`, `?.name`
    .Postfix(TokenType.LeftSquare, 100, ArrayAccessTail)        // `[index]`
    .Postfix(TokenType.LeftParen, 100, CallTail)                // `(arguments)`
    .Postfix(TokenType.DoubleColon, 100, ResourceAccessTail)    // `::name`
    .Postfix(TokenType.Exclamation, 100, NonNullAssertion);     // `!`
```

The loop:

```
ParseExpression(minBindingPower):
    left = next token is a prefix operator ? build(op, ParseExpression(its power)) : Primary
    loop:
        op = next token
        if op is postfix and its power >= minBindingPower:  left = tail(left); continue
        if op is infix (lbp, rbp) and lbp >= minBindingPower:
            consume op; right = ParseExpression(rbp); left = build(left, op, right); continue
        break
```

- **FIRST** is the prefix operators plus FIRST(`Primary`), computed by analysis like any other parser.
- **Recovery** treats an operand like a required field: in `a +` ⏎, the newline is a recovery point, so the right operand is `MissingSyntax`. Tails are small rules with their own fields, so `foo.` gets a missing name, as today.
- **Fields.** Pratt builds `BinaryOperationSyntax`, `UnaryOperationSyntax`, `PropertyAccessSyntax` and the others itself, not through a `Rule(...)` sequence, so `Operators` registers a field rule for each node type it builds (`LeftExpression`, `Operator`, `RightExpression`). The walker and completion treat them like any other node: `a + |` is `InSlot` of `BinaryOperationSyntax.RightExpression`, which expects an expression.
- Precedence, associativity, access chains and the ternary all fit in this one combinator. Of the expression constructs, only lambdas need `Custom` (a cover grammar inside `Primary`).

### 5.11 Performance

- The grammar is built once into `static readonly` parsers. Analysis happens at startup, not per parse.
- Parsing walks the token array by index, with one virtual call per parser invocation and one delegate call per node. Field values stay in typed locals, so slots aren't boxed. No exceptions, closures or backtracking on the hot path.
Three choices keep the happy path (valid input) close to a hand-written parser:

- **Keywords are token kinds at parse time.** Before parsing, each token is mapped once into a compact array of kinds, with contextual keywords (`resource`, `existing`, `with`, ...) as kinds of their own. Every FIRST check is then one mask test, with no string comparison.
- **Recovery sets are built only on errors.** Instead of combining sets on every call, each parser passes down a frame (a `ref struct` holding the static FOLLOW set and a pointer to the caller's frame). The chain is walked only when a field doesn't match, so valid input never combines sets.
- **Dispatch uses tables.** Each `OneOf` and each Pratt operator table precomputes an array from token kind to alternative or binding power, so choosing an alternative is one index, not a test per alternative.

What remains is one virtual call per grammar step and one delegate call per node; expected within roughly 10–30% of today's parser on valid input, and faster on invalid input because recovery doesn't throw. Parsing is a small share of a compile either way.

Not chosen: compiling the grammar to C# (a generated recursive-descent parser). It would be faster still, but it turns the combinators into the input of a parser generator, with a second copy of the parsing logic to keep in sync; the point of combinators is that the grammar runs directly.

- The language server reparses on every keystroke, so a benchmark is a gate (section 9, phase 3): on the samples, parse time and allocations must not regress against today's parser.

---

## 6. Visitors and rewriting

Fields make the common cases generic:

- **`SyntaxWalker`** enumerates any node's children through `Grammar.RuleFor(node).Fields` and `SyntaxField.GetChildren`, including lists and tokens. `CstVisitor`/`AstVisitor` keep their typed `VisitXxxSyntax` methods for consumers that want them, but their default traversal comes from fields, so new node types need no visitor plumbing.
- **`SyntaxRewriter`** rebuilds a node by rewriting each field and calling the node's `build` delegate if anything changed. A field rewritten to the wrong type throws at runtime, as `AssertSyntaxType` does today. Typed overrides stay available.
- **`SyntaxFactory`** (about 330 references, mostly the decompiler and code fixes) keeps its signatures. It builds nodes directly and needs no parser.

This removes most of the hand-written traversal in `CstVisitor` and most of `SyntaxRewriteVisitor`. The node classes themselves stay hand-written; a source generator for them is out of scope.

---

## 7. Completion

### 7.1 What the cursor is in

```csharp
public abstract record SlotPosition(SyntaxNode Parent, SyntaxField Field);

// The cursor is inside a field: filled, partly typed or missing.
public sealed record InSlot(SyntaxNode Parent, SyntaxField Field, SyntaxNode Value) : SlotPosition(Parent, Field);

// The cursor is in whitespace or skipped tokens after a filled field.
public sealed record AfterSlot(SyntaxNode Parent, SyntaxField Field, ImmutableArray<SyntaxField> Next) : SlotPosition(Parent, Field);
```

`SlotFinder.Find(tree, offset)`:

1. Take the token at or left of the cursor.
2. Walk up through `SyntaxHierarchy`. Each ancestor's rule is found by following fields down from the root: the program rule's field that holds the next ancestor says which rule produced it (`SyntaxField.RuleFor(nodeType)`), and so on. For each ancestor, its rule's `Fields` give the field containing the cursor. The first match gives `InSlot`, whether the field holds a full node, a partly typed one or a placeholder.
3. If the cursor is in whitespace or in `SkippedTokensSyntaxTrivia`, find the last field that ends before the cursor. If the next field is missing, the cursor is `InSlot` of that missing field (`resource foo fo|o =`). Otherwise it's `AfterSlot`, with `Next` = the following fields up to and including the first non-optional one.

Because the field comes from the grammar, a filled slot knows its expectation as well as a missing one does. `var x = fo|` is `InSlot` of `VariableDeclarationSyntax.Value`, which expects an expression.

### 7.2 The switch

```csharp
IEnumerable<CompletionItem> items = SlotFinder.Find(tree, offset) switch
{
    // 1. Fields whose items depend on the parent, not only on the expected type
    InSlot { Parent: ResourceDeclarationSyntax, Field.Name: nameof(ResourceDeclarationSyntax.Type) } => ResourceTypes(),
    InSlot { Parent: ModuleDeclarationSyntax, Field.Name: nameof(ModuleDeclarationSyntax.Path) } => ModulePaths(),
    InSlot { Parent: ObjectPropertySyntax p, Field.Name: nameof(ObjectPropertySyntax.Key) } => PropertyNames(model, p),
    InSlot { Parent: PropertyAccessSyntax a, Field.Name: nameof(PropertyAccessSyntax.PropertyName) } => Members(model, a.BaseExpression),
    InSlot { Parent: ResourceAccessSyntax a, Field.Name: nameof(ResourceAccessSyntax.ResourceName) } => NestedResources(model, a),

    // 2. Everything else, from what the field expects
    InSlot { Field: var f } => ItemsFor(f.Parser),

    // 3. After a field: whatever can start the next fields (derived, not hand-written)
    AfterSlot { Next: var next } => next.SelectMany(f => ItemsFor(f.Parser)),   // resource foo 'type' | -> existing, =

    _ => [],
};

// What a field expects comes straight from its parser: the node types it produces and its FIRST set.
IEnumerable<CompletionItem> ItemsFor(Parser expected) =>
[
    .. expected.First.KeywordNames.Select(Keyword),                   // existing, with, as, if, for, ...
    .. expected.Produces.IsEmpty                                      // a token field: offer the token itself (=, :, ...)
        ? expected.First.TokenTypes.Select(t => Token(SyntaxFacts.GetText(t)))
        : [],
    .. expected.Produces.SelectMany(t => t switch
    {
        _ when t == typeof(ExpressionSyntax) => Expressions(model, offset),
        _ when t == typeof(TypeSyntax) => Types(model, offset),
        _ when t == typeof(ObjectSyntax) => ObjectSnippets(),
        _ when t == typeof(IfConditionSyntax) => [IfSnippet()],
        _ when t == typeof(ForSyntax) => ForSnippets(),
        _ => [],
    }),
];
```

- **Parent-specific arms come first.** A resource type, a module path and an import path are all `StringSyntax` slots but need different items.
- **The follower cases have no arms.** `resource foo 'type' |` offers `existing` and `=` because the next fields' FIRST sets say so. The same mechanism covers `extension foo |` (`with`, `as`), `var x |`, `output x string |` and the rest.
- **Expected types match exactly.** A `StringSyntax` slot doesn't get everything an `ExpressionSyntax` slot gets, so resource type positions don't offer `concat(...)`.
- **Multi-type slots get every alternative.** `resource foo 'type' = |` offers `{}`, the required-properties body, `if` and `for` with no arm of its own.

### 7.3 Context-dependent fields

`ForSyntax.Body` depends on where the `for` is: under a resource or module it must be an object or an `if`; under a variable it can be any expression. Today's parser already distinguishes them (`ForExpression(..., isResourceOrModuleContext)`), so the grammar has two rules for `ForSyntax`: `ResourceFor`, used in resource and module values, and `For`, used in expressions. Both fill the same fields; `Body`'s property type covers both, and each rule's field parser accepts only what's valid in its context.

Because completion finds a node's rule by following fields from the root (section 7.1), `[for x in y: |]` under a resource gets `ResourceFor.Body`'s expectations (`{}` and `if`) with no special case in the switch.

### 7.4 What stays hand-written

| Source of text | Examples |
|---|---|
| Token kinds and keywords | Generated from `SyntaxFacts.GetText(TokenType)` and the grammar's keyword sets |
| Semantic data | Symbols, functions, property names, resource types, module paths: today's providers, selected by the switch |
| Snippets | `{}`, `if (...) { }`, `[for ...]`, required properties, `SnippetTemplates/` |

---

## 8. Decisions

1. **The grammar is the single source of node structure.** Parser, recovery, traversal, rebuilding and completion context all come from it. This is the reason for the redesign; without it, completion can't be generic.
2. **Hand-rolled combinators, analyzed ahead of time.** Fixed field lists instead of monadic chains, so FIRST/FOLLOW sets and fields can be computed. Existing libraries don't support recovery that never fails.
3. **One root type; typed child lists.** `SyntaxBase` is renamed `SyntaxNode`, `Token` is renamed `SyntaxToken` (matching `SyntaxTrivia` and Roslyn), and tokens stay `SyntaxNode`s. No `SyntaxElement` or `SyntaxNodeOrToken` layer: typed slots and lists already keep tokens out of places that expect non-terminals. Mixed lists become `SeparatedSyntaxList<T>`.
4. **Missing and skipped are separate.** One zero-width `MissingSyntax`, produced by the parser, for missing tokens and nodes alike; what was expected comes from the field's shape. Skipped tokens are trivia on the next token. No `MissingToken`: tokens are always real lexer output.
5. **Diagnostics live in `ParseResult`, not in the tree.** Works for partial parses and keeps rewritten trees diagnostic-free.
6. **Token text and trivia storage don't change.** Storing whitespace as strings or pointing tokens into the source text is deferred until the parse benchmark shows it matters (section 4.4).
7. **Newlines stay meaningful, in two roles.** Separator newlines are tokens; layout newlines, only where the grammar allows them, are trivia (section 4.1). Separated lists strictly alternate, with `MissingSyntax` for a missing separator.
8. **Grammar API style.** Rules use a builder that names the node type once; required fields are inferred from `SyntaxSlot<T>` properties and optional ones are marked with `Optional(...)`; tokens and keywords get their diagnostics automatically.
9. **Newlines bound recovery.** They separate statements, object members and array items, and bound recovery. Section 5.6's statement-start rule depends on them.
10. **C# 15 unions for multi-type slots.** Node classes don't need marker interfaces or shared bases to fit into slots.
11. **Grammar analysis runs at startup.** Generating it at compile time would need either a declarative grammar file (losing the typed builder) or a post-build step that runs the compiled grammar and compiles its output back in. The analysis is bit operations over a few hundred parsers; PR 3 measures it on the full grammar. If it's noticeable in language server startup, the fallback is generated tables checked in as a baseline: a test runs `Analyze` and writes FIRST sets, nullability and FOLLOW sets to `Grammar.Tables.g.cs` (updated with the usual `SetBaseLine=true` run), and the grammar loads them at startup, matching entries to parsers by traversal order. The file stores a hash of the grammar's shape; on a mismatch, debug builds assert and release builds run the analysis instead. Validation then runs only in the test.
12. **Rules are found by path, so a node type can have several rules** with the same fields. `ForSyntax` has one for resource and module bodies and one for expressions, matching today's parser.
13. **Statement starts come from the grammar,** per file kind, so `.bicepparam` needs no separate rule or parser.
14. **Skipped text is printed verbatim by the formatter,** as today, and migrates one construct at a time with the parser.
15. **One completion switch.** Parent-specific arms by field name, everything else from expectations.

---

## 9. Implementation plan

The redesign is large, but almost none of it needs a big-bang change. Each PR does one of three things:

- **Adds** code nothing uses yet.
- **Switches** one area to the new code, with the old path still available.
- **Deletes** something nothing uses anymore.

Four techniques make that possible:

1. **A bridge between the two parsers.** Combinator rules can call `BaseParser` methods (`Custom(...)`), and `BaseParser` can call combinator rules. The parser moves over one construct at a time.
2. **New rules produce today's node types first.** The tree model changes later, node by node, after the parser has moved.
3. **Transitional shims.** `MissingSyntax` starts as a subclass of `SkippedTriviaSyntax`, so the ~80 existing `is SkippedTriviaSyntax` checks keep working. List nodes keep a computed `Children` while consumers move to typed lists.
4. **Differential tests.** Before an old path is deleted, a test runs old and new side by side over every sample (and, in phase 3, generated edits) and requires identical output for valid input.

Every PR states which baselines it changes. Only phase 3 changes user-visible behavior, and each PR there limits it to the recovery of one construct.

### Phase 0: measurement (tests and tools only)

| PR | Change | Baselines |
|---|---|---|
| 1 | Parse benchmark over the samples (time, allocations), plus a script that traces a keystroke in the language server. Decides whether section 4.4's deferred options are worth doing | none |
| 2 | Recovery damage harness: apply realistic edits to sample files (truncate a line, delete a closing bracket, remove a token, insert junk) and count declarations *other than the edited one* whose syntax or diagnostics change. Records today's number | none |

### Phase 1: combinator core (added, unused)

| PR | Change | Baselines |
|---|---|---|
| 3 | `TokenSet`, `ParseContext` (over today's `TokenReader`), `Parser<T>`, the combinators, `SyntaxRuleBuilder` and the arity classes (generated), `SeparatedBy`, `Grammar.Analyze`. Unit tests on a toy grammar | none |
| 4 | The bridge: `Custom(...)` runs a `BaseParser` method from a rule (with a declared FIRST set), and `BaseParser` runs a rule, turning its terminating tokens into a recovery set. Tests with toy rules | none |

### Phase 2: additive tree pieces (today's tree, no behavior change)

| PR | Change | Baselines |
|---|---|---|
| 5 | `SkippedTokensSyntaxTrivia` (`SyntaxTriviaType.SkippedTokens`): `SyntaxStringifier`, semantic tokens and completion's trivia lookups handle it. Both formatters print it verbatim, reusing the code that prints `SkippedTriviaSyntax` today (`LayoutSkippedTriviaSyntax` in `PrettyPrintV2`, `VisitSkippedTriviaSyntax` in `DocumentBuildVisitor`), so broken text is left as the user wrote it. Nothing produces it yet | none |
| 6 | A parse diagnostics list next to the tree. `BicepSourceFile` reports it alongside `ParseDiagnosticsVisitor`'s output; today's parser leaves it empty | none |
| 7 | `MissingSyntax : SkippedTriviaSyntax`, a zero-width transitional subclass with no tokens. Existing checks treat it as skipped syntax. Nothing produces it yet | none |

### Phase 3: move the parser, one construct at a time (today's node types)

Each PR writes the grammar rules for one group of constructs. The rules build today's node types: missing pieces become `MissingSyntax`, which is still a `SkippedTriviaSyntax`, and skipped tokens become `SkippedTokensSyntaxTrivia` with diagnostics in the list from PR 6. Newlines are still produced as tokens, as today (`NewLine` fields parsed explicitly); they move to trivia in phase 4. `BaseParser` calls the new rule through the bridge, and its old method is deleted in the same PR, after a differential test over all samples and generated edits shows identical trees, tokens and diagnostics on valid input.

The only expected baseline diffs are `Invalid*` datasets that exercise the migrated construct, including their `.formatted` files: skipped text moves from a node in the slot to trivia on the next token, and is still printed verbatim, so the formatter migrates one construct at a time with the parser. Each PR includes the damage-harness numbers before and after.

Absent optional clauses are a special case. Today some are represented by an empty `SkippedTriviaSyntax` (`SkipEmpty()`), for example `extension`'s `with` and `as` clauses and `using`'s `with` clause, and consumers test for it (`EmitLimitationCalculator` checks `syntax.WithClause is SkippedTriviaSyntax`). In phase 3 the rules keep producing that for absent clauses, so behavior doesn't change; phase 4's typed slots turn them into `null` (`Optional`).

| PR | Constructs |
|---|---|
| 8 | `metadata`, `targetScope`, `using`, `extends`, `import`, `extension` |
| 9 | `var`, `param`, `output`, `type`, `func` |
| 10 | `resource`, `module`, `test`, `assert`, and the decorators wrapper (section 5.9) |
| 11 | The program's statement list (`SeparatedBy` with statement starts), replacing the loop in `Parser.Program` |
| 12 | Objects and arrays (members, separators, nested resources with `When`) |
| 13 | Expressions: primaries, the Pratt parser (`Operators`) with access chains, calls and ternaries, and lambdas (cover grammar in `Custom`) |
| 14 | Type expressions |
| 15 | `.bicepparam` and REPL top levels. Delete the rest of `BaseParser`'s hand-written methods, `WithRecovery` and `ExpectedTokenException`. Benchmark gate against PR 1 |

### Phase 4: move the tree to the new model, node by node

| PR | Change | Baselines |
|---|---|---|
| 16 | Rename `SyntaxBase` to `SyntaxNode` and `Token` to `SyntaxToken`. A mechanical rename with no behavior change; schedule it when few syntax PRs are open | none |
| 17+ | **Typed slots**, one node group per PR (declarations, then expressions, then types). Add the hand-written `SyntaxSlot<...>` struct in the first one. Each PR changes that group's slot properties to `SyntaxSlot<...>` and updates only that group's consumers | none |
| next | **Separated lists**, one list node per pair of PRs: add the typed list (`ObjectSyntax.Properties` as `SeparatedSyntaxList`) while `Children` stays as a computed property; move consumers; then remove `Children` | none |
| next | **Layout newlines to trivia**, one node per PR (ternary, `for`, lambda, object and array edges, function arguments): switch the rule to `AllowNewLines`/`AllowNewLinesBefore`, make the old newline fields computed from trivia, move the formatter, then remove the fields | `.syntax` (newline tokens become trivia); `.formatted` must not change |
| next | **Walker and rewriter from `SyntaxField`**: add `SyntaxWalker`; a differential test checks that its child order matches `CstVisitor` on every baseline; switch `CstVisitor`'s default traversal. Then `SyntaxRewriteVisitor`, one node group per PR, with the same test | none |
| last | **Retire `SkippedTriviaSyntax`**: move the remaining `is SkippedTriviaSyntax` checks to `MissingSyntax` (see below), cut the inheritance, remove `IdentifierSyntax.IsValid` and `ParseDiagnosticsVisitor`, and introduce `ParseResult` | `.syntax` |

What depends on `SkippedTriviaSyntax` today, outside the parser and syntax folders (82 references):

| Consumer | Use | After the change |
|---|---|---|
| `BicepCompletionContext`, `BicepCompletionProvider` (62) | Tree-shape patterns for partly typed and missing slots | Replaced by phase 5 |
| `EmitLimitationCalculator`, `ModuleExtensionConfigsLimitations` (7) | Skip values that are bad syntax; detect an absent `with` clause | `MissingSyntax` for bad values; `null` for absent clauses |
| `DeclaredTypeManager`, `TypeAssignmentVisitor` | Type skipped syntax as `any` / an error | Same, for `MissingSyntax` |
| `CodeFixHelper` | Keep inserted text after skipped junk at the insertion point | Skipped junk is trivia on the next token; check the token's leading trivia instead |
| `ReplEnvironment` | Input is incomplete if the last node is skipped | Incomplete if the last statement has a `MissingSyntax` or the end-of-file token has skipped trivia |
| `SemanticTokenVisitor` | Keyword highlighting when the parser skipped a keyword | Keywords are never skipped into a slot; drop the special case |
| Both formatters | Print skipped text verbatim | Print `SkippedTokensSyntaxTrivia` verbatim (PR 5) |

No linter rule refers to `SkippedTriviaSyntax`. Diagnostic ranges stay close to today's: "unexpected" diagnostics cover the skipped tokens, as the skipped node did, and "expected" diagnostics are reported at the next token, as `ExpectedTokenException` does today.

### Phase 5: completion

| PR | Change | Baselines |
|---|---|---|
| next | `SlotFinder` (added, unused), with tests against the completion test corpus | none |
| next | The completion switch produces today's `BicepCompletionContextKind` flags for one area per PR (resource and module declarations first). Delete the predicates and `IsTailMatch` calls it replaces. Completion tests and baselines must not change | none |
| last | The switch produces items directly. Retire `BicepCompletionContextKind`, `SyntaxMatcher` and `SyntaxPatterns` | none |

### Phase 6: after the move to .NET 11

| PR | Change | Baselines |
|---|---|---|
| last | Replace the hand-written `SyntaxSlot` structs with C# 15 `union` declarations; callers keep compiling | none |

### Sequencing

- Phases 0–3 don't change the tree's shape and can run alongside the source graph redesign.
- Phase 4 touches `BicepSourceFile` only in its last PR (`ParseResult`), so that PR is the one to coordinate with the source graph work.
- Phase 5 depends on phase 4's typed slots and fields, but not on `SkippedTriviaSyntax` being retired. It can start once the resource and module nodes have typed slots.
- After phase 3, the damage harness and parse benchmark run in CI, so later PRs can't regress recovery or speed unnoticed.

---

## 10. Risks

| Risk | Mitigation |
|---|---|
| The grammar doesn't match today's language on some input | Each phase 3 PR runs old and new rules side by side over all samples and generated edits before deleting the old method |
| Parse performance regresses (reparsed on every keystroke) | Benchmark gate at the end of phase 3 and in CI afterwards; index-based reader, no exceptions or closures |
| Phase 3 changes recovery in ways tests don't catch | One construct per PR; `Invalid*` baseline diffs reviewed; damage-harness numbers in every PR |
| Phase 4 touches many consumers | One node group per PR; transitional shims (`MissingSyntax : SkippedTriviaSyntax`, computed `Children`) keep untouched consumers compiling; only `.syntax` baselines may change |
| Formatter (`PrettyPrintV2`, 20 files) depends on today's tree, including mixed child lists and newline fields | Each list or newline PR moves the formatter for that node; `.formatted` baselines must not change |
| Grammar conflicts hidden by `Custom` parsers | `Custom` must declare its FIRST set; conflict checks include it; keep `Custom` to the bridge and the few cases in section 5.9 |
| C# 15 union details on generic unions are unverified | Hand-written struct until .NET 11; prototype `union SyntaxSlot<...>` before phase 6 |

---

## 11. Open questions

- What does grammar analysis cost on the full grammar (measured in PR 3)? If it shows up in language server startup, run it lazily on the first parse, or switch to generated tables (decision 11).
- Can every rule for the same node type share field names and order (validated by `Analyze`), or will some need a separate node type?
