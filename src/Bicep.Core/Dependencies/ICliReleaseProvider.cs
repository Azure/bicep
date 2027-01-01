// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.Dependencies;

public interface ICliReleaseProvider
{
    Task<CliReleaseLookupResult> ListReleasesAsync(CancellationToken cancellationToken);

    Task<CliReleaseExistenceResult> ReleaseExistsAsync(string version, CancellationToken cancellationToken);
}
