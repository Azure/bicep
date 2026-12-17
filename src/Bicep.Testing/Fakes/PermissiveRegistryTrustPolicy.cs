// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.RegistryClients.Oci;

namespace Bicep.Testing.Fakes;

public sealed class PermissiveRegistryTrustPolicy : IRegistryTrustPolicy
{
    public bool IsRegistryTrusted(string registryHostname) => true;
}
