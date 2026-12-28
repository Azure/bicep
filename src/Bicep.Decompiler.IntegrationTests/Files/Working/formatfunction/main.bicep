param greeting string
param number int
param customFormat string

resource id_0_D3_number 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: format('id{0:D3}', number)
  location: resourceGroup().location
}

resource other 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'other'
  location: resourceGroup().location
  dependsOn: [
    id_0_D3_number
  ]
}

output formatSpecifier string = format('{0}, {1}. Formatted number: {2:N0}', greeting, 'User', number)
output alignment string = format('{0,5}|{1,-10:N2}|', greeting, number)
output dollarPrefix string = format('\${0:N2}', number)
output nestedInConcat string = '${greeting}-${format('{0:D3}',number)}'
output nestedInFormat string = '${greeting}-${format('{0:D3}',number)}'
output formatArguments string = format('{0:D3}-{1}', number, 'a${greeting}')
output nonLiteralFormatString string = format(customFormat, greeting)
output escapedBraces string = '{0} is ${greeting}'
output noHoles string = '{no holes}'

