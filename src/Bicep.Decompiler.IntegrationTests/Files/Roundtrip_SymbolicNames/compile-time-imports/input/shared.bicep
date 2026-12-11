@export()
var greetingPrefix = 'Hello'

@export()
type person = {
  name: string
  age: int?
}

@export()
func greet(name string) string => '${greetingPrefix}, ${name}!'
