// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Bicep.Core.Utils;

namespace Bicep.Core.UnitTests.Utils;

public record TestEnvironment(
    ImmutableDictionary<string, string?> Variables,
    string CurrentDirectory,
    string HomeDirectory,
    OSPlatform? PlatformOverride = null,
    Architecture? ArchitectureOverride = null
) : IEnvironment
{
    public static TestEnvironment Default = new(
        [],
        Environment.CurrentDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private readonly IEnvironment realEnvironment = new BicepEnvironment();

    public IEnvironment WithVariables(params (string key, string? value)[] variables)
        => this with { Variables = variables.ToImmutableDictionary(x => x.key, x => x.value) };

    public IEnvironment WithPlatform(OSPlatform platform, Architecture architecture)
        => this with { PlatformOverride = platform, ArchitectureOverride = architecture };

    public string? GetVariable(string variable)
        => Variables.TryGetValue(variable, out var value) ? value : null;

    public IEnumerable<string> GetVariableNames()
        => Variables.Keys;

    public OSPlatform? CurrentPlatform => PlatformOverride ?? realEnvironment.CurrentPlatform;

    public Architecture CurrentArchitecture => ArchitectureOverride ?? realEnvironment.CurrentArchitecture;
}
