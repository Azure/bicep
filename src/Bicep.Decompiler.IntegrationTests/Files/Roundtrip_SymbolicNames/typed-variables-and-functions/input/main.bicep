type endpointConfig = {
  host: string
  port: int
}

@export()
var defaultHost string = 'example.com'

@export()
var defaultEndpoint endpointConfig = {
  host: defaultHost
  port: 443
}

var ports int[] = [80, 443]

@export()
func formatEndpoint(cfg endpointConfig) string => 'https://${cfg.host}:${cfg.port}'

func countPorts(items int[]) int => length(items)

output url string = formatEndpoint(defaultEndpoint)
output portCount int = countPorts(ports)
