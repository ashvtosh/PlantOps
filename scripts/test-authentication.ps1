# Run real HTTP/SQL authentication tests without stopping the user's API.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$accountsFile = Join-Path $projectRoot '.local\demo-accounts.json'
$settingsFile = Join-Path $projectRoot 'backend\PlantOps.Api\appsettings.Local.json'
if (-not (Test-Path -LiteralPath $accountsFile)) { throw 'Initialize persistence first to create the demo accounts.' }

$testEnvironmentNames = @('ASPNETCORE_ENVIRONMENT', 'DOTNET_ENVIRONMENT', 'ASPNETCORE_URLS', 'PLANTOPS_TEST_BASE_URL', 'PLANTOPS_TEST_ACCOUNTS', 'PLANTOPS_TEST_SETTINGS', 'VSTEST_ARTIFACTS_DIRECTORY', 'Notifications__Enabled', 'Notifications__Endpoint', 'Notifications__AllowInsecureLoopback', 'Notifications__PollSeconds', 'Notifications__TimeoutSeconds', 'Notifications__RetryBaseSeconds', 'Notifications__MaxAttempts', 'ConnectionStrings__PlantOps', 'PLANTOPS_TEST_DATABASE_NAME', 'PLANTOPS_TEST_DATABASE_OUTPUT', 'PLANTOPS_SQL_SA_PASSWORD', 'PLANTOPS_SQL_APP_PASSWORD', 'PLANTOPS_OPERATOR_PASSWORD', 'PLANTOPS_SUPERVISOR_PASSWORD')
$previousEnvironment = @{}
foreach ($name in $testEnvironmentNames) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$apiProcess = $null
$receiverProcess = $null
$isolatedDatabaseCreated = $false
Push-Location $projectRoot
try {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') build .\tests\PlantOps.Api.Tests --configuration Release --configfile .\NuGet.Config --maxcpucount:1
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') build .\tests\PlantOps.WebhookReceiver --configuration Release --configfile .\NuGet.Config --maxcpucount:1
    if ($LASTEXITCODE -ne 0) { throw 'Local webhook receiver build failed.' }
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') build .\tests\PlantOps.TestDatabase --configuration Release --configfile .\NuGet.Config --maxcpucount:1
    if ($LASTEXITCODE -ne 0) { throw 'Isolated test database helper build failed.' }

    $testLogFolder = Join-Path $projectRoot '.local\auth-tests'
    New-Item -ItemType Directory -Force -Path $testLogFolder | Out-Null
    $env:PLANTOPS_TEST_DATABASE_NAME = 'PlantOps_Test_' + [Guid]::NewGuid().ToString('N')
    $env:PLANTOPS_TEST_DATABASE_OUTPUT = Join-Path $testLogFolder 'database'
    $localSecrets = @{}
    foreach ($line in Get-Content -LiteralPath (Join-Path $projectRoot '.env')) {
        if ($line -match '^([A-Z_]+)=(.*)$') { $localSecrets[$Matches[1]]=$Matches[2] }
    }
    $env:PLANTOPS_SQL_SA_PASSWORD=$localSecrets['MSSQL_SA_PASSWORD']
    $env:PLANTOPS_SQL_APP_PASSWORD=$localSecrets['PLANTOPS_APP_PASSWORD']
    $env:PLANTOPS_OPERATOR_PASSWORD=$localSecrets['PLANTOPS_OPERATOR_PASSWORD']
    $env:PLANTOPS_SUPERVISOR_PASSWORD=$localSecrets['PLANTOPS_SUPERVISOR_PASSWORD']
    $localSecrets.Clear()
    $isolatedDatabaseCreated = $true
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') .\tests\PlantOps.TestDatabase\bin\Release\net10.0\PlantOps.TestDatabase.dll
    if ($LASTEXITCODE -ne 0) { throw 'Isolated test database setup failed.' }
    $accountsFile = Join-Path $env:PLANTOPS_TEST_DATABASE_OUTPUT 'demo-accounts.json'
    $settingsFile = Join-Path $env:PLANTOPS_TEST_DATABASE_OUTPUT 'settings.json'
    $testSettings = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
    $env:ConnectionStrings__PlantOps = $testSettings.ConnectionStrings.PlantOps
    $env:VSTEST_ARTIFACTS_DIRECTORY = Join-Path $testLogFolder 'test-results'
    New-Item -ItemType Directory -Force -Path $env:VSTEST_ARTIFACTS_DIRECTORY | Out-Null
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DOTNET_ENVIRONMENT = 'Development'
    $env:PLANTOPS_TEST_BASE_URL = 'http://127.0.0.1:5083'
    $env:PLANTOPS_TEST_ACCOUNTS = $accountsFile
    $env:PLANTOPS_TEST_SETTINGS = $settingsFile
    # Read the SDK path through the same selection rules as the normal wrapper.
    $sdkRoot = if ($env:DOTNET_ROOT) { $env:DOTNET_ROOT } else { Join-Path $env:USERPROFILE 'Documents\Codex\tools\dotnet' }
    $dotnetExecutable = Join-Path $sdkRoot 'dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnetExecutable)) {
        $dotnetExecutable = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    }
    # Fail before starting if another application already owns the dedicated test port.
    foreach ($testPort in @(5083, 5085)) {
        $listenerCheck = New-Object Net.Sockets.TcpClient
        try {
            $connectTask = $listenerCheck.ConnectAsync('127.0.0.1', $testPort)
            try { $null = $connectTask.Wait(500) } catch { }
            if ($listenerCheck.Connected) { throw "Port $testPort is already in use. Stop that test service before retrying." }
        } finally { $listenerCheck.Dispose() }
    }

    # Override any private external destination: integration tests send only to this loopback receiver.
    $env:Notifications__Enabled = 'true'
    $env:Notifications__Endpoint = 'http://127.0.0.1:5085/receive'
    $env:Notifications__AllowInsecureLoopback = 'true'
    $env:Notifications__PollSeconds = '1'
    $env:Notifications__TimeoutSeconds = '2'
    $env:Notifications__RetryBaseSeconds = '1'
    $env:Notifications__MaxAttempts = '3'
    $env:ASPNETCORE_URLS = 'http://127.0.0.1:5085'
    $receiverProcess = Start-Process -FilePath $dotnetExecutable -ArgumentList @('bin\Release\net10.0\PlantOps.WebhookReceiver.dll') -WorkingDirectory (Join-Path $projectRoot 'tests\PlantOps.WebhookReceiver') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $testLogFolder 'receiver.log') -RedirectStandardError (Join-Path $testLogFolder 'receiver-error.log')
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        if ($receiverProcess.HasExited) { throw 'The local webhook receiver failed to start.' }
        try { $null = Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:5085/health' -TimeoutSec 2; break }
        catch { if ($attempt -eq 29) { throw 'Local webhook receiver did not start.' }; Start-Sleep -Milliseconds 500 }
    }

    $env:ASPNETCORE_URLS = 'http://127.0.0.1:5083'
    $apiProcess = Start-Process -FilePath $dotnetExecutable -ArgumentList @('bin\Release\net10.0\PlantOps.Api.dll') -WorkingDirectory (Join-Path $projectRoot 'backend\PlantOps.Api') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $testLogFolder 'api.log') -RedirectStandardError (Join-Path $testLogFolder 'api-error.log')
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($apiProcess.HasExited) { throw 'The test API could not start. Review .local/auth-tests/api-error.log without sharing any secrets.' }
        try { $null = Invoke-WebRequest -UseBasicParsing -Uri "$env:PLANTOPS_TEST_BASE_URL/health/ready" -TimeoutSec 2; break }
        catch { if ($attempt -eq 39) { throw 'The test API database did not become ready.' }; Start-Sleep -Milliseconds 500 }
    }

    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') test .\tests\PlantOps.Api.Tests --configuration Release --no-build --filter 'TestCategory=Integration' --logger 'console;verbosity=normal'
    if ($LASTEXITCODE -ne 0) { throw 'API/SQL/webhook integration tests failed.' }
} finally {
    if ($apiProcess -and -not $apiProcess.HasExited) { Stop-Process -Id $apiProcess.Id -ErrorAction SilentlyContinue }
    if ($receiverProcess -and -not $receiverProcess.HasExited) { Stop-Process -Id $receiverProcess.Id -ErrorAction SilentlyContinue }
    if ($isolatedDatabaseCreated) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') .\tests\PlantOps.TestDatabase\bin\Release\net10.0\PlantOps.TestDatabase.dll --drop
        if ($LASTEXITCODE -ne 0) { Write-Warning 'The isolated local test database could not be removed. It is separate from PlantOps.' }
    }
    foreach ($entry in $previousEnvironment.GetEnumerator()) { [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process') }
    Pop-Location
}
