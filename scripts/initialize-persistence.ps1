param([switch]$ResetDemoLockout)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$environmentFile = Join-Path $projectRoot '.env'
if (-not (Test-Path -LiteralPath $environmentFile)) {
    throw 'Run setup-database.ps1 first to start SQL Server and generate its local password.'
}

$localSecrets = @{}
foreach ($line in Get-Content -LiteralPath $environmentFile) {
    if ($line -match '^([A-Z_]+)=(.*)$') { $localSecrets[$Matches[1]] = $Matches[2] }
}
if ([string]::IsNullOrWhiteSpace($localSecrets['MSSQL_SA_PASSWORD'])) {
    throw 'The local SQL Server password is missing. Do not share the .env file.'
}
if (-not $localSecrets.ContainsKey('PLANTOPS_APP_PASSWORD')) {
    $randomBytes = New-Object byte[] 32
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($randomBytes) } finally { $generator.Dispose() }
    $localSecrets['PLANTOPS_APP_PASSWORD'] = 'Aa1!' + [Convert]::ToBase64String($randomBytes)
    [IO.File]::AppendAllText($environmentFile, "`nPLANTOPS_APP_PASSWORD=$($localSecrets['PLANTOPS_APP_PASSWORD'])`n", (New-Object Text.UTF8Encoding($false)))
    Write-Output 'Generated a separate application password in the ignored .env file.'
}
if ([string]::IsNullOrWhiteSpace($localSecrets['PLANTOPS_APP_PASSWORD'])) {
    throw 'The application password is empty. Restore its original value before retrying.'
}

$previousAdmin = $env:PLANTOPS_SQL_SA_PASSWORD
foreach ($accountSecret in @('PLANTOPS_OPERATOR_PASSWORD', 'PLANTOPS_SUPERVISOR_PASSWORD')) {
    if (-not $localSecrets.ContainsKey($accountSecret)) {
        $accountBytes = New-Object byte[] 24
        $accountGenerator = [Security.Cryptography.RandomNumberGenerator]::Create()
        try { $accountGenerator.GetBytes($accountBytes) } finally { $accountGenerator.Dispose() }
        $localSecrets[$accountSecret] = 'Aa1!' + [Convert]::ToBase64String($accountBytes)
        [IO.File]::AppendAllText($environmentFile, "`n$accountSecret=$($localSecrets[$accountSecret])`n", (New-Object Text.UTF8Encoding($false)))
    }
    if ([string]::IsNullOrWhiteSpace($localSecrets[$accountSecret])) { throw 'A demo account password is empty. Restore its original value before retrying.' }
}
$previousOperator = $env:PLANTOPS_OPERATOR_PASSWORD
$previousSupervisor = $env:PLANTOPS_SUPERVISOR_PASSWORD
$previousRepair = $env:PLANTOPS_RESET_DEMO_LOCKOUT
$previousApp = $env:PLANTOPS_SQL_APP_PASSWORD
$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousDotnetEnvironment = $env:DOTNET_ENVIRONMENT
Push-Location $projectRoot
try {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') build .\backend\PlantOps.Api --configuration Release --configfile .\NuGet.Config --maxcpucount:1
    if ($LASTEXITCODE -ne 0) { throw 'Build failed; the database was not migrated.' }
    $env:PLANTOPS_SQL_SA_PASSWORD = $localSecrets['MSSQL_SA_PASSWORD']
    $env:PLANTOPS_SQL_APP_PASSWORD = $localSecrets['PLANTOPS_APP_PASSWORD']
    $env:PLANTOPS_OPERATOR_PASSWORD = $localSecrets['PLANTOPS_OPERATOR_PASSWORD']
    $env:PLANTOPS_SUPERVISOR_PASSWORD = $localSecrets['PLANTOPS_SUPERVISOR_PASSWORD']
    $env:PLANTOPS_RESET_DEMO_LOCKOUT = if ($ResetDemoLockout) { 'true' } else { 'false' }
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DOTNET_ENVIRONMENT = 'Development'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') run --project .\backend\PlantOps.Api --configuration Release --no-build --no-launch-profile -- --initialize-local-database
    if ($LASTEXITCODE -ne 0) { throw 'Persistence setup did not complete. Confirm Docker and the local database are running. Existing data was not deleted.' }
} finally {
    $env:PLANTOPS_SQL_SA_PASSWORD = $previousAdmin
    $env:PLANTOPS_SQL_APP_PASSWORD = $previousApp
    $env:PLANTOPS_OPERATOR_PASSWORD = $previousOperator
    $env:PLANTOPS_SUPERVISOR_PASSWORD = $previousSupervisor
    $env:PLANTOPS_RESET_DEMO_LOCKOUT = $previousRepair
    $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
    $env:DOTNET_ENVIRONMENT = $previousDotnetEnvironment
    $localSecrets.Clear()
    Pop-Location
}
