import { environment, buildLabel, defaultApp } from './shared.bicep'

param env environment = 'dev'

output label string = buildLabel(env, defaultApp)

