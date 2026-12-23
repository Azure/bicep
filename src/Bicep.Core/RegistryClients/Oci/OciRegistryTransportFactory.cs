// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.Oci.Oras;

namespace Bicep.Core.RegistryClients.Oci;

public class OciRegistryTransportFactory : IOciRegistryTransportFactory
{
    private readonly OrasOciRegistryTransport transport;
    private readonly AzureContainerRegistryManager azureManager;

    public OciRegistryTransportFactory(OrasOciRegistryTransport transport, AzureContainerRegistryManager azureManager)
    {
        this.transport = transport;
        this.azureManager = azureManager;
    }

    public IOciRegistryTransport GetTransport(string registry, bool useOrasSdk) => useOrasSdk ? transport : azureManager;

    public IRegistrySession CreateSession(IBicepCloudConfiguration cloud, string registry, string repository, bool useOrasSdk) =>
        useOrasSdk
            ? transport.CreateSession(cloud, registry, repository)
            : new AcrRegistrySession(azureManager, cloud);
}
