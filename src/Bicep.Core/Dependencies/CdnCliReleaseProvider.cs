// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bicep.Core.SemanticVersioning;
using Bicep.Core.Utils;

namespace Bicep.Core.Dependencies;

public class CdnCliReleaseProvider(HttpClient httpClient, IEnvironment environment) : ICliReleaseProvider
{
    // Keep CDN URLs and platform artifact names in sync with src/Bicep.RpcClient/Helpers/BicepInstaller.cs
    // (Bicep.RpcClient is a standalone netstandard2.0 package so these cannot be shared directly).
    public const string DownloadBaseUrl = "https://downloads.bicep.azure.com";
    public const string ReleasesUrl = $"{DownloadBaseUrl}/releases";

    private static readonly ImmutableDictionary<(OSPlatform Platform, Architecture Arch), string> PlatformArtifacts =
        new Dictionary<(OSPlatform, Architecture), string>
        {
            [(OSPlatform.Windows, Architecture.X64)] = "bicep-win-x64.exe",
            [(OSPlatform.Windows, Architecture.Arm64)] = "bicep-win-arm64.exe",
            [(OSPlatform.Linux, Architecture.X64)] = "bicep-linux-x64",
            [(OSPlatform.Linux, Architecture.Arm64)] = "bicep-linux-arm64",
            [(OSPlatform.OSX, Architecture.X64)] = "bicep-osx-x64",
            [(OSPlatform.OSX, Architecture.Arm64)] = "bicep-osx-arm64",
        }.ToImmutableDictionary();

    public async Task<CliReleaseLookupResult> ListReleasesAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(ReleasesUrl, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new CliReleaseLookupResult(
                    [],
                    new DependencyError(
                        DependencyErrorCodes.CompilerReleaseLookupFailed,
                        "Bicep CLI releases feed did not return a JSON array."));
            }

            var parsed = new List<(string Version, Semver.SemVersion SemVersion, DateTimeOffset? PublishedAt)>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (item.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (!item.TryGetProperty("tag_name", out var tagProp) ||
                    tagProp.ValueKind != JsonValueKind.String ||
                    tagProp.GetString() is not { } tagName)
                {
                    continue;
                }

                var version = tagName.StartsWith('v') ? tagName[1..] : tagName;
                if (!StrictSemVersionHelper.TryParse(version, out var semVersion))
                {
                    continue;
                }

                DateTimeOffset? publishedAt =
                    item.TryGetProperty("published_at", out var pubProp) &&
                    pubProp.ValueKind == JsonValueKind.String &&
                    pubProp.TryGetDateTimeOffset(out var parsedPub)
                        ? parsedPub
                        : null;

                parsed.Add((version, semVersion, publishedAt));
            }

            // Deduplicate by version string and sort ascending by SemVer precedence.
            var ordered = parsed
                .DistinctBy(x => x.Version, StringComparer.Ordinal)
                .OrderBy(x => x.SemVersion, Semver.SemVersion.PrecedenceComparer)
                .Select(x => new CliReleaseInfo(x.Version, x.PublishedAt))
                .ToImmutableArray();

            return new CliReleaseLookupResult(ordered);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CliReleaseLookupResult(
                [],
                new DependencyError(
                    DependencyErrorCodes.CompilerReleaseLookupFailed,
                    $"Failed to query Bicep CLI releases from '{ReleasesUrl}': {ex.Message}"));
        }
    }

    public async Task<CliReleaseExistenceResult> ReleaseExistsAsync(string version, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (environment.CurrentPlatform is not { } platform ||
            !PlatformArtifacts.TryGetValue((platform, environment.CurrentArchitecture), out var artifactName))
        {
            return new(false, new DependencyError(
                DependencyErrorCodes.CompilerReleaseLookupFailed,
                $"Cannot check Bicep CLI releases on unsupported platform '{environment.CurrentPlatform}' ({environment.CurrentArchitecture})."));
        }

        try
        {
            var tag = version.StartsWith('v') ? version : $"v{version}";
            using var request = new HttpRequestMessage(HttpMethod.Head, $"{DownloadBaseUrl}/{tag}/{artifactName}");
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new(false);
            }

            response.EnsureSuccessStatusCode();
            return new(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(false, new DependencyError(
                DependencyErrorCodes.CompilerReleaseLookupFailed,
                $"Failed to check Bicep CLI release '{version}' at '{DownloadBaseUrl}': {ex.Message}"));
        }
    }
}
