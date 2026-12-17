// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.RegistryClients.Oci;

public interface IRegistryTrustPolicy
{
    bool IsRegistryTrusted(string registryHostname);
}
