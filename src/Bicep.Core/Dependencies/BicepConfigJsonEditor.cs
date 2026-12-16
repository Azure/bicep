// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bicep.Core.Extensions;
using Bicep.Core.Text;

namespace Bicep.Core.Dependencies;

// Located JSON string literal in bicepconfig.json with its decoded value, UTF-16 span (including quotes),
// and 1-based line/column of the opening quote.
public sealed record JsonStringLiteralLocation(
    string Value,
    TextSpan Span,
    int Line,
    int Column);

/// <summary>
/// Trim-safe JSONC reader and targeted string-literal editor for bicepconfig.json.
/// Locates string literals with exact UTF-16 character spans and 1-based line/column positions
/// of the opening quote, and replaces only the matched string literal while preserving comments,
/// whitespace, trailing commas, key order, and line endings.
/// </summary>
public static class BicepConfigJsonEditor
{
    private static readonly JsonReaderOptions JsoncReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static JsonStringLiteralLocation? TryFindBicepVersion(string content)
        => TryFindNestedStringProperty(content, "bicep", "version");

    public static JsonStringLiteralLocation? TryFindExtensionEntry(string content, string alias)
        => TryFindNestedStringProperty(content, "extensions", alias);

    // Verifies that the saved span still contains a single JSON string literal spanning the exact range
    // and decoding to location.Value, preventing stale-offset overwrites if the file changed since scanning.
    public static bool VerifyStringLiteral(string content, JsonStringLiteralLocation location)
    {
        var start = location.Span.Position;
        var end = location.Span.GetEndPosition();
        if (start < 0 || location.Span.Length <= 0 || end > content.Length)
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(content.AsSpan(start, location.Span.Length).ToString());
        var reader = new Utf8JsonReader(bytes);
        try
        {
            return reader.Read() &&
                reader.TokenType == JsonTokenType.String &&
                reader.TokenStartIndex == 0 &&
                reader.BytesConsumed == bytes.Length &&
                reader.ValueTextEquals(location.Value);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    public static string ReplaceStringLiteral(string content, JsonStringLiteralLocation location, string newValue)
    {
        var encoded = JsonEncodedText.Encode(newValue, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
        return string.Concat(
            content.AsSpan(0, location.Span.Position),
            $"\"{encoded}\"".AsSpan(),
            content.AsSpan(location.Span.GetEndPosition()));
    }

    public static string ReplaceStringLiterals(
        string content,
        IEnumerable<(JsonStringLiteralLocation Location, string NewValue)> replacements)
    {
        // Sort descending by Position so splicing later spans does not shift earlier offsets.
        var ordered = replacements
            .OrderByDescending(x => x.Location.Span.Position)
            .ToArray();

        var previousStart = content.Length;
        foreach (var (location, _) in ordered)
        {
            var span = location.Span;
            var end = span.GetEndPosition();
            if (span.Position < 0 || span.Length <= 0 || end > content.Length)
            {
                throw new ArgumentException($"Replacement span [{span.Position}, {end}) is out of bounds for content of length {content.Length}.", nameof(replacements));
            }

            if (end > previousStart)
            {
                throw new ArgumentException("Replacement spans must not overlap or duplicate.", nameof(replacements));
            }

            previousStart = span.Position;
        }

        var updated = content;
        foreach (var (location, newValue) in ordered)
        {
            updated = ReplaceStringLiteral(updated, location, newValue);
        }

        return updated;
    }

    private static JsonStringLiteralLocation? TryFindNestedStringProperty(string content, string sectionName, string propertyName)
    {
        // Utf8JsonReader does not skip a UTF-8 BOM, so strip a single leading UTF-16 BOM before
        // encoding and add charOffset back when computing UTF-16 string indices.
        var charOffset = content.StartsWith('\uFEFF') ? 1 : 0;
        var utf8Bytes = Encoding.UTF8.GetBytes(charOffset == 0 ? content : content[charOffset..]);
        var lineStarts = TextCoordinateConverter.GetLineStarts(content);
        var reader = new Utf8JsonReader(utf8Bytes, JsoncReaderOptions);

        JsonStringLiteralLocation? lastMatch = null;
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                var isTargetSection = reader.ValueTextEquals(sectionName);
                if (!reader.Read())
                {
                    break;
                }

                if (!isTargetSection)
                {
                    reader.Skip();
                    continue;
                }

                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    lastMatch = TryFindStringPropertyInSection(
                        ref reader,
                        propertyName,
                        utf8Bytes,
                        lineStarts,
                        charOffset,
                        lastMatch);
                    continue;
                }

                // Match ConfigurationMerger semantics: a null section is ignored, while a
                // non-null non-object section replaces the entire section.
                if (reader.TokenType != JsonTokenType.Null)
                {
                    lastMatch = null;
                }

                reader.Skip();
            }

            // Ensure there is no invalid trailing content after the root object.
            if (reader.Read())
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }

        return lastMatch;
    }

    private static JsonStringLiteralLocation? TryFindStringPropertyInSection(
        ref Utf8JsonReader reader,
        string propertyName,
        byte[] utf8Bytes,
        ImmutableArray<int> lineStarts,
        int charOffset,
        JsonStringLiteralLocation? lastMatch)
    {
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            var isTargetProperty = reader.ValueTextEquals(propertyName);
            if (!reader.Read())
            {
                break;
            }

            if (!isTargetProperty)
            {
                reader.Skip();
                continue;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                lastMatch = CreateLocation(ref reader, utf8Bytes, lineStarts, charOffset);
                continue;
            }

            // Match ConfigurationMerger semantics: null values are ignored, while
            // non-null non-string values replace any earlier string value.
            if (reader.TokenType != JsonTokenType.Null)
            {
                lastMatch = null;
            }

            reader.Skip();
        }

        return lastMatch;
    }

    private static JsonStringLiteralLocation CreateLocation(
        ref Utf8JsonReader reader,
        byte[] utf8Bytes,
        ImmutableArray<int> lineStarts,
        int charOffset)
    {
        var tokenStart = (int)reader.TokenStartIndex;
        var position = charOffset + Encoding.UTF8.GetCharCount(utf8Bytes, 0, tokenStart);
        var length = Encoding.UTF8.GetCharCount(utf8Bytes, tokenStart, (int)reader.BytesConsumed - tokenStart);
        var (line, column) = TextCoordinateConverter.GetPosition(lineStarts, position);
        var value = reader.GetString() ?? string.Empty;

        return new JsonStringLiteralLocation(value, new TextSpan(position, length), line + 1, column + 1);
    }
}
