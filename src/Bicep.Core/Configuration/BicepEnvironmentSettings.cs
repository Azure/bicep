// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration;

// Each value returns its own diagnostic, so the caller decides when an invalid value is reported.
public sealed class BicepEnvironmentSettings
{
    private readonly Lazy<ResultWithDiagnostic<IOUri?>> artifactCacheDirectory;

    public BicepEnvironmentSettings(IEnvironment environment)
    {
        this.artifactCacheDirectory = new(() => ParseArtifactCacheDirectory(environment));
    }

    // Null if the variable isn't set.
    public ResultWithDiagnostic<IOUri?> ArtifactCacheDirectory => this.artifactCacheDirectory.Value;

    private static ResultWithDiagnostic<IOUri?> ParseArtifactCacheDirectory(IEnvironment environment)
    {
        if (environment.GetVariable(BicepEnvironmentVariables.ArtifactCacheDir) is not { } value || string.IsNullOrWhiteSpace(value))
        {
            return new((IOUri?)null);
        }

        try
        {
            return IOUri.FromFilePath(value);
        }
        catch (Exception exception) when (exception is IOException or UriFormatException)
        {
            return new(DiagnosticBuilder.ForDocumentStart().InvalidArtifactCacheDirEnvironmentVariable(value));
        }
    }
}
