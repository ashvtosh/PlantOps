# Enables the already-approved monitoring resources on the existing demo app.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
function Azure {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'azure.ps1') @args
    if ($LASTEXITCODE -ne 0) { throw 'Azure monitoring operation failed.' }
}
try {
    $group = 'rg-plantops-demo'
    $app = 'plantops-demo-ashutosh-1128'
    $connection = (Azure resource show --resource-group $group --name "$app-insights" --resource-type Microsoft.Insights/components --api-version 2020-02-02 --query properties.ConnectionString --output tsv | Out-String).Trim()
    if (-not $connection.StartsWith('InstrumentationKey=')) { throw 'Expected monitoring connection string was not returned.' }
    $settings = @{
        Monitoring__Enabled = 'true'
        Monitoring__SamplingRatio = '0.1'
        APPLICATIONINSIGHTS_CONNECTION_STRING = $connection
        'Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command' = 'Warning'
        'Logging__LogLevel__Microsoft.AspNetCore' = 'Warning'
    }
    $file = Join-Path $projectRoot '.local/azure/monitoring-settings.json'
    [IO.File]::WriteAllText($file, ($settings | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
    Azure webapp config appsettings set --resource-group $group --name $app --settings "@$file" --output none
    $connection = $null
    Write-Output 'Monitoring enabled on the existing app: 10% trace sampling; private connection string not printed.'
} finally { Pop-Location }
