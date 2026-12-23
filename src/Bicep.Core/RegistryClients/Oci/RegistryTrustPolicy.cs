// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Configuration;

namespace Bicep.Core.RegistryClients.Oci
{
    public sealed class RegistryTrustPolicy(BicepEnvironmentSettings settings)
    {
        private static readonly ImmutableArray<string> AcrRegistries =
        [
            "*.azurecr.io",
            "*.azurecr.cn",
            "*.azurecr.us",
        ];

        /// <summary>
        /// Built-in trusted registries. Hardcoded — users cannot remove these.
        /// Wildcard entries use the form "*.suffix" meaning any subdomain of that suffix.
        /// Exact entries match only the specified hostname.
        /// </summary>
        private static readonly ImmutableArray<string> BuiltInTrustedRegistries =
        [
            .. AcrRegistries,
            "mcr.microsoft.com",
            "mcr.azure.cn",
            "ghcr.io",
        ];

        /// <summary>
        /// Returns true if <paramref name="registryHostname"/> is trusted by the built-in list
        /// or the user-supplied list.
        /// </summary>
        public bool IsRegistryTrusted(string registryHostname) =>
            Normalize(registryHostname) is { } host &&
            (IsMatchedByAny(host, BuiltInTrustedRegistries) || IsMatchedByAny(host, settings.TrustedRegistries));

        public bool CanUseAzureCredentials(string registryHostname) =>
            Normalize(registryHostname) is { } host && IsMatchedByAny(host, AcrRegistries);

        // ── Helpers ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Normalizes a registry hostname for comparison.
        /// Returns null if the input looks like a URL or path (not a bare hostname).
        /// </summary>
        private static string? Normalize(string hostname)
        {
            // Reject URL forms
            if (hostname.Contains("://") || hostname.Contains('@'))
            {
                return null;
            }

            // Reject paths
            if (hostname.Contains('/'))
            {
                return null;
            }

            string normalized;

            // Handle IPv6 addresses in bracket notation: "[::1]" or "[::1]:5000"
            if (hostname.StartsWith('['))
            {
                var closingBracket = hostname.IndexOf(']');
                if (closingBracket < 0)
                {
                    return null; // malformed IPv6
                }
                // Everything up to and including the closing bracket is the address
                normalized = hostname[..(closingBracket + 1)];
            }
            else
            {
                // Strip port (e.g. "contoso.azurecr.io:443" → "contoso.azurecr.io")
                // This allows registry references like "localhost:5000" to be evaluated by their host
                var colonIndex = hostname.IndexOf(':');
                normalized = colonIndex >= 0 ? hostname[..colonIndex] : hostname;
            }

            // Strip trailing dot (FQDN normalization)
            if (normalized.EndsWith('.'))
            {
                normalized = normalized[..^1];
            }

            return normalized.ToLowerInvariant();
        }

        private static bool IsMatchedByAny(string normalizedHostname, ImmutableArray<string> patterns)
        {
            foreach (var pattern in patterns)
            {
                if (IsMatch(normalizedHostname, pattern))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsMatch(string normalizedHostname, string pattern)
        {
            if (pattern.StartsWith("*."))
            {
                // Constrained wildcard: *.azurecr.io → suffix ".azurecr.io"
                var suffix = pattern[1..]; // keep the leading dot: ".azurecr.io"
                return normalizedHostname.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                       normalizedHostname.Length > suffix.Length;
            }

            // Exact match (case-insensitive)
            return string.Equals(normalizedHostname, pattern, StringComparison.OrdinalIgnoreCase);
        }
    }
}
