// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
namespace Bicep.Core.Utils;

public static class IEnvironmentExtensions
{
    public static string GetVersionString(this IEnvironment environment)
        => environment.CurrentVersion.CommitRef is { } ?
            $"{environment.CurrentVersion.Version} ({environment.CurrentVersion.CommitRef})" :
            environment.CurrentVersion.Version;

    // Only a leading "~" is expanded. Environment variables ("%APPDATA%", "$HOME") aren't, because their syntax differs between platforms.
    public static string ExpandPath(this IEnvironment environment, string path)
    {
        if (path == "~")
        {
            return environment.HomeDirectory;
        }

        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            return environment.HomeDirectory + path[1..];
        }

        return path;
    }
}
