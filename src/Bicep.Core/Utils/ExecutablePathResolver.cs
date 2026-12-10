// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Utils;

public static class ExecutablePathResolver
{
    // Only absolute PATH entries are searched. Passing a bare executable name to Process.Start would let the OS
    // pick a same-named executable from the current directory first, which may be an untrusted workspace.
    public static string? TryResolveFromPath(IEnvironment environment, IFileExplorer fileExplorer, string executableName)
    {
        var pathVariable = environment.GetVariable("PATH");
        if (string.IsNullOrEmpty(pathVariable))
        {
            return null;
        }

        var separator = OperatingSystem.IsWindows() ? ';' : ':';

        foreach (var entry in pathVariable.Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = OperatingSystem.IsWindows() ? entry.Trim().Trim('"') : entry;
            if (!IOUri.IsAbsoluteFilePath(directory))
            {
                continue;
            }

            try
            {
                var file = fileExplorer.GetDirectory(IOUri.FromFilePath(directory)).GetFile(executableName);
                if (file.Exists())
                {
                    return file.Uri.GetFilePath();
                }
            }
            catch (Exception ex) when (ex.IsPathException() || ex is UriFormatException)
            {
                Trace.WriteLine($"{nameof(ExecutablePathResolver)}: Skipping invalid PATH entry '{directory}': {ex.Message}");
            }
        }

        return null;
    }
}
