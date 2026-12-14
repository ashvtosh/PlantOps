# Re-run approved cloud setup with explicit demo lockout repair; passwords are checked, never replaced.
$ErrorActionPreference='Stop'
$projectRoot=Split-Path -Parent $PSScriptRoot
$azure=Join-Path $PSScriptRoot 'azure.ps1'
$cloud=Join-Path $projectRoot '.local\azure'
$tokenFile=Join-Path $cloud 'login-repair-token.txt'
$rule='plantops-temporary-login-repair'
$server='plantops-sql-ashutosh-1128'
$group='rg-plantops-demo'
$ruleCreated=$false
$names=@('PLANTOPS_AZURE_SETUP','PLANTOPS_AZURE_APP_PRINCIPAL_ID','PLANTOPS_AZURE_APP_CLIENT_ID','PLANTOPS_AZURE_SQL_TOKEN_FILE','PLANTOPS_AZURE_PRIVATE_OUTPUT','PLANTOPS_OPERATOR_PASSWORD','PLANTOPS_SUPERVISOR_PASSWORD','PLANTOPS_RESET_DEMO_LOCKOUT')
$previous=@{}
foreach($name in $names){$previous[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
function Invoke-Azure {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $azure @args
    if($LASTEXITCODE -ne 0){throw 'Cloud account repair command failed.'}
}
Push-Location $projectRoot
try {
    $account=Invoke-Azure account show --output json | ConvertFrom-Json
    if($account.id -ne '916526f9-5519-4b20-9d43-d578644fa158'){throw 'The approved subscription must be selected.'}
    $app=Invoke-Azure webapp show --resource-group $group --name plantops-demo-ashutosh-1128 --output json | ConvertFrom-Json
    $identity=Invoke-Azure ad sp show --id $app.identity.principalId --output json | ConvertFrom-Json
    if($identity.id -ne $app.identity.principalId -or -not $identity.appId){throw 'Cannot verify the app identity.'}
    $ip=([string](Invoke-RestMethod 'https://api.ipify.org' -TimeoutSec 20)).Trim()
    $parsed=$null
    if(-not [Net.IPAddress]::TryParse($ip,[ref]$parsed) -or $parsed.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork){throw 'Setup client IPv4 address unavailable.'}
    Invoke-Azure sql server firewall-rule create --resource-group $group --server $server --name $rule --start-ip-address $ip --end-ip-address $ip --output none
    $ruleCreated=$true
    $token=(Invoke-Azure account get-access-token --resource 'https://database.windows.net/' --query accessToken --output tsv | Out-String).Trim()
    [IO.File]::WriteAllText($tokenFile,$token,(New-Object Text.UTF8Encoding($false)))
    $token=$null
    $secret=Get-Content -LiteralPath (Join-Path $cloud 'bootstrap-secrets.json') -Raw | ConvertFrom-Json
    $env:PLANTOPS_AZURE_SETUP='true'
    $env:PLANTOPS_AZURE_APP_PRINCIPAL_ID=$app.identity.principalId
    $env:PLANTOPS_AZURE_APP_CLIENT_ID=$identity.appId
    $env:PLANTOPS_AZURE_SQL_TOKEN_FILE=$tokenFile
    $env:PLANTOPS_AZURE_PRIVATE_OUTPUT=$cloud
    $env:PLANTOPS_OPERATOR_PASSWORD=$secret.operator
    $env:PLANTOPS_SUPERVISOR_PASSWORD=$secret.supervisor
    $env:PLANTOPS_RESET_DEMO_LOCKOUT='true'
    $package=Get-Content -LiteralPath (Join-Path $projectRoot '.local\azure-publish-path.txt') -Raw
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') (Join-Path $package 'PlantOps.Api.dll') --initialize-azure-database
    if($LASTEXITCODE -ne 0){throw 'Cloud demo repair did not complete. No password reset was attempted.'}
    & (Join-Path $PSScriptRoot 'write-cloud-credential-guide.ps1')
} finally {
    foreach($name in $names){[Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')}
    if(Test-Path -LiteralPath $tokenFile){Remove-Item -LiteralPath $tokenFile -Force}
    if($ruleCreated){Invoke-Azure sql server firewall-rule delete --resource-group $group --server $server --name $rule --output none}
    Pop-Location
}
Write-Output 'Cloud demo password checks and explicit lockout repair completed; temporary setup access removed.'
