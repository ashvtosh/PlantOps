# Verify the published app locally before uploading it; uses only the local SQL database.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$packageRoot = Get-Content -LiteralPath (Join-Path $projectRoot '.local\azure-publish-path.txt') -Raw
$settings = Get-Content -LiteralPath (Join-Path $projectRoot 'backend\PlantOps.Api\appsettings.Local.json') -Raw | ConvertFrom-Json
$accounts = Get-Content -LiteralPath (Join-Path $projectRoot '.local\demo-accounts.json') -Raw | ConvertFrom-Json
$names = @('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT','ASPNETCORE_URLS','ConnectionStrings__PlantOps','Simulator__Enabled','Notifications__Enabled','DataProtection__KeyPath')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$child = $null
$logFolder = Join-Path $projectRoot '.local\azure-package-test'
[IO.Directory]::CreateDirectory($logFolder) | Out-Null
try {
    $probe = New-Object Net.Sockets.TcpClient
    try { try { $null = $probe.ConnectAsync('127.0.0.1',5086).Wait(500) } catch {}; if ($probe.Connected) { throw 'Test port 5086 is already in use.' } } finally { $probe.Dispose() }
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DOTNET_ENVIRONMENT = 'Development'
    $env:ASPNETCORE_URLS = 'http://127.0.0.1:5086'
    $env:ConnectionStrings__PlantOps = $settings.ConnectionStrings.PlantOps
    $env:Simulator__Enabled = 'false'
    $env:Notifications__Enabled = 'false'
    $env:DataProtection__KeyPath = Join-Path $logFolder 'keys'
    $sdk = Join-Path $env:USERPROFILE 'Documents\Codex\tools\dotnet\dotnet.exe'
    if (-not (Test-Path -LiteralPath $sdk)) { $sdk = (Get-Command dotnet -CommandType Application).Source }
    $child = Start-Process -FilePath $sdk -ArgumentList @('PlantOps.Api.dll') -WorkingDirectory $packageRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logFolder 'api.log') -RedirectStandardError (Join-Path $logFolder 'error.log')
    $base = 'http://127.0.0.1:5086'
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($child.HasExited) { throw 'Published API failed to start. Inspect the private package-test error log.' }
        try { $null = Invoke-WebRequest "$base/health/ready" -UseBasicParsing -TimeoutSec 2; break }
        catch { if ($attempt -eq 39) { throw 'Published API readiness failed.' }; Start-Sleep -Milliseconds 500 }
    }
    $page = Invoke-WebRequest $base -UseBasicParsing
    if ($page.Content -notmatch '<title>PlantOps' -or $page.Headers['Cache-Control'] -notmatch 'no-store') { throw 'Published frontend index or caching check failed.' }
    $asset = [regex]::Match($page.Content, 'src="(/assets/[^\"]+\.js)"').Groups[1].Value
    if (-not $asset) { throw 'Built frontend script was not found.' }
    $assetResponse = Invoke-WebRequest ($base + $asset) -UseBasicParsing
    if ($assetResponse.Headers['Cache-Control'] -notmatch 'immutable') { throw 'Built asset caching check failed.' }
    $route = Invoke-WebRequest "$base/machines" -UseBasicParsing
    if ($route.Content -notmatch '<title>PlantOps') { throw 'Frontend route fallback failed.' }
    foreach ($case in @(@('/api/machines',401), @('/api/does-not-exist',404), @('/health/does-not-exist',404), @('/missing.js',404), @('/appsettings.Local.json',404))) {
        $actual = 200
        try { $null = Invoke-WebRequest ($base + $case[0]) -UseBasicParsing } catch { $actual = [int]$_.Exception.Response.StatusCode }
        if ($actual -ne $case[1]) { throw "Published route $($case[0]) returned $actual; expected $($case[1])." }
    }
    foreach ($account in $accounts) {
        $csrf = Invoke-RestMethod "$base/api/auth/csrf" -SessionVariable session
        $body = @{ email=$account.email; password=$account.password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/auth/login" -Method Post -WebSession $session -ContentType 'application/json' -Headers @{'X-CSRF-TOKEN'=$csrf.token} -Body $body
        $identity = Invoke-RestMethod "$base/api/auth/me" -WebSession $session
        if ($identity.email -ne $account.email) { throw 'Published identity verification failed.' }
        $null = Invoke-RestMethod "$base/api/machines" -WebSession $session
        $csrf = Invoke-RestMethod "$base/api/auth/csrf" -WebSession $session
        $null = Invoke-RestMethod "$base/api/auth/logout" -Method Post -WebSession $session -Headers @{'X-CSRF-TOKEN'=$csrf.token}
    }
    Write-Output 'Published package verified: frontend/assets, SPA routes, protected API, missing routes/private settings, database readiness and both role logins.'
} finally {
    if ($child -and -not $child.HasExited) { Stop-Process -Id $child.Id -Force }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process') }
}
