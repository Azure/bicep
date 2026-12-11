param deploy bool = false

resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = if (deploy) {
  name: 'mysa'
  location: 'westus'
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
}

module m './nested_m.bicep' = if (deploy) {
  name: 'm-${uniqueString('m',deployment().name)}'
  params: {}
}

output saEndpoint string? = (deploy ? sa : null).?properties.?primaryEndpoints.?blob
output saKind string? = (deploy ? sa : null).?kind
output modVal string? = m.?outputs.?val
@secure()
output modSec string? = m.?outputs.?sec

