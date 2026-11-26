# 强哥小秘 · 开发启动脚本：Python Agent Service + WPF 悬浮球
# 用法: powershell -ExecutionPolicy Bypass -File scripts\dev.ps1
$ErrorActionPreference = "Stop"

# dotnet PATH 回退（winget 安装后旧会话可能取不到）
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    if (Test-Path "C:\Program Files\dotnet\dotnet.exe") { $env:Path += ";C:\Program Files\dotnet" }
}
$root = Split-Path -Parent $PSScriptRoot

# 1. 启动 Agent 服务（仅监听 127.0.0.1）
$agentPy = "$root\agent\.venv\Scripts\python.exe"
if (-not (Test-Path $agentPy)) { $agentPy = "python" }
Write-Host "[..] 启动 Python Agent Service (127.0.0.1:17777)"
Start-Process -WindowStyle Hidden -FilePath $agentPy -ArgumentList "`"$root\agent\server.py`" --port 17777" -WorkingDirectory "$root\agent"

# 等待就绪
$ok = $false
for ($i = 0; $i -lt 20; $i++) {
    try {
        $r = Invoke-RestMethod "http://127.0.0.1:17777/health" -TimeoutSec 2
        if ($r.status -eq "ok") { $ok = $true; break }
    } catch { Start-Sleep -Milliseconds 500 }
}
if ($ok) { Write-Host "[OK] Agent 服务已就绪: $($r.capabilities | ConvertTo-Json -Compress)" }
else { Write-Host "[!!] Agent 服务未响应（浏览器/OCR 能力不可用，悬浮球仍可运行）" -ForegroundColor Yellow }

# 2. 启动悬浮球（前台运行；Ctrl+C 或右键小秘→退出）
Write-Host "[..] 启动小秘悬浮球"
$app = "$root\src\QiangAssistant.App\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.exe"
if (-not (Test-Path $app)) { dotnet build "$root\src\QiangAssistant.App\QiangAssistant.App.csproj" -v q --nologo }
Start-Process -FilePath $app
Write-Host "[OK] 强哥小秘已启动（桌面上找橙色小球）" -ForegroundColor Green
