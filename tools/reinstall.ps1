$ErrorActionPreference = 'Continue'
Get-Process QiangAssistant -ErrorAction SilentlyContinue | ForEach-Object { "stopping app pid=$($_.Id)"; $_.CloseMainWindow() | Out-Null }
Start-Sleep -Seconds 3
Get-Process QiangAssistant -ErrorAction SilentlyContinue | ForEach-Object { "hard kill app pid=$($_.Id)"; Stop-Process -Id $_.Id -Force }
Get-Process qiang-agent -ErrorAction SilentlyContinue | ForEach-Object { "kill agent pid=$($_.Id)"; Stop-Process -Id $_.Id -Force }
Start-Sleep -Seconds 2
$exe = '.pack\out\QiangAssistant-Setup-0.9.0.exe'
"installer: $((Resolve-Path $exe).Path) $((Get-Item $exe).Length) bytes"
$p = Start-Process -FilePath (Resolve-Path $exe).Path -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
"installer exit=$($p.ExitCode)"
Start-Sleep -Seconds 2
Get-Process QiangAssistant -ErrorAction SilentlyContinue | ForEach-Object { "app running pid=$($_.Id)" }
