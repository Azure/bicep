@export()
@description('A sealed configuration object')
@sealed()
type config = {
  @minLength(3)
  @maxLength(20)
  @description('The resource name')
  name: string

  @minValue(1)
  count: int

  tags: {
    *: string
  }

  optionalNote: string?
}

type env = 'dev' | 'staging' | 'prod'

type pair = [
  @description('First element')
  string
  @description('Second element')
  int
]

type configName = config.name
type firstOfPair = pair[0]
type tagValue = config.tags.*

@discriminator('kind')
type shape = {
  kind: 'circle'
  radius: int
} | {
  kind: 'rect'
  width: int
  height: int
}

type bool = string

param environment env = 'dev'
param cfg config
param myShape shape
param inlineParam {
  enabled: sys.bool
  items: string[]
} = {
  enabled: true
  items: ['a', 'b']
}

func formatEnv(e env) string => 'env-${e}'

output envFormatted string = formatEnv(environment)
output cfgOut config = cfg
output shapeOut shape = myShape
output enabledOut sys.bool = inlineParam.enabled
