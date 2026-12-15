type endpointConfig = {
  host: string
  port: int
}

@export()
func formatEndpoint(cfg endpointConfig) string => 'https://${cfg.host}:${cfg.port}'

func countPorts(items int[]) int => length(items)

@export()
var defaultHost string = 'example.com'
@export()
var defaultEndpoint endpointConfig = {
  host: defaultHost
  port: 443
}
var ports = [
  80
  443
]

output url string = formatEndpoint(defaultEndpoint)
output portCount int = countPorts(ports)

