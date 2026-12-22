// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bicep.Core.Diagnostics;
using Bicep.Core.Tracing;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Configuration;

public sealed class BicepEnvironmentSettings
{
    private readonly Lazy<ResultWithDiagnostic<ImmutableHashSet<CloudProfileTrustPair>>> trustedClouds;
    private readonly Lazy<Result<IReadOnlyDictionary<string, JToken>, string>> parameterOverrides;

    public BicepEnvironmentSettings(IEnvironment environment, IFileExplorer fileExplorer)
    {
        // Snapshot all variables together, but only parse JSON if the caller needs it.
        var clouds = environment.GetVariable(BicepEnvironmentVariables.TrustedClouds);
        var overrides = environment.GetVariable(BicepEnvironmentVariables.ParametersOverrides);
        this.trustedClouds = new(() => ParseTrustedClouds(clouds));
        this.parameterOverrides = new(() => ParseParameterOverrides(overrides));

        ArtifactCacheDirectory = ParseArtifactCacheDirectory(environment, fileExplorer);
        TrustedRegistries = [.. environment.GetVariable(BicepEnvironmentVariables.TrustedRegistries)
            ?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []];
        TracingEnabled = bool.TryParse(environment.GetVariable(BicepEnvironmentVariables.TracingEnabled), out var enabled) && enabled;
        TracingVerbosity = Enum.TryParse<TraceVerbosity>(environment.GetVariable(BicepEnvironmentVariables.TracingVerbosity), true, out var verbosity)
            ? verbosity
            : TraceVerbosity.Basic;
    }

    public ResultWithDiagnostic<IDirectoryHandle> ArtifactCacheDirectory { get; }

    public ImmutableArray<string> TrustedRegistries { get; }

    public ResultWithDiagnostic<ImmutableHashSet<CloudProfileTrustPair>> TrustedClouds => this.trustedClouds.Value;

    public Result<IReadOnlyDictionary<string, JToken>, string> ParameterOverrides => this.parameterOverrides.Value;

    public bool TracingEnabled { get; }

    public TraceVerbosity TracingVerbosity { get; }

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

    private static Result<IReadOnlyDictionary<string, JToken>, string> ParseParameterOverrides(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new(ImmutableDictionary<string, JToken>.Empty);
        }

        try
        {
            var overrides = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, JToken>>(value, new Newtonsoft.Json.JsonSerializerSettings
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
            });
            return new(overrides ?? []);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return new($"The {BicepEnvironmentVariables.ParametersOverrides} environment variable must contain a valid JSON object.");
        }
    }

    private static ResultWithDiagnostic<IDirectoryHandle> ParseArtifactCacheDirectory(IEnvironment environment, IFileExplorer fileExplorer)
    {
        var value = environment.GetVariable(BicepEnvironmentVariables.ArtifactCacheDir);
        try
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return new(fileExplorer.GetDirectory(IOUri.FromFilePath(environment.HomeDirectory)).GetDirectory(".bicep"));
            }

            return new(fileExplorer.GetDirectory(IOUri.FromFilePath(value)));
        }
        catch (Exception exception) when (exception is IOException or UriFormatException)
        {
            return new(string.IsNullOrWhiteSpace(value)
                ? DiagnosticBuilder.ForDocumentStart().UnableToDetermineArtifactCacheDirectory()
                : DiagnosticBuilder.ForDocumentStart().InvalidArtifactCacheDirEnvironmentVariable(value));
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
