# Portable Azure CLI; authentication state stays in ignored project-local storage.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$cli = Join-Path $env:USERPROFILE 'Documents\Codex\tools\azure-cli\bin\az.cmd'
if (-not (Test-Path -LiteralPath $cli)) {
    $cli = (Get-Command az -CommandType Application -ErrorAction Stop).Source
}
$oldConfig = $env:AZURE_CONFIG_DIR
$oldTelemetry = $env:AZURE_CORE_COLLECT_TELEMETRY
try {
    $env:AZURE_CONFIG_DIR = Join-Path $projectRoot '.local\azure-cli-state'
    $env:AZURE_CORE_COLLECT_TELEMETRY = 'false'
    [IO.Directory]::CreateDirectory($env:AZURE_CONFIG_DIR) | Out-Null
    & $cli @args
    $resultCode = $LASTEXITCODE
} finally {
    $env:AZURE_CONFIG_DIR = $oldConfig
    $env:AZURE_CORE_COLLECT_TELEMETRY = $oldTelemetry
}
exit $resultCode
