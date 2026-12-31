// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.ComponentModel;

namespace Bicep.McpServer.Core;

public record DiagnosticDefinition(
    [Description("The .bicep or .bicepparam file URI")]
    Uri FileUri,
    [Description("The diagnostic code")]
    string Code,
    [Description("The diagnostic level")]
    string Level,
    [Description("The diagnostic message")]
    string Message,
    [Description("The documentation URI, if present")]
    Uri? DocumentationUri,
    [Description("The character position of the diagnostic in the file, as a zero-based index")]
    int Position,
    [Description("The character length of the diagnostic")]
    int Length);
