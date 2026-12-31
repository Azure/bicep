// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Diagnostics;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Redirects;

public sealed record ArtifactRedirectEntry(ArtifactRedirectKey Key, Result<ArtifactRedirectTarget, string> Target, IOUri DeclaringConfigUri)
{
    public DiagnosticBuilder.DiagnosticBuilderDelegate Invalid(string reason) =>
        x => x.InvalidArtifactRedirect(this.Key.Text, this.DeclaringConfigUri, reason);
}

public abstract record ArtifactRedirectLookup
{
    private ArtifactRedirectLookup()
    {
    }

    public static readonly ArtifactRedirectLookup NotFound = new None();

    public sealed record None : ArtifactRedirectLookup;

    public sealed record Selected(ArtifactRedirectEntry Entry, ImmutableDictionary<string, string> Captures) : ArtifactRedirectLookup;

    public sealed record Ambiguous(ImmutableArray<ArtifactRedirectEntry> Entries) : ArtifactRedirectLookup;
}

public sealed class ArtifactRedirectTable
{
    public static readonly ArtifactRedirectTable Empty = new([], []);

    private readonly ILookup<string, ArtifactRedirectEntry> exactEntries;
    private readonly ImmutableArray<ArtifactRedirectEntry> captureEntries;

    public ArtifactRedirectTable(IEnumerable<ArtifactRedirectEntry> entries, IEnumerable<DiagnosticBuilder.DiagnosticBuilderDelegate> errors)
    {
        var entryArray = entries.ToImmutableArray();
        // "br:x" and "oci:x" are the same key, so exact keys can collide.
        this.exactEntries = entryArray.Where(entry => entry.Key.IsExact).ToLookup(entry => entry.Key.MatchText, StringComparer.Ordinal);
        this.captureEntries = [.. entryArray.Where(entry => !entry.Key.IsExact)];
        this.Errors = [.. errors];
    }

    public ImmutableArray<DiagnosticBuilder.DiagnosticBuilderDelegate> Errors { get; }

    public bool IsEmpty => this.exactEntries.Count == 0 && this.captureEntries.IsEmpty;

    public ArtifactRedirectLookup Match(string text)
    {
        if (this.IsEmpty)
        {
            return ArtifactRedirectLookup.NotFound;
        }

        if (this.exactEntries.Count > 0)
        {
            switch (this.exactEntries[text].ToImmutableArray())
            {
                case [var exactEntry]:
                    return new ArtifactRedirectLookup.Selected(exactEntry, []);
                case { Length: > 1 } exactEntries:
                    return new ArtifactRedirectLookup.Ambiguous(exactEntries);
            }
        }

        if (this.captureEntries.IsEmpty)
        {
            return ArtifactRedirectLookup.NotFound;
        }

        var bestMatches = new List<(ArtifactRedirectEntry Entry, ImmutableDictionary<string, string> Captures)>();
        foreach (var entry in this.captureEntries)
        {
            if (entry.Key.TryMatch(text) is not { } captures)
            {
                continue;
            }

            var bestLength = bestMatches.Count > 0 ? bestMatches[0].Entry.Key.LiteralLength : -1;
            if (entry.Key.LiteralLength > bestLength)
            {
                bestMatches.Clear();
            }

            if (entry.Key.LiteralLength >= bestLength)
            {
                bestMatches.Add((entry, captures));
            }
        }

        return bestMatches switch
        {
            [] => ArtifactRedirectLookup.NotFound,
            [var (entry, captures)] => new ArtifactRedirectLookup.Selected(entry, captures),
            _ => new ArtifactRedirectLookup.Ambiguous([.. bestMatches.Select(match => match.Entry)]),
        };
    }
}
