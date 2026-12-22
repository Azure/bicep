// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Bicep.Core.Utils;

namespace Bicep.Core.Artifacts.Redirects;

public abstract record ArtifactRedirectTemplateSegment
{
    private ArtifactRedirectTemplateSegment()
    {
    }

    public sealed record Literal(string Text) : ArtifactRedirectTemplateSegment;

    public sealed record Capture(string Name, bool IsMultiSegment) : ArtifactRedirectTemplateSegment;
}

public static partial class ArtifactRedirectTemplate
{
    private const string MultiSegmentPrefix = "...";

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex CaptureNameRegex();

    public static Result<ImmutableArray<ArtifactRedirectTemplateSegment>, string> TryParse(string text)
    {
        var segments = ImmutableArray.CreateBuilder<ArtifactRedirectTemplateSegment>();
        var literal = new StringBuilder();

        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '{':
                    var closeIndex = text.IndexOf('}', i + 1);
                    if (closeIndex < 0)
                    {
                        return new("A \"{\" must be closed by a \"}\".");
                    }

                    var capture = text[(i + 1)..closeIndex];
                    var isMultiSegment = capture.StartsWith(MultiSegmentPrefix, StringComparison.Ordinal);
                    var name = isMultiSegment ? capture[MultiSegmentPrefix.Length..] : capture;
                    if (!CaptureNameRegex().IsMatch(name))
                    {
                        return new($"\"{{{capture}}}\" isn't a valid capture. A capture name must start with a letter or \"_\" and contain only letters, digits and \"_\".");
                    }

                    if (literal.Length > 0)
                    {
                        segments.Add(new ArtifactRedirectTemplateSegment.Literal(literal.ToString()));
                        literal.Clear();
                    }

                    segments.Add(new ArtifactRedirectTemplateSegment.Capture(name, isMultiSegment));
                    i = closeIndex;
                    break;

                case '}':
                    return new("A \"}\" must follow a \"{\".");

                default:
                    literal.Append(text[i]);
                    break;
            }
        }

        if (literal.Length > 0)
        {
            segments.Add(new ArtifactRedirectTemplateSegment.Literal(literal.ToString()));
        }

        return new(segments.ToImmutable());
    }

    public static string Instantiate(IEnumerable<ArtifactRedirectTemplateSegment> segments, Func<ArtifactRedirectTemplateSegment.Capture, string> getValue) =>
        string.Concat(segments.Select(segment => segment switch
        {
            ArtifactRedirectTemplateSegment.Literal literal => literal.Text,
            ArtifactRedirectTemplateSegment.Capture capture => getValue(capture),
            _ => throw new InvalidOperationException($"Unexpected segment type '{segment.GetType().Name}'."),
        }));
}
