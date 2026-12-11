param storageNames array = [
  'sa1'
  'sa2'
]
param location string = resourceGroup().location
param deployExtra bool = true

@batchSize(2)
resource sas 'Microsoft.Storage/storageAccounts@2022-09-01' = [
  for item in storageNames: {
    name: item
    location: location
    sku: {
      name: 'Standard_LRS'
    }
    kind: 'StorageV2'
  }
]

resource blobServices 'Microsoft.Storage/storageAccounts/blobServices@2022-09-01' = [
  for (item, i) in storageNames: {
    name: '${item}/default'
    dependsOn: [
      sas[i]
    ]
  }
]

resource conditionalSa 'Microsoft.Storage/storageAccounts@2022-09-01' = if (deployExtra) {
  name: 'extrasa'
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  dependsOn: [
    sas[0]
  ]
}

output allKinds array = map(sas, s => s.kind)
output firstEndpoint string = sas[0].properties.primaryEndpoints.blob

