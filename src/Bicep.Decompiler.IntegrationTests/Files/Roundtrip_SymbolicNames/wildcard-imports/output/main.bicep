import * as shared from './shared.bicep'

param env shared.environment = 'dev'

output label string = shared.buildLabel(env, shared.defaultApp)

