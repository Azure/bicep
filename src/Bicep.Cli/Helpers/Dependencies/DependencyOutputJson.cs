// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bicep.Core.Dependencies;

namespace Bicep.Cli.Helpers.Dependencies;

public sealed record DependencyVersionJson(
    string Version,
    string Target,
    string? PublishedAt);

public sealed record DependencyEntryJson(
    string Kind,
    string? Type,
    string Name,
    IReadOnlyList<DependencyVersionJson> Versions,
    IReadOnlyList<DependencyOccurrence> Occurrences);

public sealed record DependencyOutdatedJsonResponse(
    int SchemaVersion,
    IReadOnlyList<DependencyEntryJson> Dependencies,
    IReadOnlyList<DependencyError> Errors);

public sealed record DependencyUpdateJsonResponse(
    int SchemaVersion,
    IReadOnlyList<string> ChangedFiles,
    IReadOnlyList<DependencyError> Errors);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(DependencyOutdatedJsonResponse))]
[JsonSerializable(typeof(DependencyUpdateJsonResponse))]
internal sealed partial class DependencyOutputJsonContext : JsonSerializerContext
{
}

public static class DependencyOutputJsonSerializer
{
    public const int SchemaVersion = 1;

    public static string SerializeOutdated(DependencyDiscoveryResult result)
    {
        var response = new DependencyOutdatedJsonResponse(
            SchemaVersion,
            [.. result.Dependencies.Select(d => new DependencyEntryJson(
                d.Kind,
                d.Type,
                d.Name,
                [.. d.Versions.Select(v => new DependencyVersionJson(
                    v.Version,
                    v.Target,
                    v.PublishedAt?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)))],
                d.Occurrences))],
            result.Errors);

        return JsonSerializer.Serialize(response, DependencyOutputJsonContext.Default.DependencyOutdatedJsonResponse);
    }

    public static string SerializeUpdate(DependencyUpdateResult result)
    {
        var response = new DependencyUpdateJsonResponse(
            SchemaVersion,
            result.ChangedFiles,
            result.Errors);

        return JsonSerializer.Serialize(response, DependencyOutputJsonContext.Default.DependencyUpdateJsonResponse);
    }
}
