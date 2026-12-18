resource sa 'Microsoft.Storage/storageAccounts@2022-09-01' = {
  name: 'mysa'
  location: 'westus'
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    accessTier: (this.exists() ? (this.existingResource().?properties.?accessTier ?? 'Hot') : 'Cool')
  }
}

