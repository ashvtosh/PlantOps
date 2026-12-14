$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$packageRoot = Join-Path $projectRoot '.local\azure-publish'
$archive = Join-Path $projectRoot '.local\plantops-azure.zip'
if (Test-Path -LiteralPath $packageRoot) {
    # A fresh directory prevents old application/static assets from entering a deployment.
    $packageRoot = Join-Path $projectRoot ('.local\azure-publish-' + [Guid]::NewGuid().ToString('N'))
}
Push-Location (Join-Path $projectRoot 'frontend')
try {
    & npm run build
    if ($LASTEXITCODE -ne 0) { throw 'Frontend build failed.' }
} finally { Pop-Location }
Push-Location $projectRoot
try {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dotnet.ps1') publish .\backend\PlantOps.Api --configuration Release --configfile .\NuGet.Config --maxcpucount:1 --output $packageRoot
    if ($LASTEXITCODE -ne 0) { throw 'API publish failed.' }
    $webRoot = Join-Path $packageRoot 'wwwroot'
    [IO.Directory]::CreateDirectory($webRoot) | Out-Null
    Copy-Item -Path (Join-Path $projectRoot 'frontend\dist\*') -Destination $webRoot -Recurse
    if (Test-Path -LiteralPath (Join-Path $packageRoot 'appsettings.Local.json')) { throw 'Private local settings must never enter the deployment package.' }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # ZipArchive writes forward slash paths for extraction on Linux.
    $fileStream = [IO.File]::Open($archive, [IO.FileMode]::Create)
    $zip = [IO.Compression.ZipArchive]::new($fileStream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem -LiteralPath $packageRoot -Recurse -File) {
            $entry = $file.FullName.Substring($packageRoot.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose(); $fileStream.Dispose() }
    [IO.File]::WriteAllText((Join-Path $projectRoot '.local\azure-publish-path.txt'), $packageRoot)
    Write-Output 'Azure package prepared in ignored .local/plantops-azure.zip. No Azure resources changed.'
} finally { Pop-Location }
