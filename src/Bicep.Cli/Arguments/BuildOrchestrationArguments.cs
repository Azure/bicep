// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core;
using Bicep.IO.Abstraction;

namespace Bicep.Cli.Arguments;

public record BuildOrchestrationArguments(
    string InputFile,
    bool OutputToStdOut,
    bool NoRestore,
    string? OutputDir,
    string? OutputFile,
    DiagnosticsFormat? DiagnosticsFormat) : IInputOutputArguments<BuildOrchestrationArguments>
{
    public static Func<BuildOrchestrationArguments, IOUri, string> OutputFileExtensionResolver => (_, _) => ".orchestration.json";
}
