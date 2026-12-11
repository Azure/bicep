param names string[] = ['first', 'second']

module mods 'mod.bicep' = [for name in names: {
  params: {
    inputName: name
  }
}]

output firstResult string = mods[0].outputs.result
@secure()
output secondSecret string = mods[1].outputs.secretResult
