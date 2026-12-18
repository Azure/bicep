// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core;

public sealed record BicepVersionInfo(
    string Version,
    string AssemblyFileVersion,
    string? CommitRef)
{
    public static readonly BicepVersionInfo Current = FromCurrentAssembly();

    public override string ToString() => CommitRef is { }
        ? $"{Version} ({CommitRef})"
        : Version;

    private static BicepVersionInfo FromCurrentAssembly()
    {
        var parts = ThisAssembly.AssemblyInformationalVersion.Split('+');

        return new(
            Version: parts[0],
            AssemblyFileVersion: ThisAssembly.AssemblyFileVersion,
            CommitRef: parts.Length > 1 ? parts[1] : null);
    }
}
