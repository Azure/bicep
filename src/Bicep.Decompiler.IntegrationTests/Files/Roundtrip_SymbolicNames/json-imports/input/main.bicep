import { greetingPrefix, person, greet } from 'shared.json'

param user person

output greeting string = greet(user.name)
output prefix string = greetingPrefix
