// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.IO.Abstraction;

namespace Bicep.Cli.Arguments;

public record DocsGenerateArguments(
    string? InputFile,
    string? FilePattern,
    ImmutableSortedDictionary<string, string> CustomValues,
    string? TemplateFile,
    string? TemplateRoot,
    bool OutputToStdOut,
    string? OutputDir,
    string? OutputFile,
    bool NoRestore,
    DiagnosticsFormat? DiagnosticsFormat) : IFilePatternInputOutputArguments<DocsGenerateArguments>
{
    public static Func<DocsGenerateArguments, IOUri, string> OutputFileExtensionResolver => (_, _) => ".md";
}
