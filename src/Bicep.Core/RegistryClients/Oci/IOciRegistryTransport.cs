// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Bicep.Core.Configuration;

namespace Bicep.Core.RegistryClients.Oci;

public interface IOciRegistryTransport
{
    Task<string[]> GetRepositoryNamesAsync(CloudConfiguration cloud, string registry, int maxResults, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetRepositoryTagsAsync(CloudConfiguration cloud, string registry, string repository, CancellationToken cancellationToken = default);

    Task<OciArtifactPayload> PullArtifactAsync(CloudConfiguration cloud, IOciArtifactAddressComponents artifactReference, CancellationToken cancellationToken = default);

    Task PushArtifactAsync(
        CloudConfiguration cloud,
        IOciArtifactReference artifactReference,
        OciArtifactPayload payload,
        CancellationToken cancellationToken = default);
}
