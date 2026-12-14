param([switch]$PrepareOnly)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$environmentFile = Join-Path $projectRoot '.env'

if (-not (Test-Path -LiteralPath $environmentFile)) {
    $randomBytes = New-Object byte[] 32
    $randomGenerator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $randomGenerator.GetBytes($randomBytes) } finally { $randomGenerator.Dispose() }
    $databasePassword = 'Aa1!' + [Convert]::ToBase64String($randomBytes)
    $environmentContents = "# Local development secret. Do not commit or share.`nMSSQL_SA_PASSWORD=$databasePassword`n"
    [IO.File]::WriteAllText($environmentFile, $environmentContents, (New-Object Text.UTF8Encoding($false)))
    Write-Output 'Generated the local SQL password in the ignored .env file.'
    $databasePassword = $null
    $environmentContents = $null
} else {
    Write-Output 'Keeping the existing .env file and database password.'
}

$dockerCommand = Get-Command docker -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$dockerExecutable = if (Test-Path -LiteralPath 'E:\Docker\Desktop\resources\bin\docker.exe') {
    'E:\Docker\Desktop\resources\bin\docker.exe'
} elseif ($dockerCommand) {
    $dockerCommand.Source
} else {
    throw 'Docker CLI was not found. Install Docker Desktop and start its Linux engine.'
}

Push-Location $projectRoot
try {
    & $dockerExecutable compose --env-file .env config --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Docker Compose configuration is invalid. Check the .env file without sharing its password.' }
    Write-Output 'Docker Compose configuration validated.'
    if ($PrepareOnly) {
        Write-Output 'Preparation complete. No images downloaded and no containers created.'
        return
    }

    & $dockerExecutable info --format '{{.OSType}}'
    if ($LASTEXITCODE -ne 0) {
        throw 'Cannot access Docker. Open Docker Desktop, then run this script from your own PowerShell window.'
    }

    Write-Output 'Starting SQL Server Developer Edition. The first run downloads the image.'
    & $dockerExecutable compose --env-file .env up -d --wait --wait-timeout 240 sqlserver
    if ($LASTEXITCODE -ne 0) {
        throw 'SQL Server did not become healthy. Inspect docker compose logs sqlserver before trying again. Existing data is retained.'
    }

    # Read the password from the container environment rather than command arguments.
    $initializationCommand = 'export SQLCMDPASSWORD="$MSSQL_SA_PASSWORD"; exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -i /tmp/plantops-init.sql'
    & $dockerExecutable compose --env-file .env exec -T sqlserver bash -c $initializationCommand
    if ($LASTEXITCODE -ne 0) { throw 'SQL Server is running, but PlantOps database initialization failed.' }
    Write-Output 'Database connection verified. PlantOps is ready at localhost,1433.'
    Write-Output 'Database files are in the Docker volume on your configured E: container disk.'
} finally {
    Pop-Location
}
