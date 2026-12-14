# Use the isolated SDK installed for this assessment, or a normal SDK installation.
# Environment changes apply only while this wrapper runs.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localSdk = Join-Path $env:USERPROFILE 'Documents\Codex\tools\dotnet\dotnet.exe'
$redirectedSdk = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Codex\tools\dotnet\dotnet.exe'
$installedDotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue
$dotnetExecutable = if ($env:DOTNET_ROOT -and (Test-Path (Join-Path $env:DOTNET_ROOT 'dotnet.exe'))) {
    Join-Path $env:DOTNET_ROOT 'dotnet.exe'
} elseif (Test-Path -LiteralPath $localSdk) {
    $localSdk
} elseif (Test-Path -LiteralPath $redirectedSdk) {
    $redirectedSdk
} elseif ($installedDotnet) {
    $installedDotnet.Source
} else {
    throw 'Install the .NET 10 SDK, or set DOTNET_ROOT to its installation folder.'
}

$localState = Join-Path $projectRoot '.local'
$sessionEnvironment = @{
    DOTNET_ROOT = Split-Path -Parent $dotnetExecutable
    DOTNET_CLI_HOME = Join-Path $localState 'dotnet-cli'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    APPDATA = Join-Path $localState 'appdata'
    LOCALAPPDATA = Join-Path $localState 'localappdata'
    NUGET_PACKAGES = Join-Path $localState 'nuget-packages'
}
$previousEnvironment = @{}
try {
    foreach ($entry in $sessionEnvironment.GetEnumerator()) {
        $previousEnvironment[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key, 'Process')
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
    }
    New-Item -ItemType Directory -Force -Path $env:APPDATA, $env:LOCALAPPDATA | Out-Null
    & $dotnetExecutable @args
    $dotnetExitCode = $LASTEXITCODE
} finally {
    foreach ($entry in $previousEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
    }
}
exit $dotnetExitCode
