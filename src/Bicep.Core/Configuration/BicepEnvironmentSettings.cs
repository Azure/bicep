// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration;

public sealed class BicepEnvironmentSettings
{
    private readonly Lazy<ResultWithDiagnostic<ImmutableHashSet<CloudProfileTrustPair>>> trustedClouds;

    public BicepEnvironmentSettings(IEnvironment environment)
    {
        // Snapshot all variables together, but only parse JSON if the caller needs it.
        var clouds = environment.GetVariable(BicepEnvironmentVariables.TrustedClouds);
        this.trustedClouds = new(() => ParseTrustedClouds(clouds));

        ArtifactCacheDirectory = ParseArtifactCacheDirectory(environment.GetVariable(BicepEnvironmentVariables.ArtifactCacheDir));
        TrustedRegistries = [.. environment.GetVariable(BicepEnvironmentVariables.TrustedRegistries)
            ?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []];
    }

    // Null if the variable isn't set.
    public ResultWithDiagnostic<IOUri?> ArtifactCacheDirectory { get; }

    public ImmutableArray<string> TrustedRegistries { get; }

    public ResultWithDiagnostic<ImmutableHashSet<CloudProfileTrustPair>> TrustedClouds => this.trustedClouds.Value;

    private static ResultWithDiagnostic<ImmutableHashSet<CloudProfileTrustPair>> ParseTrustedClouds(string? value)
    {
        try
        {
            var profiles = value is not null
                ? JsonSerializer.Deserialize(value, BicepEnvironmentSettingsSerializationContext.Default.CloudProfileTrustPairs) ?? []
                : [];

            if (profiles.Any(pair => !IsValidTrustUri(pair.ResourceManagerEndpoint) || !IsValidTrustUri(pair.ActiveDirectoryAuthority)))
            {
                return new(DiagnosticBuilder.ForDocumentStart().InvalidTrustedCloudsEnvironmentVariable(
                    $"The {BicepEnvironmentVariables.TrustedClouds} environment variable contains an invalid cloud profile."));
            }

            return profiles.ToImmutableHashSet();
        }
        catch (JsonException exception)
        {
            return new(DiagnosticBuilder.ForDocumentStart().InvalidTrustedCloudsEnvironmentVariable(exception.Message));
        }
    }

    private static bool IsValidTrustUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true } &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        string.IsNullOrEmpty(uri.UserInfo);

    private static ResultWithDiagnostic<IOUri?> ParseArtifactCacheDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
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

public readonly record struct CloudProfileTrustPair(
    [property: JsonRequired] Uri ResourceManagerEndpoint,
    [property: JsonRequired] Uri ActiveDirectoryAuthority);

[JsonSerializable(typeof(CloudProfileTrustPair[]), TypeInfoPropertyName = "CloudProfileTrustPairs")]
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
internal partial class BicepEnvironmentSettingsSerializationContext : JsonSerializerContext;
