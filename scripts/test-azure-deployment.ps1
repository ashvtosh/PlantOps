# Checks the real HTTPS demo and leaves one clearly labelled completed workflow as demo history.
$ErrorActionPreference = 'Stop'
$PSDefaultParameterValues['Invoke-RestMethod:TimeoutSec'] = 60
$PSDefaultParameterValues['Invoke-WebRequest:TimeoutSec'] = 60
$projectRoot = Split-Path -Parent $PSScriptRoot
$cloudFolder = Join-Path $projectRoot '.local\azure'
$deployment = Get-Content -LiteralPath (Join-Path $cloudFolder 'deployment.json') -Raw | ConvertFrom-Json
if ($deployment.webApp -ne 'plantops-demo-ashutosh-1128' -or $deployment.host -ne 'plantops-demo-ashutosh-1128-g2ekhegce7g7e7en.centralindia-01.azurewebsites.net') { throw 'Unexpected cloud verification target.' }
$base = 'https://' + $deployment.host
$accounts = Get-Content -LiteralPath (Join-Path $cloudFolder 'demo-accounts.json') -Raw | ConvertFrom-Json
$sessions = @{}
$report = [ordered]@{host=$deployment.host;verifiedAtUtc=[DateTime]::UtcNow.ToString('O');checks=@()}
function Passed($message) { $report.checks += $message; Write-Output $message }
function Post-Cloud($session, $path, $body) {
    $csrf = Invoke-RestMethod "$base/api/auth/csrf" -WebSession $session
    $payload = if ($null -eq $body) { '{}' } else { $body | ConvertTo-Json -Compress -Depth 6 }
    Invoke-RestMethod ($base + $path) -Method Post -WebSession $session -Headers @{'X-CSRF-TOKEN'=$csrf.token} -ContentType 'application/json' -Body $payload
}
function Require($condition, $message) { if (-not $condition) { throw $message } }
try {
    $ready = Invoke-WebRequest "$base/health/ready" -UseBasicParsing -TimeoutSec 60
    Require ($ready.StatusCode -eq 200) 'Cloud database readiness failed.'
    Passed 'HTTPS and managed-identity SQL database readiness passed.'
    $page = Invoke-WebRequest $base -UseBasicParsing -TimeoutSec 30
    Require ($page.Content -match '<title>PlantOps' -and $page.Headers['Strict-Transport-Security']) 'Cloud frontend or HSTS check failed.'
    $asset = [regex]::Match($page.Content,'src="(/assets/[^\"]+\.js)"').Groups[1].Value
    Require ([bool]$asset) 'Cloud frontend script was not found.'
    $null = Invoke-WebRequest ($base + $asset) -UseBasicParsing
    $anonymous = 200
    try { $null = Invoke-WebRequest "$base/api/machines" -UseBasicParsing } catch { $anonymous = [int]$_.Exception.Response.StatusCode }
    Require ($anonymous -eq 401) 'Anonymous cloud API access was not blocked.'
    Passed 'Frontend, built assets, HSTS and anonymous API protection passed.'
    foreach ($account in $accounts) {
        $csrf = Invoke-RestMethod "$base/api/auth/csrf" -SessionVariable session
        $loginBody = @{email=$account.email;password=$account.password} | ConvertTo-Json -Compress
        $login = Invoke-WebRequest "$base/api/auth/login" -Method Post -WebSession $session -Headers @{'X-CSRF-TOKEN'=$csrf.token} -ContentType 'application/json' -Body $loginBody -UseBasicParsing
        Require ($login.Headers['Set-Cookie'] -match '(?i)secure' -and $login.Headers['Set-Cookie'] -match '(?i)httponly') 'Cloud session cookie security flags are missing.'
        $identity = Invoke-RestMethod "$base/api/auth/me" -WebSession $session
        Require ($identity.email -eq $account.email -and $identity.roles -contains $account.role) 'Cloud identity or role verification failed.'
        $sessions[$account.role] = $session
        Passed "$($account.role) HTTPS login and secure session passed."
    }
    $operator = $sessions['Operator']; $supervisor = $sessions['Supervisor']
    $forbidden = 200
    try { $null = Invoke-WebRequest "$base/api/access/supervisor" -WebSession $operator -UseBasicParsing } catch { $forbidden = [int]$_.Exception.Response.StatusCode }
    Require ($forbidden -eq 403) 'Operator gained Supervisor access.'
    $null = Invoke-RestMethod "$base/api/access/supervisor" -WebSession $supervisor
    $noCsrf = 200
    try { $null = Invoke-WebRequest "$base/api/simulation/generate" -Method Post -WebSession $supervisor -UseBasicParsing } catch { $noCsrf=[int]$_.Exception.Response.StatusCode }
    Require ($noCsrf -eq 400) 'Cloud mutation did not require antiforgery protection.'
    Passed 'Supervisor role enforcement and CSRF protection passed.'
    $machines = Invoke-RestMethod "$base/api/machines" -WebSession $operator
    Require (@($machines).Count -eq 5) 'Expected five cloud demo machines.'
    $machine = $machines | Where-Object code -eq 'MX-001' | Select-Object -First 1
    $before = Invoke-RestMethod "$base/api/machines/$($machine.id)/telemetry?limit=1" -WebSession $operator
    $beforeId = @($before)[-1].id
    $advanced = $false
    for ($attempt=0; $attempt -lt 8; $attempt++) {
        Start-Sleep -Seconds 2
        $after = Invoke-RestMethod "$base/api/machines/$($machine.id)/telemetry?limit=1" -WebSession $operator
        if (@($after)[-1].id -ne $beforeId) { $advanced=$true; break }
    }
    Require $advanced 'Cloud background simulator did not append a reading.'
    Passed 'Five machines and automatically advancing persisted telemetry passed.'
    $null = Post-Cloud $supervisor "/api/simulation/machines/$($machine.id)/scenario" @{scenario='HighTemperature'}
    $alerts = Invoke-RestMethod "$base/api/alerts?status=Open&machineId=$($machine.id)" -WebSession $operator
    $alert = @($alerts.items | Where-Object metric -eq 'Temperature')[0]
    Require ([bool]$alert.id) 'Simulated temperature breach did not create an alert.'
    $detail = Invoke-RestMethod "$base/api/alerts/$($alert.id)" -WebSession $operator
    if ($detail.alert.status -eq 'Active') {
        $null = Post-Cloud $operator "/api/alerts/$($alert.id)/acknowledge" @{rowVersion=$detail.alert.rowVersion}
    }
    $detail = Invoke-RestMethod "$base/api/alerts/$($alert.id)" -WebSession $operator
    Require ($detail.alert.status -eq 'Acknowledged' -and $detail.alert.acknowledgedByUserId) 'Operator acknowledgement audit failed.'
    $work = Post-Cloud $supervisor '/api/maintenance' @{machineId=$machine.id;alertId=$alert.id;title='Azure deployment verification';description='Fictional demo workflow created to verify the Azure deployment.'}
    $null = Post-Cloud $supervisor "/api/maintenance/$($work.id)/start" @{rowVersion=$work.rowVersion}
    $work = Invoke-RestMethod "$base/api/maintenance/$($work.id)" -WebSession $supervisor
    Require ($work.status -eq 'InProgress') 'Cloud maintenance start failed.'
    $null = Post-Cloud $supervisor "/api/maintenance/$($work.id)/complete" @{rowVersion=$work.rowVersion;notes='Demo verification completed; no real equipment was serviced.'}
    $null = Post-Cloud $supervisor "/api/simulation/machines/$($machine.id)/scenario" @{scenario='Normal'}
    $detail = Invoke-RestMethod "$base/api/alerts/$($alert.id)" -WebSession $supervisor
    Require $detail.canClose 'Restored cloud alert is not eligible for closure.'
    $null = Post-Cloud $supervisor "/api/alerts/$($alert.id)/close" @{rowVersion=$detail.alert.rowVersion;notes='Closed after completing the fictional Azure deployment verification workflow.'}
    $detail = Invoke-RestMethod "$base/api/alerts/$($alert.id)" -WebSession $supervisor
    $work = Invoke-RestMethod "$base/api/maintenance/$($work.id)" -WebSession $supervisor
    Require ($detail.alert.status -eq 'Closed' -and $detail.alert.closedByUserId -and $work.status -eq 'Completed' -and $work.completedByUserId) 'Cloud closure or maintenance audit failed.'
    $report.alertId=$alert.id; $report.maintenanceId=$work.id
    Passed 'Threshold alert, Operator acknowledgement, Supervisor maintenance and controlled closure passed.'
    if ($detail.notification.enabled) {
        for ($attempt=0; $attempt -lt 12 -and $detail.notification.status -ne 'Sent'; $attempt++) {
            Start-Sleep -Seconds 2
            $detail=Invoke-RestMethod "$base/api/alerts/$($alert.id)" -WebSession $supervisor
        }
        Require ($detail.notification.status -eq 'Sent') 'Cloud webhook did not reach Sent status; inspect alert delivery details.'
        $report.notificationId = $detail.notification.id
        Passed 'Cloud webhook delivery was accepted by the configured receiver.'
    }
} finally {
    foreach ($session in $sessions.Values) { try { $null=Post-Cloud $session '/api/auth/logout' $null } catch { } }
}
$report.success=$true
[IO.File]::WriteAllText((Join-Path $cloudFolder 'verification.json'),($report | ConvertTo-Json -Depth 8),(New-Object Text.UTF8Encoding($false)))
Write-Output "Cloud verification complete: $base"
