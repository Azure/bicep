// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Utils;

namespace Bicep.Core.Artifacts.Redirects;

/// <summary>
/// A key is a template, not a regular expression or glob: <c>{name}</c> captures one segment and <c>{...name}</c> one or
/// more <c>/</c>-separated segments. Neither crosses a <c>:</c> or <c>@</c>.
/// </summary>
public sealed class ArtifactRedirectKey
{
    private const string SegmentPattern = "[^/:@]+";

    private readonly Regex? regex;

    private ArtifactRedirectKey(string text, string matchText, int literalLength, ImmutableArray<string> captureNames, Regex? regex)
    {
        this.Text = text;
        this.MatchText = matchText;
        this.LiteralLength = literalLength;
        this.CaptureNames = captureNames;
        this.regex = regex;
    }

    public string Text { get; }

    /// <summary>
    /// <see cref="Text"/> written the way canonical identities are: a <c>br:</c> scheme as <c>oci:</c>, the literal registry
    /// of an <c>oci:</c> or <c>br:</c> key in lowercase, and the literals of a <c>ts:</c> key in lowercase.
    /// </summary>
    public string MatchText { get; }

    public int LiteralLength { get; }

    public ImmutableArray<string> CaptureNames { get; }

    public bool IsExact => this.regex is null;

    public static Result<ArtifactRedirectKey, string> TryCreate(string text)
    {
        if (text.Length == 0)
        {
            return new("The key must not be empty.");
        }

        if (!ArtifactRedirectTemplate.TryParse(text).IsSuccess(out var segments, out var parseError))
        {
            return new(parseError);
        }

        var captures = segments.OfType<ArtifactRedirectTemplateSegment.Capture>().ToImmutableArray();

        if (captures.GroupBy(capture => capture.Name, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } duplicate)
        {
            return new($"The capture name \"{duplicate.Key}\" is used more than once.");
        }

        if (captures.Count(capture => capture.IsMultiSegment) > 1)
        {
            return new("A key can contain at most one multi-segment capture (\"{...name}\").");
        }

        if (segments.OfType<ArtifactRedirectTemplateSegment.Literal>().Any(literal => literal.Text.AsSpan().IndexOfAny('*', '?', '[') >= 0))
        {
            return new("Keys are templates, not wildcards, so they can't contain \"*\", \"?\" or \"[\". Use \"{name}\" to capture one segment, or \"{...name}\" to capture several.");
        }

        // With each capture filled in, the key must read as an artifact reference.
        switch (ArtifactAddress.Parse(ArtifactRedirectTemplate.Instantiate(segments, _ => "x")))
        {
            case ArtifactAddress.Path:
                return new("The key must be an artifact reference, such as \"oci:<registry>/<repository>:{tag}\" or \"<alias>::<path>:{tag}\", not a relative path.");

            case ArtifactAddress.SchemeAndAliasQualified { Scheme: var scheme } when scheme is not (ArtifactSchemes.Br or ArtifactSchemes.TemplateSpecs):
                return new($"The \"{scheme}/<alias>:\" form isn't supported. Use \"<alias>::\" for an alias in \"artifacts.aliases\".");

            case ArtifactAddress.SchemeQualified { Scheme: (ArtifactSchemes.Br or ArtifactSchemes.Oci) and var scheme }:
                // "br:" is another spelling of "oci:", and registry names are case-insensitive, so the key is written the way
                // the canonical identity is, and matches every spelling of the artifact.
                segments = NormalizeOciKey(segments, scheme);
                break;

            case ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.TemplateSpecs }:
                // Template Spec identifiers are case-insensitive, and their canonical identity is in lowercase.
                segments = [.. segments.Select(segment => segment is ArtifactRedirectTemplateSegment.Literal literal
                    ? new ArtifactRedirectTemplateSegment.Literal(literal.Text.ToLowerInvariant())
                    : segment)];
                break;
        }

        // Measured after normalization, so that "br:" and "oci:" keys for the same artifact rank the same.
        var literalLength = segments.OfType<ArtifactRedirectTemplateSegment.Literal>().Sum(literal => literal.Text.Length);

        var regex = captures.IsEmpty
            ? null
            : new Regex(
                $"^{string.Concat(segments.Select(GetRegexPattern))}$",
                RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        var matchText = ArtifactRedirectTemplate.Instantiate(segments, capture => capture.IsMultiSegment ? $"{{...{capture.Name}}}" : $"{{{capture.Name}}}");

        return new(new ArtifactRedirectKey(text, matchText, literalLength, [.. captures.Select(capture => capture.Name)], regex));
    }

    // Exact keys are looked up by MatchText in ArtifactRedirectTable, so only capture keys are matched here.
    public ImmutableDictionary<string, string>? TryMatch(string text)
    {
        var regex = this.regex ?? throw new InvalidOperationException($"The key \"{this.Text}\" has no captures.");
        var match = regex.Match(text);
        if (!match.Success)
        {
            return null;
        }

        return this.CaptureNames.ToImmutableDictionary(name => name, name => match.Groups[name].Value, StringComparer.Ordinal);
    }

    // The first literal starts with the scheme, which "TryCreate" checked. The registry ends at the first "/" or "@", or at a
    // multi-segment capture, which always spans a "/".
    private static ImmutableArray<ArtifactRedirectTemplateSegment> NormalizeOciKey(ImmutableArray<ArtifactRedirectTemplateSegment> segments, string scheme)
    {
        var builder = ImmutableArray.CreateBuilder<ArtifactRedirectTemplateSegment>(segments.Length);
        var inRegistry = true;
        foreach (var segment in segments)
        {
            var isFirst = builder.Count == 0;
            switch (segment)
            {
                case ArtifactRedirectTemplateSegment.Literal literal when inRegistry:
                    var text = isFirst ? literal.Text[(scheme.Length + 1)..] : literal.Text;
                    var registryEnd = text.AsSpan().IndexOfAny('/', '@');
                    inRegistry = registryEnd < 0;
                    registryEnd = registryEnd < 0 ? text.Length : registryEnd;
                    text = $"{text[..registryEnd].ToLowerInvariant()}{text[registryEnd..]}";

                    builder.Add(new ArtifactRedirectTemplateSegment.Literal(isFirst ? $"{ArtifactSchemes.Oci}:{text}" : text));
                    break;

                case ArtifactRedirectTemplateSegment.Capture { IsMultiSegment: true }:
                    inRegistry = false;
                    builder.Add(segment);
                    break;

                default:
                    builder.Add(segment);
                    break;
            }
        }

        return builder.MoveToImmutable();
    }

    private static string GetRegexPattern(ArtifactRedirectTemplateSegment segment) => segment switch
    {
        ArtifactRedirectTemplateSegment.Literal literal => Regex.Escape(literal.Text),
        ArtifactRedirectTemplateSegment.Capture { IsMultiSegment: true } capture => $"(?<{capture.Name}>{SegmentPattern}(?:/{SegmentPattern})*)",
        ArtifactRedirectTemplateSegment.Capture capture => $"(?<{capture.Name}>{SegmentPattern})",
        _ => throw new InvalidOperationException($"Unexpected segment type '{segment.GetType().Name}'."),
    };
}
