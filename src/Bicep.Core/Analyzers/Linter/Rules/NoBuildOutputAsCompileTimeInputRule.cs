// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Frozen;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.TypeSystem.Types;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Analyzers.Linter.Rules;

public sealed class NoBuildOutputAsCompileTimeInputRule : LinterRuleBase
{
    public new const string Code = "no-build-output-as-compile-time-input";

    private static readonly FrozenSet<string> LoadFunctionNames = new[]
    {
        "loadTextContent",
        "loadFileAsBase64",
        "loadJsonContent",
        "loadYamlContent",
    }.ToFrozenSet(LanguageConstants.IdentifierComparer);

    public NoBuildOutputAsCompileTimeInputRule() : base(
        code: Code,
        description: CoreResources.NoBuildOutputAsCompileTimeInputRule_Description,
        category: LinterRuleCategory.BestPractice)
    { }

    public override string FormatMessage(params object[] values)
        => string.Format(CoreResources.NoBuildOutputAsCompileTimeInputRule_MessageFormat, values);

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        var fileHandle = model.SourceFile.FileHandle;
        if (!fileHandle.Uri.HasBicepExtension())
        {
            yield break;
        }

        string? outputFileName = null;
        IOUri? defaultOutputUri = null;

        foreach (var call in SyntaxAggregator.AggregateByType<FunctionCallSyntaxBase>(model.Root.Syntax))
        {
            if (!LoadFunctionNames.Contains(call.Name.IdentifierName) ||
                SemanticModelHelper.TryGetFunctionInNamespace(model, SystemNamespaceType.BuiltInName, call) is null ||
                call.Arguments.FirstOrDefault()?.Expression is not { } pathExpression ||
                model.GetTypeInfo(pathExpression) is not StringLiteralType { RawStringValue: var literalPath })
            {
                continue;
            }

            // Compute the output name and URI only once a load call gets past the cheap checks above.
            // A path can only point at the default output if its last segment is this file's output name.
            outputFileName ??= GetDefaultOutputFileName(fileHandle.Uri);
            if (!literalPath.EndsWith(outputFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            defaultOutputUri ??= TryGetDefaultOutputUri(fileHandle, outputFileName);
            if (defaultOutputUri is null ||
                !RelativePath.TryCreate(literalPath).IsSuccess(out var relativePath) ||
                !fileHandle.GetParent().TryGetRelativeFile(relativePath).IsSuccess(out var loadedFile) ||
                !loadedFile.Exists() ||
                !loadedFile.Uri.Equals(defaultOutputUri))
            {
                continue;
            }

            yield return CreateDiagnosticForSpan(diagnosticLevel, call.Arguments[0].Span, literalPath);
        }
    }

    // `bicep build foo.bicep` writes `foo.json` in the same directory by default.
    private static string GetDefaultOutputFileName(IOUri sourceUri)
    {
        var path = sourceUri.Path;
        var fileName = path[(path.LastIndexOf('/') + 1)..];

        return string.Concat(fileName.AsSpan(0, fileName.Length - LanguageConstants.LanguageFileExtension.Length), ".json");
    }

    private static IOUri? TryGetDefaultOutputUri(IFileHandle sourceFile, string outputFileName)
    {
        if (!RelativePath.TryCreate(outputFileName).IsSuccess(out var relativePath) ||
            !sourceFile.GetParent().TryGetRelativeFile(relativePath).IsSuccess(out var outputFile))
        {
            return null;
        }

        return outputFile.Uri;
    }
}
