// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.Dependencies;

public interface ICliReleaseProvider
{
    Task<CliReleaseLookupResult> ListReleasesAsync(CancellationToken cancellationToken);

    Task<bool> ReleaseExistsAsync(string version, CancellationToken cancellationToken);
}
