param tupleParam [string, int] = [
  'hello'
  42
]

@allowed([
  'large'
  'medium'
  'small'
])
param unionParam string = 'medium'
param nullableParam string?
param arrayParam string[] = [
  'a'
  'b'
]
param objectParam {
  enabled: bool
  count: int?
} = {
  enabled: true
}
param storageSku resourceInput<'Microsoft.Storage/storageAccounts@2022-09-01'>.sku = {
  name: 'Standard_LRS'
}

output tupleOut [string, int] = tupleParam
output unionOut 'large' | 'medium' | 'small' = unionParam
output nullableOut string? = nullableParam
output arrayOut string[] = arrayParam
output objectOut {
  enabled: bool
  count: int?
} = objectParam
output skuOut resourceInput<'Microsoft.Storage/storageAccounts@2022-09-01'>.sku = storageSku

