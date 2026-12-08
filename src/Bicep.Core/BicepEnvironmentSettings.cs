// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core;

// Each value returns its own diagnostic, so the caller decides when an invalid value is reported.
public sealed class BicepEnvironmentSettings
{
    public static readonly BicepEnvironmentSettings Empty = new(null);

    private readonly Lazy<ResultWithDiagnostic<IOUri?>> artifactCacheDirectory;

    private BicepEnvironmentSettings(IEnvironment? environment)
    {
        this.artifactCacheDirectory = new(() => ParseArtifactCacheDirectory(environment));
    }

    public static BicepEnvironmentSettings FromEnvironment(IEnvironment environment) => new(environment);

    // Null if the variable isn't set.
    public ResultWithDiagnostic<IOUri?> ArtifactCacheDirectory => this.artifactCacheDirectory.Value;

    private static ResultWithDiagnostic<IOUri?> ParseArtifactCacheDirectory(IEnvironment? environment)
    {
        if (environment?.GetVariable(BicepEnvironmentVariables.ArtifactCacheDir) is not { } value || string.IsNullOrWhiteSpace(value))
        {
            return new((IOUri?)null);
        }

        try
        {
            return IOUri.FromFilePath(environment.ExpandPath(value));
        }
        catch (Exception exception) when (exception is IOException or UriFormatException)
        {
            return new(DiagnosticBuilder.ForDocumentStart().InvalidArtifactCacheDirEnvironmentVariable(value));
        }
    }
}
