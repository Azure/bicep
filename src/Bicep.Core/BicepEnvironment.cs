// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Runtime.InteropServices;
using Azure.Core.Pipeline;

namespace Bicep.Core;

public class BicepEnvironment : IEnvironment
{
    private static readonly Lazy<OSPlatform?> lazyCurrentOsPlatform = new(() => TryGetCurrentOSPlatform());

    public string? GetVariable(string variable)
        => Environment.GetEnvironmentVariable(variable);

    public IEnumerable<string> GetVariableNames()
        => Environment.GetEnvironmentVariables().Keys.OfType<string>();

    public string CurrentDirectory
        => Environment.CurrentDirectory;

    public string HomeDirectory
        => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Architecture CurrentArchitecture => RuntimeInformation.ProcessArchitecture;

    public OSPlatform? CurrentPlatform => lazyCurrentOsPlatform.Value;

    private static OSPlatform? TryGetCurrentOSPlatform()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return OSPlatform.Windows;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return OSPlatform.Linux;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return OSPlatform.OSX;
        }

        return null;
    }
}
