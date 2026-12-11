param storageAccountName string
param location string = resourceGroup().location
param existingRgName string = 'other-rg'

resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    accessTier: 'Hot'
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2022-09-01' = {
  parent: sa
  name: 'default'
}

resource container 'Microsoft.Storage/storageAccounts/blobServices/containers@2022-09-01' = {
  parent: blobService
  name: 'logs'
}

resource existingKv 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
  name: 'my-existing-kv'
}

resource scopedExistingKv 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
  scope: resourceGroup(existingRgName)
  name: 'other-kv'
}

resource lockOnExisting 'Microsoft.Authorization/locks@2020-05-01' = {
  scope: existingKv
  name: 'DontDelete'
  properties: {
    level: 'CanNotDelete'
  }
}

output blobEndpoint string = sa.properties.primaryEndpoints.blob
output saKind string = sa.kind
output existingKvUri string = scopedExistingKv.properties.vaultUri
@secure()
output saKey string = sa.listKeys('2022-09-01').keys[0].value

