// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Emit
{
    /// <summary>
    /// A content-addressed store of nested module templates shared across all levels of a compilation.
    /// Identical template bodies are stored once (deduplicated by SHA-256 content hash) and assigned a
    /// compact sequential string ID referenced via <c>templateLink.artifactId</c>.
    /// </summary>
    public sealed class TemplateArtifactStore
    {
        public sealed record ArtifactEntry(
            string Id,
            JToken Content,
            PositionTrackingJsonTextWriter? TrackingJsonWriter);

        private readonly Dictionary<string, ArtifactEntry> entriesByDigest = new(StringComparer.Ordinal);
        private readonly List<ArtifactEntry> entries = [];

        public string Add(JToken content, PositionTrackingJsonTextWriter? trackingJsonWriter = null)
        {
            // Serialize without indentation and hash the UTF-8 bytes so that byte-identical templates
            // always produce the same digest regardless of platform line endings.
            var serialized = content.ToString(Formatting.None);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized)));

            if (entriesByDigest.TryGetValue(digest, out var existing))
            {
                return existing.Id;
            }

            var id = entries.Count.ToString(CultureInfo.InvariantCulture);
            var entry = new ArtifactEntry(id, content, trackingJsonWriter);
            entriesByDigest.Add(digest, entry);
            entries.Add(entry);

            return id;
        }

        public bool IsEmpty => entries.Count == 0;

        public IReadOnlyList<ArtifactEntry> Entries => entries;
    }
}
