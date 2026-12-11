param inputName string

output result string = 'hello-${inputName}'
@secure()
output secretResult string = 'secret-${inputName}'

