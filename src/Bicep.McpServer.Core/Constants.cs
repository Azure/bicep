// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.McpServer.Core;

public static class Constants
{
    private static Lazy<BinaryData> ServerInstructionsMarkdownLazy { get; } = new(() =>
        BinaryData.FromStream(
            typeof(Constants).Assembly.GetManifestResourceStream("Files/server-instructions.md") ??
            throw new InvalidOperationException("Could not find embedded resource 'Files/server-instructions.md'")));

    public static string ServerInstructions => ServerInstructionsMarkdownLazy.Value.ToString();
}
