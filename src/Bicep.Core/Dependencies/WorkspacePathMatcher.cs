// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.IO.Abstraction;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Bicep.Core.Dependencies;

/// <summary>
/// Normalizes file URIs to forward-slash paths relative to the working directory (including "../" when outside it)
/// and matches glob patterns against those normalized paths using <see cref="Matcher"/>.
/// </summary>
public static class WorkspacePathMatcher
{
    public static StringComparison GlobComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static string GetNormalizedRelativePath(IOUri fileUri, IOUri workingDirectoryUri)
    {
        var dirUri = workingDirectoryUri.Path.EndsWith('/')
            ? workingDirectoryUri
            : new IOUri(workingDirectoryUri.Scheme, workingDirectoryUri.Authority, workingDirectoryUri.Path + "/");

        return fileUri.GetPathRelativeTo(dirUri);
    }

    public static Func<string, bool> CreateExclusionPredicate(ImmutableArray<string> excludePatterns)
    {
        if (excludePatterns.IsDefaultOrEmpty)
        {
            return _ => false;
        }

        var matcher = new Matcher(GlobComparison);

        foreach (var pattern in excludePatterns)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            matcher.AddInclude(GetMatcherPath(pattern.Replace('\\', '/')));
        }

        return normalizedPath => matcher.Match(GetMatcherPath(normalizedPath)).HasMatches;
    }

    private static string GetMatcherPath(string path)
    {
        var depth = 0;
        var remaining = path.AsSpan();
        while (remaining.StartsWith("./", StringComparison.Ordinal) || remaining.StartsWith("../", StringComparison.Ordinal))
        {
            if (remaining[1] == '.')
            {
                depth++;
                remaining = remaining[3..];
            }
            else
            {
                remaining = remaining[2..];
            }
        }

        return $"{depth}/{remaining}";
    }
}
