param storageAccountName string
param location string = resourceGroup().location

resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'

  resource blobService 'blobServices' = {
    name: 'default'

    resource container 'containers' = {
      name: 'logs'
    }
  }
}

output containerId string = sa::blobService::container.id
output blobDeleteRetention bool = sa::blobService.properties.deleteRetentionPolicy.enabled
