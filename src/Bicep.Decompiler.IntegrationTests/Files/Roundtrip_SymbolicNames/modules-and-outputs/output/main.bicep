param location string = resourceGroup().location

@onlyIfNotExists()
@retryOn([
  'Conflict'
  'TooManyRequests'
])
resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = {
  name: 'mysa1'
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
}

@nullIfNotFound()
resource optionalSa 'Microsoft.Storage/storageAccounts@2022-09-01' existing = {
  name: 'maynotexist'
}

module childMod './nested_childMod.bicep' = {
  name: 'childMod-${uniqueString('childMod',deployment().name)}'
  params: {
    endpoint: sa.properties.primaryEndpoints.blob
  }
}

output modEndpoint string = childMod.outputs.endpointOut
@secure()
output modSecret string = childMod.outputs.secretOut
output optionalSaId string? = optionalSa.id

