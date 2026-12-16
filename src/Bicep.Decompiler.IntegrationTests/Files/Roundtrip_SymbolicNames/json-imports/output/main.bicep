import { person, greet, greetingPrefix } from './shared.bicep'

param user person

output greeting string = greet(user.name)
output prefix string = greetingPrefix

