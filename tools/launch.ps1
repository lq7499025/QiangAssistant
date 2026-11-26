$exe = "$env:LOCALAPPDATA\Programs\QiangAssistant\QiangAssistant.exe"
"log tail:"; Get-Content "$env:LOCALAPPDATA\Programs\QiangAssistant\install_log.txt" -Tail 6 -ErrorAction SilentlyContinue
Start-Process -FilePath $exe
Start-Sleep -Seconds 6
Get-Process QiangAssistant -ErrorAction SilentlyContinue | ForEach-Object { "app running pid=$($_.Id) path=$($_.Path)" }
