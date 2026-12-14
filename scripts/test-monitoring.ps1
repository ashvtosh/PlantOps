# Exercise the real Azure Monitor exporter against a local ingestion receiver; no Azure resource.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$names=@('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT','ASPNETCORE_URLS','ConnectionStrings__PlantOps','Simulator__Enabled','Notifications__Enabled','Monitoring__Enabled','Monitoring__SamplingRatio','APPLICATIONINSIGHTS_CONNECTION_STRING','APPLICATIONINSIGHTS_STATSBEAT_DISABLED','APPLICATIONINSIGHTS_SDKSTATS_DISABLED','OTEL_BSP_SCHEDULE_DELAY','DataProtection__KeyPath')
$previous=@{}; foreach($name in $names){$previous[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
$receiver=$null; $api=$null
$folder=Join-Path $root '.local\monitoring-test'
[IO.Directory]::CreateDirectory($folder) | Out-Null
Push-Location $root
try {
    & powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\dotnet.ps1 build PlantOps.sln -c Release --configfile NuGet.Config --maxcpucount:1
    if($LASTEXITCODE -ne 0){throw 'Monitoring test build failed.'}
    foreach($port in @(5090,5091)) {
        $probe=[Net.Sockets.TcpClient]::new()
        try{try{$null=$probe.ConnectAsync('127.0.0.1',$port).Wait(500)}catch{};if($probe.Connected){throw "Monitoring test port $port is busy."}}finally{$probe.Dispose()}
    }
    $sdk=Join-Path $env:USERPROFILE 'Documents\Codex\tools\dotnet\dotnet.exe'
    if(-not(Test-Path -LiteralPath $sdk)){$sdk=(Get-Command dotnet -CommandType Application).Source}
    $env:ASPNETCORE_ENVIRONMENT='Development'; $env:DOTNET_ENVIRONMENT='Development'
    $env:Monitoring__Enabled='false'; $env:Notifications__Enabled='false'; $env:Simulator__Enabled='false'
    $env:ASPNETCORE_URLS='http://127.0.0.1:5091'
    $receiver=Start-Process -FilePath $sdk -ArgumentList @('bin\Release\net10.0\PlantOps.WebhookReceiver.dll') -WorkingDirectory (Join-Path $root 'tests\PlantOps.WebhookReceiver') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $folder 'receiver.log') -RedirectStandardError (Join-Path $folder 'receiver-error.log')
    $settings=Get-Content -LiteralPath backend/PlantOps.Api/appsettings.Local.json -Raw | ConvertFrom-Json
    $env:ConnectionStrings__PlantOps=$settings.ConnectionStrings.PlantOps
    $env:APPLICATIONINSIGHTS_STATSBEAT_DISABLED='true'; $env:APPLICATIONINSIGHTS_SDKSTATS_DISABLED='true'
    $env:APPLICATIONINSIGHTS_CONNECTION_STRING='InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=http://127.0.0.1:5091/'
    $env:Monitoring__Enabled='true'; $env:Monitoring__SamplingRatio='1'; $env:OTEL_BSP_SCHEDULE_DELAY='500'
    $env:DataProtection__KeyPath=Join-Path $folder 'keys'
    $env:ASPNETCORE_URLS='http://127.0.0.1:5090'
    $api=Start-Process -FilePath $sdk -ArgumentList @('bin\Release\net10.0\PlantOps.Api.dll') -WorkingDirectory (Join-Path $root 'backend\PlantOps.Api') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $folder 'api.log') -RedirectStandardError (Join-Path $folder 'api-error.log')
    foreach($url in @('http://127.0.0.1:5091/health','http://127.0.0.1:5090/health/ready')) {
        for($attempt=0;$attempt -lt 40;$attempt++) {
            if($api.HasExited -or $receiver.HasExited){throw 'Monitoring test service exited; inspect private error logs.'}
            try{$null=Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 2;break}catch{if($attempt -eq 39){throw 'Monitoring test service was not ready.'};Start-Sleep -Milliseconds 500}
        }
    }
    try{$null=Invoke-WebRequest 'http://127.0.0.1:5090/api/access/operator?probe=private-query-canary' -UseBasicParsing -TimeoutSec 10}catch{if([int]$_.Exception.Response.StatusCode -ne 401){throw}}
    $captured=$null
    for($attempt=0;$attempt -lt 40;$attempt++) {
        $captured=Invoke-RestMethod 'http://127.0.0.1:5091/telemetry' -TimeoutSec 5
        if(@($captured | Where-Object {$_.data.baseType -eq 'RequestData'}).Count -gt 0){break}
        Start-Sleep -Milliseconds 500
    }
    if(@($captured | Where-Object {$_.data.baseType -eq 'RequestData'}).Count -eq 0){throw 'The Azure Monitor SDK did not export request telemetry to the local receiver.'}
    $json=$captured | ConvertTo-Json -Depth 25
    if($json -match 'private-query-canary|[?]probe='){throw 'Private query text appeared in exported telemetry.'}
    [IO.File]::WriteAllText((Join-Path $folder 'export-proof.json'),$json,(New-Object Text.UTF8Encoding($false)))
    Write-Output 'Real Azure Monitor exporter verified against loopback ingestion; request telemetry arrived without private query text. No Azure resources used.'
} finally {
    foreach($child in @($api,$receiver)){if($child -and -not $child.HasExited){Stop-Process -Id $child.Id -Force}}
    foreach($name in $names){[Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')}
    Pop-Location
}
