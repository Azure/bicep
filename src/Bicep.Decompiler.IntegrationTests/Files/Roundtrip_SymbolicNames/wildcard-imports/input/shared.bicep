@export()
type environment = 'dev' | 'prod'

@export()
var defaultApp = 'myapp'

@export()
func buildLabel(env environment, app string) string => '${app}-${env}'
