param storageAccountName string
param otherRgName string = 'other-rg'
param otherSubId string = '00000000-0000-0000-0000-000000000000'
param vaultNames array = [
  'kv1'
  'kv2'
]

resource existingSa 'Microsoft.Storage/storageAccounts@2022-09-01' existing = {
  name: storageAccountName
}

resource existingBlobService 'Microsoft.Storage/storageAccounts/blobServices@2022-09-01' existing = {
  parent: existingSa
  name: 'default'
}

resource newContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2022-09-01' = {
  parent: existingBlobService
  name: 'logs'
}

resource existingRg 'Microsoft.Resources/resourceGroups@2022-09-01' existing = {
  scope: subscription(otherSubId)
  name: otherRgName
}

resource existingKvInOtherRg 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
  scope: resourceGroup(otherSubId, otherRgName)
  name: 'shared-kv'
  dependsOn: [
    existingRg
  ]
}

@nullIfNotFound()
resource optionalSa 'Microsoft.Storage/storageAccounts@2022-09-01' existing = {
  name: 'optional-sa'
}

resource existingVaults 'Microsoft.KeyVault/vaults@2022-07-01' existing = [
  for item in vaultNames: {
    name: item
  }
]

resource lockOnExisting 'Microsoft.Authorization/locks@2020-05-01' = {
  scope: existingSa
  name: 'DontDelete'
  properties: {
    level: 'CanNotDelete'
  }
}

output saBlobEndpoint string = existingSa.properties.primaryEndpoints.blob
output kvUri string = existingKvInOtherRg.properties.vaultUri
output optionalSaId string? = optionalSa.id
output firstVaultUri string = existingVaults[0].properties.vaultUri
@secure()
output saKey string = existingSa.listKeys('2022-09-01').keys[0].value

