// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;

namespace Bicep.Core.Dependencies;

public interface IArtifactVersionProvider
{
    Task<ArtifactVersionLookupResult> ListVersionsAsync(
        IBicepCloudConfiguration cloud,
        string registry,
        string repository,
        bool useOrasSdk,
        string? minComparableVersion,
        CancellationToken cancellationToken,
        bool includePublishedAt = true,
        bool includeNonComparableTags = false);
}
