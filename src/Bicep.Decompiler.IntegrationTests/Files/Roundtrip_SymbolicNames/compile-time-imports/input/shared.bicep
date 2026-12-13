@export()
var greetingPrefix = 'Hello'

@export()
type person = {
  name: string
  age: int?
  '$ref': {
    target: string
  }?
}

@export()
func greet(name string) string => '${greetingPrefix}, ${name}!'
