param deploy bool = false

resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = if (deploy) {
  name: 'mysa'
  location: 'westus'
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
}

module m 'mod.bicep' = if (deploy) {
  params: {}
}

output saEndpoint string? = sa.?properties.?primaryEndpoints.?blob
output saKind string? = sa.?kind
output modVal string? = m.?outputs.?val
@secure()
output modSec string? = m.?outputs.?sec
