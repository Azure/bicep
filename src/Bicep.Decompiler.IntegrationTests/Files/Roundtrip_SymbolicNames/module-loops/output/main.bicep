param names string[] = [
  'first'
  'second'
]

module mods './nested_mods.bicep' = [
  for (item, i) in names: {
    name: 'mods-${i}-${uniqueString('mods',deployment().name)}'
    params: {
      inputName: item
    }
  }
]

output firstResult string = mods[0].outputs.result
@secure()
output secondSecret string = mods[1].outputs.secretResult

