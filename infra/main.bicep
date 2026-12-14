targetScope = 'resourceGroup'

@description('Review the resource plan before deploying. This template can create paid resources.')
param location string = 'centralindia'
param webAppName string = 'plantops-demo-ashutosh-1128'
param planName string = 'ASP-rgplantopsdemo-8c35'
param sqlServerName string = 'plantops-sql-ashutosh-1128'
param databaseName string = 'PlantOps'
@description('Existing Microsoft Entra user object ID for schema administration, not the web app identity.')
param sqlAdminObjectId string
param sqlAdminLogin string
param enableRuntimeSqlAccess bool = true
@description('Creates usage-billed monitoring resources when true. Requires separate cost approval.')
param enableMonitoring bool = false
param workspaceName string = '${webAppName}-logs'
param insightsName string = '${webAppName}-insights'
@minValue(1)
param monitoringDailyCapGb int = 1
@secure()
param webhookEndpoint string = ''

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: planName
  location: location
  kind: 'linux'
  sku: { name: 'B1', tier: 'Basic', capacity: 1 }
  properties: { reserved: true }
}
resource app 'Microsoft.Web/sites@2023-12-01' = {
  name: webAppName
  location: location
  kind: 'app,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    clientAffinityEnabled: false
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet PlantOps.Api.dll'
      alwaysOn: true
      minTlsVersion: '1.2'
      scmMinTlsVersion: '1.2'
      ftpsState: 'Disabled'
      healthCheckPath: '/health/ready'
    }
  }
}
resource scmPolicy 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2023-12-01' = {
  parent: app
  name: 'scm'
  properties: { allow: false }
}
resource ftpPolicy 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2023-12-01' = {
  parent: app
  name: 'ftp'
  properties: { allow: false }
}
resource sql 'Microsoft.Sql/servers@2023-08-01' = {
  name: sqlServerName
  location: location
  properties: {
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: enableRuntimeSqlAccess ? 'Enabled' : 'Disabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      principalType: 'User'
      login: sqlAdminLogin
      sid: sqlAdminObjectId
      tenantId: tenant().tenantId
      azureADOnlyAuthentication: true
    }
  }
}
resource database 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: sql
  name: databaseName
  location: location
  sku: { name: 'Basic', tier: 'Basic', capacity: 5 }
  properties: {
    maxSizeBytes: 2147483648
    requestedBackupStorageRedundancy: 'Local'
    zoneRedundant: false
    collation: 'SQL_Latin1_General_CP1_CI_AS'
  }
}
module network './modules/sql-network.bicep' = if (enableRuntimeSqlAccess) {
  name: 'plantops-runtime-sql-network'
  params: {
    serverName: sql.name
    outboundIps: split(app.properties.outboundIpAddresses, ',')
  }
}
module monitoring './modules/monitoring.bicep' = if (enableMonitoring) {
  name: 'plantops-monitoring'
  params: { location: location, workspaceName: workspaceName, insightsName: insightsName, dailyCapGb: monitoringDailyCapGb }
}
resource settings 'Microsoft.Web/sites/config@2023-12-01' = {
  parent: app
  name: 'appsettings'
  properties: union({
    ASPNETCORE_ENVIRONMENT: 'Production'
    DOTNET_ENVIRONMENT: 'Production'
    ASPNETCORE_URLS: 'http://0.0.0.0:8080'
    ASPNETCORE_FORWARDEDHEADERS_ENABLED: 'true'
    ASPNETCORE_HTTPS_PORT: '443'
    AllowedHosts: app.properties.defaultHostName
    ConnectionStrings__PlantOps: 'Server=tcp:${sql.name}.${environment().suffixes.sqlServerHostname},1433;Database=${database.name};Authentication=Active Directory Managed Identity;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30'
    DataProtection__KeyPath: '/home/plantops/keys'
    Simulator__Enabled: 'true'
    Simulator__IntervalSeconds: '5'
    Notifications__Enabled: string(!empty(webhookEndpoint))
    Notifications__Endpoint: webhookEndpoint
    Notifications__AllowInsecureLoopback: 'false'
    Monitoring__Enabled: string(enableMonitoring)
    Monitoring__SamplingRatio: '0.1'
    WEBSITE_RUN_FROM_PACKAGE: '1'
    SCM_DO_BUILD_DURING_DEPLOYMENT: 'false'
    'Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command': 'Warning'
  }, enableMonitoring ? {
    // The matching condition guards this secure reference when the module is absent.
    #disable-next-line BCP318
    APPLICATIONINSIGHTS_CONNECTION_STRING: monitoring.outputs.connectionString
  } : {})
}

output webUrl string = 'https://${app.properties.defaultHostName}'
output appPrincipalObjectId string = app.identity.principalId
output sqlHost string = sql.properties.fullyQualifiedDomainName
output monitoringConfigured bool = enableMonitoring
// Database schema, the DML-only SQL user and demo credentials are separate operator bootstrap steps.
