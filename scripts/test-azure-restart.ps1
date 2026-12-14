$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$cloudFolder = Join-Path $projectRoot '.local\azure'
$deployment = Get-Content -LiteralPath (Join-Path $cloudFolder 'deployment.json') -Raw | ConvertFrom-Json
$proof = Get-Content -LiteralPath (Join-Path $cloudFolder 'verification.json') -Raw | ConvertFrom-Json
if ($deployment.webApp -ne 'plantops-demo-ashutosh-1128' -or -not $proof.success) { throw 'A verified deployment is required before the restart check.' }
$base = 'https://' + $deployment.host
$accounts = Get-Content -LiteralPath (Join-Path $cloudFolder 'demo-accounts.json') -Raw | ConvertFrom-Json
$account = $accounts | Where-Object role -eq Supervisor | Select-Object -First 1
$csrf = Invoke-RestMethod "$base/api/auth/csrf" -SessionVariable session -TimeoutSec 30
$body=@{email=$account.email;password=$account.password} | ConvertTo-Json -Compress
$null=Invoke-RestMethod "$base/api/auth/login" -Method Post -WebSession $session -Headers @{'X-CSRF-TOKEN'=$csrf.token} -ContentType 'application/json' -Body $body -TimeoutSec 30
try {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'azure.ps1') webapp restart --resource-group rg-plantops-demo --name plantops-demo-ashutosh-1128 --output none
    if ($LASTEXITCODE -ne 0) { throw 'Azure restart request failed.' }
    $ready=$false
    for ($attempt=0; $attempt -lt 45; $attempt++) {
        try { $null=Invoke-WebRequest "$base/health/ready" -UseBasicParsing -TimeoutSec 10; $ready=$true;break }
        catch { Start-Sleep -Seconds 2 }
    }
    if (-not $ready) { throw 'The app did not recover readiness after restart.' }
    $identity=Invoke-RestMethod "$base/api/auth/me" -WebSession $session -TimeoutSec 30
    if ($identity.email -ne $account.email) { throw 'Existing session did not survive the app restart.' }
    $alert=Invoke-RestMethod "$base/api/alerts/$($proof.alertId)" -WebSession $session -TimeoutSec 30
    $work=Invoke-RestMethod "$base/api/maintenance/$($proof.maintenanceId)" -WebSession $session -TimeoutSec 30
    if ($alert.alert.status -ne 'Closed' -or $work.status -ne 'Completed') { throw 'Saved demo workflow did not survive restart.' }
    [IO.File]::WriteAllText((Join-Path $cloudFolder 'restart-verification.json'),(@{success=$true;verifiedAtUtc=[DateTime]::UtcNow.ToString('O');sessionPreserved=$true;workflowPreserved=$true} | ConvertTo-Json),(New-Object Text.UTF8Encoding($false)))
    Write-Output 'Azure restart verified: readiness recovered, existing session preserved, completed maintenance and closed alert retained.'
} finally {
    try {
        $csrf=Invoke-RestMethod "$base/api/auth/csrf" -WebSession $session -TimeoutSec 15
        $null=Invoke-RestMethod "$base/api/auth/logout" -Method Post -WebSession $session -Headers @{'X-CSRF-TOKEN'=$csrf.token} -TimeoutSec 15
    } catch { }
}
