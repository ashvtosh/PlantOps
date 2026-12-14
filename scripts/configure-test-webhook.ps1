param([switch]$Disable)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$settingsFile = Join-Path $root 'backend\PlantOps.Api\appsettings.Local.json'
$receiverFile = Join-Path $root '.local\webhook-receiver.json'
if (-not (Test-Path -LiteralPath $settingsFile)) { throw 'Initialize local persistence first.' }
$settings = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
if ($Disable) {
    $notificationSettings = @{ Enabled = $false; Endpoint = '' }
} else {
    if (-not (Test-Path -LiteralPath $receiverFile)) { throw 'A private test receiver has not been created yet.' }
    $receiver = Get-Content -LiteralPath $receiverFile -Raw | ConvertFrom-Json
    $endpoint = [uri]$receiver.endpoint
    if ($endpoint.Scheme -ne 'https' -or $endpoint.Host -ne 'webhook.site') { throw 'Expected the approved HTTPS test receiver.' }
    $notificationSettings = @{ Enabled = $true; Endpoint = $receiver.endpoint; AllowInsecureLoopback = $false }
}
$settings | Add-Member -NotePropertyName Notifications -NotePropertyValue $notificationSettings -Force
$json = $settings | ConvertTo-Json -Depth 20
[IO.File]::WriteAllText($settingsFile, $json, (New-Object Text.UTF8Encoding($false)))
Write-Output $(if ($Disable) { 'Webhook sending disabled in private local configuration.' } else { 'Approved free test receiver configured privately. Only newly raised alerts will be queued.' })
Write-Output 'Restart the backend to load the configuration. The receiver URL was not printed.'
