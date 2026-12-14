param serverName string
param outboundIps array

resource server 'Microsoft.Sql/servers@2023-08-01' existing = { name: serverName }
resource rules 'Microsoft.Sql/servers/firewallRules@2023-08-01' = [for (ip, i) in outboundIps: {
  parent: server
  name: 'plantops-app-${i + 1}'
  properties: { startIpAddress: ip, endIpAddress: ip }
}]
