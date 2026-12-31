param deployAutomationModules string
param automationAccountName string
param location string

var automationModules = {
  modules: [
    {
      Name: 'foo'
      url: 'https://foo.com'
    }
  ]
}

resource automationAccount 'Microsoft.Automation/automationAccounts@2015-10-31' = {
  name: automationAccountName
  location: location
}

resource automationAccountName_automationModules_modules 'Microsoft.Automation/automationAccounts/modules@2015-10-31' = [
  for i in range(0, length(automationModules.modules)): if (deployAutomationModules == 'true') {
    name: '${automationAccountName}/${automationModules.modules[i].Name}'
//@[10:73) [use-parent-property (Warning)] Resource "automationAccountName_automationModules_modules" has its name formatted as a child of resource "automationAccount". The syntax can be simplified by using the parent property. (bicep core linter https://aka.ms/bicep/linter-diagnostics#use-parent-property) |'${automationAccountName}/${automationModules.modules[i].Name}'|
    location: location
    properties: {
      contentLink: {
        uri: automationModules.modules[i].url
      }
    }
    dependsOn: [
      automationAccount
    ]
  }
]

