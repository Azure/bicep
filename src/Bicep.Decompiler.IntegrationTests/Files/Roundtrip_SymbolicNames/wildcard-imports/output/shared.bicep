@export()
type environment = 'dev' | 'prod'

@export()
func buildLabel(env environment, app string) string => '${app}-${env}'

@export()
var defaultApp = 'myapp'

