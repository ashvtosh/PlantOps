# Render decoded cloud credentials privately; never print password values.
$ErrorActionPreference='Stop'
$projectRoot=Split-Path -Parent $PSScriptRoot
$folder=Join-Path $projectRoot '.local\azure'
$accounts=Get-Content -LiteralPath (Join-Path $folder 'demo-accounts.json') -Raw | ConvertFrom-Json
if(@($accounts).Count -ne 2 -or @($accounts | Where-Object {$_.role -in @('Operator','Supervisor') -and $_.email -and $_.password}).Count -ne 2){throw 'Expected the two configured cloud demo accounts.'}
$text="AZURE / ONLINE DEMO CREDENTIALS - DO NOT SHARE OR COMMIT`r`nSign-in URL: https://plantops-demo-ashutosh-1128-g2ekhegce7g7e7en.centralindia-01.azurewebsites.net/`r`n`r`nUse this file for the Azure website. Localhost/Docker uses .local/demo-accounts.txt in the project root.`r`nCopy only the exact value after 'Password: ', without quotes or extra spaces.`r`n`r`n"
$text += ($accounts | ForEach-Object {"Role: $($_.role)`r`nEmail: $($_.email)`r`nPassword: $($_.password)"}) -join "`r`n`r`n"
[IO.File]::WriteAllText((Join-Path $folder 'demo-accounts.txt'),$text+"`r`n",(New-Object Text.UTF8Encoding($false)))
Write-Output 'Private cloud credential guide updated; password values unchanged.'
