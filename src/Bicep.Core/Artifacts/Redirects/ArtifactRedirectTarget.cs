// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.SourceGraph;
using Bicep.Core.Utils;

namespace Bicep.Core.Artifacts.Redirects;

public sealed class ArtifactRedirectTarget
{
    private const string InvalidRelativePathReason = "It must be a relative path that uses \"/\" as the separator and doesn't contain forbidden characters.";

    private readonly ImmutableArray<ArtifactRedirectTemplateSegment> segments;

    private ArtifactRedirectTarget(ImmutableArray<ArtifactRedirectTemplateSegment> segments)
    {
        this.segments = segments;
    }

    public static Result<ArtifactRedirectTarget, string> TryCreate(string text, ArtifactRedirectKey key)
    {
        if (!text.StartsWith("./", StringComparison.Ordinal) && !text.StartsWith("../", StringComparison.Ordinal))
        {
            return new(Invalid(text, "It must be a path that starts with \"./\" or \"../\", relative to the configuration file."));
        }

        if (!ArtifactRedirectTemplate.TryParse(text).IsSuccess(out var segments, out var parseError))
        {
            return new(Invalid(text, parseError));
        }

        foreach (var capture in segments.OfType<ArtifactRedirectTemplateSegment.Capture>())
        {
            if (capture.IsMultiSegment)
            {
                return new(Invalid(text, $"A target uses a capture as \"{{{capture.Name}}}\", without \"...\"."));
            }

            if (!key.CaptureNames.Contains(capture.Name))
            {
                return new(Invalid(text, $"It uses \"{{{capture.Name}}}\", which the key doesn't capture."));
            }
        }

        if (!RelativePath.TryCreate(ArtifactRedirectTemplate.Instantiate(segments, _ => "x")).IsSuccess())
        {
            return new(Invalid(text, InvalidRelativePathReason));
        }

        return new(new ArtifactRedirectTarget(segments));
    }

    public Result<RelativePath, string> TrySubstitute(ImmutableDictionary<string, string> captures)
    {
        foreach (var capture in this.segments.OfType<ArtifactRedirectTemplateSegment.Capture>())
        {
            var value = captures[capture.Name];
            if (value.Split('/').Any(segment => segment is "." or ".."))
            {
                return new($"The value \"{value}\" captured by \"{{{capture.Name}}}\" can't be used in the target because it contains a \".\" or \"..\" segment.");
            }
        }

        var path = ArtifactRedirectTemplate.Instantiate(this.segments, capture => captures[capture.Name]);
        if (!RelativePath.TryCreate(path).IsSuccess(out var relativePath))
        {
            return new(Invalid(path, InvalidRelativePathReason));
        }

        return new(relativePath);
    }

    private static string Invalid(string text, string reason) => $"The target \"{text}\" is invalid. {reason}";
}
