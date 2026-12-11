extension kubernetes with {
  kubeConfig: kubeConfig
  namespace: 'default'
}

@secure()
param kubeConfig string

var appName = 'my-app'

@description('Backend deployment')
resource deploy 'apps/Deployment@v1' = {
  metadata: {
    name: appName
  }
  spec: {
    replicas: 1
    selector: {
      matchLabels: {
        app: appName
      }
    }
    template: {
      metadata: {
        labels: {
          app: appName
        }
      }
      spec: {
        containers: [
          {
            name: appName
            image: 'nginx:latest'
          }
        ]
      }
    }
  }
}

resource svc 'core/Service@v1' = {
  metadata: {
    name: appName
  }
  spec: {
    type: 'ClusterIP'
    ports: [
      {
        port: 80
      }
    ]
    selector: {
      app: appName
    }
  }
  dependsOn: [
    deploy
  ]
}

