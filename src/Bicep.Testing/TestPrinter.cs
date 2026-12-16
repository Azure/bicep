// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.PrettyPrint;
using Bicep.Core.Syntax;

namespace Bicep.Testing;

public static class TestPrinter
{
    public static string Print(ProgramSyntax programSyntax) =>
        PrettyPrinter.PrintValid(programSyntax, FormattingConfiguration.Default);
}
