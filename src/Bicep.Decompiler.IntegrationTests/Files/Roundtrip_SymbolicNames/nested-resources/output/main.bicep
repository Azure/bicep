param storageAccountName string
param location string = resourceGroup().location

resource sa_blobService_container 'Microsoft.Storage/storageAccounts/blobServices/containers@2022-09-01' = {
  parent: sa_blobService
  name: 'logs'
}

resource sa_blobService 'Microsoft.Storage/storageAccounts/blobServices@2022-09-01' = {
  parent: sa
  name: 'default'
}

resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
}

output containerId string = sa_blobService_container.id
output blobDeleteRetention bool = sa_blobService.properties.deleteRetentionPolicy.enabled

