param(
    [switch]$PrepareOnly,
    [ValidateRange(1024, 65535)][int]$WebPort = 8080
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$privateFolder = Join-Path $projectRoot '.local'
[IO.Directory]::CreateDirectory($privateFolder) | Out-Null
$environmentFile = Join-Path $projectRoot '.env'
$secrets = @{}
if (Test-Path -LiteralPath $environmentFile) {
    foreach ($line in Get-Content -LiteralPath $environmentFile) {
        if ($line -match '^([A-Z_]+)=(.*)$') { $secrets[$Matches[1]] = $Matches[2] }
    }
}
$encoding = New-Object Text.UTF8Encoding($false)
foreach ($key in @('MSSQL_SA_PASSWORD', 'PLANTOPS_APP_PASSWORD', 'PLANTOPS_OPERATOR_PASSWORD', 'PLANTOPS_SUPERVISOR_PASSWORD')) {
    if (-not $secrets.ContainsKey($key)) {
        $bytes = New-Object byte[] 24
        $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
        try { $generator.GetBytes($bytes) } finally { $generator.Dispose() }
        $secrets[$key] = 'Aa1!' + [Convert]::ToBase64String($bytes)
        [IO.File]::AppendAllText($environmentFile, "`n$key=$($secrets[$key])`n", $encoding)
    }
    if ([string]::IsNullOrWhiteSpace($secrets[$key])) { throw "Restore the original nonempty $key in the private .env file." }
}
$secrets['WEBHOOK_ENABLED'] = 'false'
$secrets['WEBHOOK_ENDPOINT'] = ''
$secrets['PLANTOPS_WEB_PORT'] = [string]$WebPort
$localSettings = Join-Path $projectRoot 'backend\PlantOps.Api\appsettings.Local.json'
if (Test-Path -LiteralPath $localSettings) {
    $settings = Get-Content -LiteralPath $localSettings -Raw | ConvertFrom-Json
    if ($settings.Notifications.Enabled -eq $true) {
        $endpoint = [uri]$settings.Notifications.Endpoint
        if (-not $endpoint.IsAbsoluteUri -or $endpoint.Scheme -ne 'https') { throw 'Container notifications require an absolute HTTPS receiver URL.' }
        $secrets['WEBHOOK_ENABLED'] = 'true'
        $secrets['WEBHOOK_ENDPOINT'] = $endpoint.AbsoluteUri
    }
}
$composeEnvironment = Join-Path $privateFolder 'compose.env'
$lines = foreach ($entry in $secrets.GetEnumerator() | Sort-Object Key) {
    if ($entry.Value -match '[\r\n]') { throw 'Local settings must contain single-line values.' }
    # Compose single quotes preserve literal dollar signs and other secret characters.
    $escaped = ([string]$entry.Value).Replace('\', '\\').Replace("'", "\'")
    "{0}='{1}'" -f $entry.Key, $escaped
}
[IO.File]::WriteAllLines($composeEnvironment, [string[]]$lines, $encoding)
$docker = 'E:\Docker\Desktop\resources\bin\docker.exe'
if (-not (Test-Path -LiteralPath $docker)) { $docker = (Get-Command docker -ErrorAction Stop).Source }
Push-Location $projectRoot
try {
    # Exported variables take precedence over --env-file; isolate these values temporarily.
    $previousEnvironment = @{}
    foreach ($key in $secrets.Keys) {
        $previousEnvironment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $null, 'Process')
    }
    & $docker compose --env-file $composeEnvironment config --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Docker Compose configuration validation failed.' }
    Write-Output 'Compose validated. Existing passwords preserved; private configuration prepared.'
    if ($PrepareOnly) { return }
    foreach ($port in @(5080, 5173)) {
        if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
            throw "Development port $port is busy. Stop the local API and npm dev terminals with Ctrl+C, then run this script again. Keep SQL Server running."
        }
    }
    if (Get-NetTCPConnection -LocalPort $WebPort -State Listen -ErrorAction SilentlyContinue) {
        throw "Frontend port $WebPort is busy. Run this script with -WebPort followed by an available port, for example -WebPort 8088. Keep SQL Server running."
    }
    $engine = & $docker info --format '{{.OSType}}'
    if ($LASTEXITCODE -ne 0 -or $engine -ne 'linux') { throw 'Open Docker Desktop with Linux containers, then run this script in normal PowerShell.' }
    Write-Output 'Building and starting the complete local app. First run downloads images to your configured Docker disk.'
    & $docker compose --env-file $composeEnvironment up --build --detach --wait --wait-timeout 300
    if ($LASTEXITCODE -ne 0) { throw 'Container startup did not finish. Keep the existing volumes and report the error; do not use down --volumes.' }
    foreach ($file in @('demo-accounts.txt', 'demo-accounts.json')) {
        & $docker compose --env-file $composeEnvironment cp "db-init:/bootstrap-output/$file" (Join-Path $privateFolder $file)
        if ($LASTEXITCODE -ne 0) { throw 'Could not copy the private demo credential file from the setup container.' }
    }
    $baseUrl = "http://127.0.0.1:$WebPort"
    $health = Invoke-WebRequest "$baseUrl/health/ready" -UseBasicParsing
    if ($health.StatusCode -ne 200) { throw 'Database readiness check failed.' }
    $page = Invoke-WebRequest $baseUrl -UseBasicParsing
    if ($page.Content -notmatch 'PlantOps') { throw 'Frontend response did not contain the expected application title.' }
    $accounts = Get-Content (Join-Path $privateFolder 'demo-accounts.json') -Raw | ConvertFrom-Json
    foreach ($account in $accounts) {
        $csrf = Invoke-RestMethod "$baseUrl/api/auth/csrf" -SessionVariable session
        $body = @{ email = $account.email; password = $account.password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$baseUrl/api/auth/login" -Method Post -WebSession $session -ContentType 'application/json' -Headers @{ 'X-CSRF-TOKEN' = $csrf.token } -Body $body
        $identity = Invoke-RestMethod "$baseUrl/api/auth/me" -WebSession $session
        if ($identity.email -ne $account.email) { throw 'The proxy sign-in check returned an unexpected identity.' }
        $null = Invoke-RestMethod "$baseUrl/api/machines" -WebSession $session
        $csrf = Invoke-RestMethod "$baseUrl/api/auth/csrf" -WebSession $session
        $null = Invoke-RestMethod "$baseUrl/api/auth/logout" -Method Post -WebSession $session -Headers @{ 'X-CSRF-TOKEN' = $csrf.token }
        Write-Output "$($account.role) login, machine access, and logout verified through the frontend proxy."
    }
    Write-Output "PlantOps is ready at $baseUrl"
    Write-Output 'Copy sign-in credentials from .local/demo-accounts.txt. Do not share private files.'
} finally {
    if ($previousEnvironment) {
        foreach ($key in $previousEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key, $previousEnvironment[$key], 'Process') }
    }
    $secrets.Clear()
    Pop-Location
}
