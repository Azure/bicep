// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.ComponentModel;
using System.Text.Json;
using Bicep.Core;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bicep.McpServer.Core;

[McpServerToolType]
public sealed class BicepReplTools : IDisposable
{
    private static readonly IOUri ReplFileUri = IOUri.FromFilePath("/console/session.biceprepl");

    // Expressions are evaluated by a separate compiler with an empty in-memory file system, so that load*() functions and
    // bicepconfig.json discovery can't reach files on the machine hosting the server.
    private readonly ServiceProvider isolatedServices = new ServiceCollection()
        .AddSingleton<IFileExplorer, InMemoryFileExplorer>()
        .AddSingleton<IAuxiliaryFileCache, NonCachingAuxiliaryFileCache>()
        .AddBicepCore()
        .BuildServiceProvider();

    public record EvaluationDiagnostic(
        [Description("The diagnostic code")]
        string Code,
        [Description("The diagnostic level")]
        string Level,
        [Description("The diagnostic message")]
        string Message,
        [Description("The one-based line number in the submitted code where the diagnostic starts")]
        int Line);

    public record EvaluateBicepResult(
        [Description("Whether the code was evaluated without errors")]
        bool Success,
        [Description("The list of diagnostics for the submitted code")]
        ImmutableArray<EvaluationDiagnostic> Diagnostics)
    {
        // Not a constructor parameter, because those are either required in the output schema or lose their description.
        [Description("The value of the final expression as JSON. Omitted if evaluation failed, or if the code only contains declarations")]
        public JsonElement? Value { get; init; }
    }

    [McpServerTool(Title = "Evaluate Bicep Expression", Destructive = false, Idempotent = true, OpenWorld = false, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Evaluates a Bicep expression and returns its value as JSON along with any diagnostics, using the same engine as the 'bicep console' command.

    Use this tool to:
    - Verify what an expression or function call actually produces, rather than predicting it (e.g. uniqueString(), cidrSubnet(), format())
    - Test array and object transformations (e.g. map(), filter(), reduce(), for-expressions) against sample inputs
    - Check naming conventions and string interpolation, including the length of the result
    - Test user-defined functions, or compare an expression before and after refactoring

    The code consists of 'var', 'type' and 'func' declarations, each starting on a new line and declared before it is used, followed by the expression to evaluate. If there is no expression, the declarations are only checked for errors and no value is returned. Evaluation stops at the first statement with errors. No state is retained between calls.
    Parameters, resources, modules and imports can't be declared; use variables with sample values instead. Functions that need a deployment (e.g. resourceGroup(), reference()) aren't available, and load*() functions can't read files.
    To check a whole Bicep file, use the build_bicep tool instead.
    """)]
    public EvaluateBicepResult EvaluateBicep(
        [Description("The Bicep code to evaluate: any declarations, optionally followed by a single expression on its own line, e.g. \"var prefix = 'contoso'\\ntoUpper('${prefix}-app')\"")] string code)
    {
        var parser = new ReplParser(code);
        var program = parser.Program();
        var lineStarts = TextCoordinateConverter.GetLineStarts(code);
        var diagnostics = ImmutableArray.CreateBuilder<EvaluationDiagnostic>();

        diagnostics.AddRange(parser.LexingErrorLookup.Concat(parser.ParsingErrorLookup).Select(x => CreateDiagnostic(x, x.Span.Position)));
        if (diagnostics.Count > 0)
        {
            return new(false, diagnostics.ToImmutable());
        }

        // ReplEvaluator only evaluates the last statement it's given, so each statement is submitted separately.
        var statements = program.Children.Where(x => x is not Token { Type: TokenType.NewLine }).ToImmutableArray();
        ValidateStatements(statements);

        var evaluator = new ReplEvaluator(Compile);
        JToken? value = null;

        foreach (var statement in statements)
        {
            var result = evaluator.Evaluate(code.Substring(statement.Span.Position, statement.Span.Length));

            // Earlier declarations are recompiled with every statement, so their warnings come back each time.
            // Only keep warnings located in the new statement, which is always at the end of the compiled text.
            var statementStart = result.CompiledTextLength - result.UserText.Length;
            diagnostics.AddRange(result.Diagnostics
                .Where(x => x.IsError() || x.Span.Position >= statementStart)
                .Select(x => CreateDiagnostic(x, statement.Span.Position + Math.Max(0, x.Span.Position - statementStart))));

            if (result.Diagnostics.Any(x => x.IsError()))
            {
                return new(false, diagnostics.ToImmutable());
            }

            value = result.Value;
        }

        return new(true, diagnostics.ToImmutable())
        {
            Value = value is not null ? JsonElement.Parse(value.ToString(Formatting.None)) : null,
        };

        void ValidateStatements(ImmutableArray<SyntaxBase> statements)
        {
            if (statements.IsEmpty)
            {
                throw new ArgumentException("The code must contain at least one declaration or expression.");
            }

            if (statements[..^1].FirstOrDefault(x => x is not NamedDeclarationSyntax) is { } unexpected)
            {
                throw new ArgumentException($"Unexpected expression on line {GetLine(unexpected.Span.Position)}. Only 'var', 'type' and 'func' declarations are allowed before the final statement.");
            }
        }

        EvaluationDiagnostic CreateDiagnostic(IDiagnostic diagnostic, int position)
            => new(diagnostic.Code, diagnostic.Level.ToString(), diagnostic.Message, GetLine(position));

        int GetLine(int position) => TextCoordinateConverter.GetPosition(lineStarts, position).line + 1;
    }

    public void Dispose() => isolatedServices.Dispose();

    private Compilation Compile(string content)
    {
        var compiler = isolatedServices.GetRequiredService<BicepCompiler>();
        var fileHandle = isolatedServices.GetRequiredService<IFileExplorer>().GetFile(ReplFileUri);
        var workspace = new ActiveSourceFileSet();
        workspace.UpsertSourceFile(compiler.SourceFileFactory.CreateBicepReplFile(fileHandle, content));

        return compiler.CreateCompilationWithoutRestore(ReplFileUri, workspace);
    }
}
