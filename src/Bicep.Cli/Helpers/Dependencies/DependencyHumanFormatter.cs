// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text;
using Bicep.Core.Dependencies;
using Bicep.Core.SemanticVersioning;
using Semver;
using Spectre.Console;

namespace Bicep.Cli.Helpers.Dependencies;

public static class DependencyHumanFormatter
{
    private sealed record OutdatedRow(
        string Source,
        string Dependency,
        string Current,
        string Latest);

    public static void WriteOutdated(IAnsiConsole console, DependencyDiscoveryResult result)
    {
        var artifactRows = new List<OutdatedRow>();
        var cliRows = new List<OutdatedRow>();
        var checkedCount = 0;
        var unsupportedCount = 0;

        foreach (var dependency in result.Dependencies)
        {
            SemVersion? newest = null;
            SemVersion? newestStable = null;
            foreach (var entry in dependency.Versions.Reverse())
            {
                if (!StrictSemVersionHelper.TryParse(entry.Version, out var version))
                {
                    continue;
                }

                newest ??= version;
                if (!version.IsPrerelease)
                {
                    newestStable = version;
                    break;
                }
            }

            foreach (var occurrence in dependency.Occurrences)
            {
                switch (occurrence.Status)
                {
                    case DependencyOccurrenceStatus.Checked:
                        checkedCount++;
                        break;
                    case DependencyOccurrenceStatus.Unsupported:
                        unsupportedCount++;
                        continue;
                    default:
                        continue;
                }

                if (occurrence.Version is not { } currentVersion ||
                    !StrictSemVersionHelper.TryParse(currentVersion, out var currentSemVer))
                {
                    continue;
                }

                var latest = currentSemVer.IsPrerelease ? newest : newestStable;
                if (latest is null || latest.ComparePrecedenceTo(currentSemVer) <= 0)
                {
                    continue;
                }

                var source = $"{occurrence.Location.File}({occurrence.Location.Line},{occurrence.Location.Column})";
                var row = new OutdatedRow(source, dependency.Name, currentVersion, latest.ToString());
                var targetRows = dependency.Kind switch
                {
                    DependencyKind.Compiler => cliRows,
                    DependencyKind.Artifact => artifactRows,
                    _ => throw new UnreachableException($"Unexpected dependency kind: {dependency.Kind}"),
                };
                targetRows.Add(row);
            }
        }

        if (artifactRows.Count == 0 && cliRows.Count == 0)
        {
            if (result.Errors.IsEmpty)
            {
                console.WriteLine(checkedCount == 0 && unsupportedCount > 0
                    ? $"No checkable dependencies found ({unsupportedCount} unsupported; run with --format json for details)."
                    : "No newer versions found.");
            }

            return;
        }

        if (artifactRows.Count > 0)
        {
            console.Write(CreateTable("Artifacts", artifactRows));
        }

        if (cliRows.Count > 0)
        {
            console.Write(CreateTable("Bicep version pin", cliRows));
        }
    }

    public static string FormatUpdate(DependencyUpdateResult result)
    {
        var sb = new StringBuilder();
        foreach (var change in result.Changes)
        {
            sb.AppendLine($"Updated {change.Dependency} {change.OldVersion} -> {change.NewVersion} in {change.File}");
        }

        return sb.ToString();
    }

    public static string FormatError(DependencyError error)
    {
        if (error.Location is { } loc)
        {
            return $"{loc.File}({loc.Line},{loc.Column}) : Error {error.Code}: {error.Message}";
        }

        return $"Error {error.Code}: {error.Message}";
    }

    private static Table CreateTable(string title, IReadOnlyList<OutdatedRow> rows)
    {
        var table = new Table()
            .RoundedBorder()
            .Title(title.EscapeMarkup());

        table.AddColumn("Source");
        table.AddColumn("Dependency");
        table.AddColumn("Current");
        table.AddColumn("Latest");

        foreach (var row in rows)
        {
            table.AddRow(
                row.Source.EscapeMarkup(),
                row.Dependency.EscapeMarkup(),
                row.Current.EscapeMarkup(),
                row.Latest.EscapeMarkup());
        }

        return table;
    }
}
