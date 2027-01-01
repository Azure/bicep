// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Semver;

namespace Bicep.Core.SemanticVersioning;

// Shared strict Semantic Versioning 2.0.0 parsing and precedence comparison for linter rules and dependency commands.
// Uses SemVersionStyles.Strict (rejecting v-prefixed tags) and PrecedenceComparer (ignoring build metadata);
// collection helpers skip non-SemVer tags (e.g. "latest") and leave prerelease policy to callers.
public static class StrictSemVersionHelper
{
    public static bool TryParse(string? value, [NotNullWhen(true)] out SemVersion? version)
        => SemVersion.TryParse(value, SemVersionStyles.Strict, out version);

    // Returns the highest strict SemVer entry newer than currentVersion (keeping the first seen on equal
    // precedence), or null if none exist; non-SemVer entries are skipped.
    public static string? GetLatestNewerVersion(IEnumerable<string> availableVersions, string currentVersion)
    {
        if (!TryParse(currentVersion, out var parsedCurrent))
        {
            return null;
        }

        string? bestVersion = null;
        var bestSemVer = parsedCurrent;
        foreach (var (version, parsed) in ParseAll(availableVersions))
        {
            if (parsed.ComparePrecedenceTo(bestSemVer) > 0)
            {
                bestVersion = version;
                bestSemVer = parsed;
            }
        }

        return bestVersion;
    }

    // Parses strict SemVer entries ordered ascending by precedence; non-SemVer entries are skipped.
    public static ImmutableArray<(string Version, SemVersion SemVersion)> ParseAndSortAscending(IEnumerable<string> availableVersions)
        => [.. ParseAll(availableVersions)
            .OrderBy(entry => entry.SemVersion, SemVersion.PrecedenceComparer)];

    internal static IEnumerable<(string Version, SemVersion SemVersion)> ParseAll(IEnumerable<string> availableVersions)
    {
        foreach (var candidate in availableVersions)
        {
            if (TryParse(candidate, out var parsed))
            {
                yield return (candidate, parsed);
            }
        }
    }
}
