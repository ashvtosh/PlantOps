# Verify real Azure ingestion using the existing signed-in Azure identity.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$info = Get-Content (Join-Path $root '.local/azure/monitoring.json') -Raw | ConvertFrom-Json
$base = 'https://plantops-demo-ashutosh-1128-g2ekhegce7g7e7en.centralindia-01.azurewebsites.net'
# Anonymous requests exercise instrumentation without sending demo credentials.
for ($i = 0; $i -lt 35; $i++) {
    try { $null = Invoke-WebRequest "$base/api/machines" -UseBasicParsing -TimeoutSec 15 }
    catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
}
$token = (& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'azure.ps1') account get-access-token --resource https://api.loganalytics.io --query accessToken --output tsv | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or -not $token) { throw 'Log Analytics sign-in failed.' }
try {
    $query = 'AppRequests | where TimeGenerated > ago(30m) | summarize Requests=count() by Name, ResultCode | take 25'
    $body = @{query=$query;timespan='PT30M'} | ConvertTo-Json
    $result = Invoke-RestMethod "https://api.loganalytics.azure.com/v1/workspaces/$($info.workspaceId)/query" -Method Post -Headers @{Authorization="Bearer $token"} -ContentType application/json -Body $body -TimeoutSec 45
    if ($result.error) { throw 'Log Analytics returned a query error.' }
    $rows = @($result.tables[0].rows)
    if ($rows.Count -eq 0) { throw 'No cloud request telemetry yet; ingestion may still be catching up.' }
    $proof = @{verifiedAtUtc=[DateTime]::UtcNow.ToString('O');workspace=$info.workspaceId;columns=$result.tables[0].columns;rows=$rows}
    [IO.File]::WriteAllText((Join-Path $root '.local/azure/monitoring-proof.json'), ($proof | ConvertTo-Json -Depth 10))
    Write-Output 'Real cloud request telemetry verified in the linked Log Analytics workspace.'
    $rows | ForEach-Object { Write-Output ($_[0] + ' / HTTP ' + $_[1] + ' / samples ' + $_[2]) }
} finally { $token = $null }
