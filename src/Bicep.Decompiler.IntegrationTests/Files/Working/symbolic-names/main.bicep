param storageAccountName string
param containerName string = 'logs'
param location string = resourceGroup().location
param storageNames array = [
  'sa1'
  'sa2'
]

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

resource sa_blobService 'Microsoft.Storage/storageAccounts/blobServices@2022-09-01' = {
  parent: sa
  name: 'default'
}

resource sa_blobService_container 'Microsoft.Storage/storageAccounts/blobServices/containers@2022-09-01' = {
  name: '${sa.name}/default/${containerName}'
  dependsOn: [
    sa_blobService
  ]
}

resource existingKv 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
  name: 'my-existing-kv'
}

resource scopedExistingKv 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
//@[9:25) [no-unused-existing-resources (Warning)] Existing resource "scopedExistingKv" is declared but never used. (bicep core linter https://aka.ms/bicep/linter-diagnostics#no-unused-existing-resources) |scopedExistingKv|
  scope: resourceGroup('00000000-0000-0000-0000-000000000000', 'other-rg')
  name: 'other-kv'
}

resource lockOnExisting 'Microsoft.Authorization/locks@2020-05-01' = {
  scope: existingKv
  name: 'DontDelete'
  properties: {
    level: 'CanNotDelete'
  }
}

resource loopedStorage 'Microsoft.Storage/storageAccounts@2022-09-01' = [
  for item in storageNames: {
    name: item
    location: location
    sku: {
      name: 'Standard_LRS'
    }
    kind: 'StorageV2'
  }
]

resource dependentLoop 'Microsoft.Storage/storageAccounts/blobServices@2022-09-01' = [
  for (item, i) in storageNames: {
    name: '${item}/default'
    dependsOn: [
      loopedStorage[i]
    ]
  }
]

resource afterFirstLooped 'Microsoft.Storage/storageAccounts@2022-09-01' = {
  name: 'afterfirst'
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  dependsOn: [
    loopedStorage[0]
    sa
  ]
}

module myMod './nested_myMod.bicep' = {
  params: {
    storageEndpoint: sa.properties.primaryEndpoints.blob
  }
}

output blobEndpoint string = sa.properties.primaryEndpoints.blob
output saFullKind string = sa.kind
@secure()
output saKey string = sa.listKeys('2022-09-01').keys[0].value
output firstLoopedEndpoint string = loopedStorage[0].properties.primaryEndpoints.blob
output modOutput string = myMod.outputs.endpointOut
@secure()
output modSecretOutput string = myMod.outputs.secretOut

