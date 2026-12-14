# Deploy only to the explicitly approved existing demo resources. No paid services are created.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$azureScript = Join-Path $PSScriptRoot 'azure.ps1'
$resourceGroup = 'rg-plantops-demo'
$webApp = 'plantops-demo-ashutosh-1128'
$sqlServer = 'plantops-sql-ashutosh-1128'
$subscription = '916526f9-5519-4b20-9d43-d578644fa158'
$cloudFolder = Join-Path $projectRoot '.local\azure'
[IO.Directory]::CreateDirectory($cloudFolder) | Out-Null
$encoding = New-Object Text.UTF8Encoding($false)
function Invoke-Azure {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $azureScript @args
    if ($LASTEXITCODE -ne 0) { throw 'An Azure command failed. No automatic resource deletion was performed.' }
}
function Save-PrivateJson($path, $value) { [IO.File]::WriteAllText($path, ($value | ConvertTo-Json -Depth 20), $encoding) }

Push-Location $projectRoot
try {
    $account = Invoke-Azure account show --output json | ConvertFrom-Json
    if ($account.id -ne $subscription -or $account.tenantId -ne '57cb7c00-f23e-497e-909f-741d02b88168') { throw 'Select the approved Azure subscription before deployment.' }
    $app = Invoke-Azure webapp show --resource-group $resourceGroup --name $webApp --output json | ConvertFrom-Json
    if ($app.location -ne 'Central India' -and $app.location -ne 'centralindia') { throw 'Unexpected app region.' }
    if (-not $app.identity.principalId) { throw 'Enable the approved app system-assigned identity before deployment.' }
    $servicePrincipal = Invoke-Azure ad sp show --id $app.identity.principalId --output json | ConvertFrom-Json
    if ($servicePrincipal.id -ne $app.identity.principalId -or -not $servicePrincipal.appId) { throw 'Cannot verify the app identity client ID.' }
    $plan = Invoke-Azure appservice plan show --resource-group $resourceGroup --name ASP-rgplantopsdemo-8c35 --output json | ConvertFrom-Json
    if ($plan.sku.name -ne 'B1' -or $plan.sku.capacity -ne 1) { throw 'Unexpected hosting plan size; review costs before continuing.' }
    $database = Invoke-Azure sql db show --resource-group $resourceGroup --server $sqlServer --name PlantOps --output json | ConvertFrom-Json
    if ($database.sku.tier -ne 'Basic') { throw 'Unexpected database tier; review costs before continuing.' }
    $archive = Join-Path $projectRoot '.local\plantops-azure.zip'
    if (-not (Test-Path -LiteralPath $archive)) { throw 'Run package-azure.ps1 and test-azure-package.ps1 first.' }
    $clientIp = ([string](Invoke-RestMethod 'https://api.ipify.org')).Trim()
    $parsedIp = $null
    if (-not [Net.IPAddress]::TryParse($clientIp, [ref]$parsedIp) -or $parsedIp.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork) { throw 'Could not determine the setup client IPv4 address.' }
    $appIps = @($app.outboundIpAddresses.Split(',') | Sort-Object -Unique)
    $rules = @()
    $index = 0
    foreach ($ip in $appIps) {
        $index++
        $parsedIp = $null
        if (-not [Net.IPAddress]::TryParse($ip, [ref]$parsedIp)) { throw 'Unexpected app outbound IP.' }
        $rules += @{type='Microsoft.Sql/servers/firewallRules'; apiVersion='2023-08-01'; name="$sqlServer/plantops-app-$index"; properties=@{startIpAddress=$ip;endIpAddress=$ip}}
    }
    $setupRule = 'plantops-temporary-schema-setup'
    $rules += @{type='Microsoft.Sql/servers/firewallRules';apiVersion='2023-08-01';name="$sqlServer/$setupRule";properties=@{startIpAddress=$clientIp;endIpAddress=$clientIp}}
    $networkFile = Join-Path $cloudFolder 'sql-firewall.json'
    Save-PrivateJson $networkFile @{'$schema'='https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#';contentVersion='1.0.0.0';resources=$rules}
    Write-Output 'Enabling SQL access for specific app outbound IPs and one temporary setup address.'
    Invoke-Azure sql server update --resource-group $resourceGroup --name $sqlServer --enable-public-network true --output none
    Invoke-Azure deployment group create --resource-group $resourceGroup --name plantops-scoped-sql-access --template-file $networkFile --mode Incremental --output none

    $tokenFile = Join-Path $cloudFolder 'setup-sql-token.txt'
    $environmentNames = @('PLANTOPS_AZURE_SETUP','PLANTOPS_AZURE_APP_PRINCIPAL_ID','PLANTOPS_AZURE_APP_CLIENT_ID','PLANTOPS_AZURE_SQL_TOKEN_FILE','PLANTOPS_AZURE_PRIVATE_OUTPUT','PLANTOPS_OPERATOR_PASSWORD','PLANTOPS_SUPERVISOR_PASSWORD')
    $previous = @{}
    foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
    try {
        $secretFile = Join-Path $cloudFolder 'bootstrap-secrets.json'
        if (-not (Test-Path -LiteralPath $secretFile)) {
            $secret = @{}
            foreach ($role in @('operator','supervisor')) {
                $bytes = New-Object byte[] 24
                $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
                try { $generator.GetBytes($bytes) } finally { $generator.Dispose() }
                $secret[$role] = 'Aa1!' + [Convert]::ToBase64String($bytes)
            }
            Save-PrivateJson $secretFile $secret
        }
        $secret = Get-Content -LiteralPath $secretFile -Raw | ConvertFrom-Json
        $token = (Invoke-Azure account get-access-token --resource 'https://database.windows.net/' --query accessToken --output tsv | Out-String).Trim()
        [IO.File]::WriteAllText($tokenFile,$token,$encoding)
        $token = $null
        $env:PLANTOPS_AZURE_SETUP = 'true'
        $env:PLANTOPS_AZURE_APP_PRINCIPAL_ID = $app.identity.principalId
        $env:PLANTOPS_AZURE_APP_CLIENT_ID = $servicePrincipal.appId
        $env:PLANTOPS_AZURE_SQL_TOKEN_FILE = $tokenFile
        $env:PLANTOPS_AZURE_PRIVATE_OUTPUT = $cloudFolder
        $env:PLANTOPS_OPERATOR_PASSWORD = $secret.operator
        $env:PLANTOPS_SUPERVISOR_PASSWORD = $secret.supervisor
        $packageRoot = Get-Content -LiteralPath (Join-Path $projectRoot '.local\azure-publish-path.txt') -Raw
        Write-Output 'Applying cloud migrations and creating demo data plus the restricted runtime user.'
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') (Join-Path $packageRoot 'PlantOps.Api.dll') --initialize-azure-database
        if ($LASTEXITCODE -ne 0) { throw 'Cloud schema setup failed. Review the error before retrying.' }
        & (Join-Path $PSScriptRoot 'write-cloud-credential-guide.ps1')
    } finally {
        foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process') }
        if (Test-Path -LiteralPath $tokenFile) { Remove-Item -LiteralPath $tokenFile -Force }
        Invoke-Azure sql server firewall-rule delete --resource-group $resourceGroup --server $sqlServer --name $setupRule --output none
        Write-Output 'Removed the temporary setup firewall rule and token file.'
    }

    $settings = @{
        ASPNETCORE_ENVIRONMENT='Production'; DOTNET_ENVIRONMENT='Production'; ASPNETCORE_URLS='http://0.0.0.0:8080';
        ASPNETCORE_HTTPS_PORT='443'; ASPNETCORE_FORWARDEDHEADERS_ENABLED='true';
        ConnectionStrings__PlantOps="Server=tcp:$sqlServer.database.windows.net,1433;Database=PlantOps;Authentication=Active Directory Managed Identity;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30";
        DataProtection__KeyPath='/home/plantops/keys'; Simulator__Enabled='true'; Simulator__IntervalSeconds='5';
        Notifications__Enabled='false'; AllowedHosts=$app.defaultHostName; WEBSITE_RUN_FROM_PACKAGE='1'; SCM_DO_BUILD_DURING_DEPLOYMENT='false';
        'Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command'='Warning'
    }
    # Enable the same already-approved test receiver without placing its URL in command output.
    $localSettingsFile = Join-Path $projectRoot 'backend\PlantOps.Api\appsettings.Local.json'
    if (Test-Path -LiteralPath $localSettingsFile) {
        $localSettings = Get-Content -LiteralPath $localSettingsFile -Raw | ConvertFrom-Json
        if ($localSettings.Notifications.Enabled -eq $true -and ([uri]$localSettings.Notifications.Endpoint).Scheme -eq 'https') {
            $settings['Notifications__Enabled']='true'
            $settings['Notifications__Endpoint']=$localSettings.Notifications.Endpoint
        }
    }
    $settingsFile = Join-Path $cloudFolder 'app-settings.json'
    Save-PrivateJson $settingsFile $settings
    Invoke-Azure webapp config appsettings set --resource-group $resourceGroup --name $webApp --settings "@$settingsFile" --output none
    $hostConfigFile = Join-Path $cloudFolder 'host-config.json'
    Save-PrivateJson $hostConfigFile @{healthCheckPath='/health/ready'}
    Invoke-Azure webapp config set --resource-group $resourceGroup --name $webApp --startup-file 'dotnet PlantOps.Api.dll' --always-on true --generic-configurations "@$hostConfigFile" --output none
    Write-Output 'Uploading the verified package to the existing B1 host.'
    Invoke-Azure webapp deployment source config-zip --resource-group $resourceGroup --name $webApp --src $archive --timeout 600 --track-status true --output none
    Save-PrivateJson (Join-Path $cloudFolder 'deployment.json') @{webApp=$webApp;resourceGroup=$resourceGroup;sqlServer=$sqlServer;host=$app.defaultHostName;principalId=$app.identity.principalId;deployedAt=[DateTime]::UtcNow.ToString('O')}
    Write-Output "Deployment uploaded. Verify HTTPS readiness at https://$($app.defaultHostName)/health/ready"
    Write-Output 'Cloud sign-in credentials are in ignored .local/azure/demo-accounts.txt; local demo passwords are unchanged.'
} finally { Pop-Location }
