@description('A sealed configuration object')
@export()
@sealed()
type config = {
  @description('The resource name')
  @minLength(3)
  @maxLength(20)
  name: string
  @minValue(1)
  count: int
  tags: {
    *: string
  }
  optionalNote: string?
}

type env = 'dev' | 'prod' | 'staging'

type pair = [
  @description('First element')
  string
  @description('Second element')
  int
]

type configName = config.name
//@[5:15) [no-unused-types (Warning)] Type "configName" is declared but never used. (bicep core linter https://aka.ms/bicep/linter-diagnostics#no-unused-types) |configName|

type firstOfPair = pair[0]
//@[5:16) [no-unused-types (Warning)] Type "firstOfPair" is declared but never used. (bicep core linter https://aka.ms/bicep/linter-diagnostics#no-unused-types) |firstOfPair|

type tagValue = config.tags.*
//@[5:13) [no-unused-types (Warning)] Type "tagValue" is declared but never used. (bicep core linter https://aka.ms/bicep/linter-diagnostics#no-unused-types) |tagValue|

@discriminator('kind')
type shape =
  | {
    kind: 'circle'
    radius: int
  }
  | {
    kind: 'rect'
    width: int
    height: int
  }

type bool = string
//@[5:09) [no-unused-types (Warning)] Type "bool" is declared but never used. (bicep core linter https://aka.ms/bicep/linter-diagnostics#no-unused-types) |bool|

func formatEnv(e env) string => 'env-${e}'

param environment env = 'dev'
param cfg config
param myShape shape
param inlineParam {
  enabled: sys.bool
  items: string[]
} = {
  enabled: true
  items: [
    'a'
    'b'
  ]
}

output envFormatted string = formatEnv(environment)
output cfgOut config = cfg
output shapeOut shape = myShape
output enabledOut sys.bool = inlineParam.enabled

