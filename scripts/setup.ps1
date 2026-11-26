# 强哥小秘 · 环境安装脚本
# 用法: powershell -ExecutionPolicy Bypass -File scripts\setup.ps1
$ErrorActionPreference = "Stop"

# dotnet PATH 回退（winget 安装后旧会话可能取不到）
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    if (Test-Path "C:\Program Files\dotnet\dotnet.exe") { $env:Path += ";C:\Program Files\dotnet" }
}
$root = Split-Path -Parent $PSScriptRoot
Write-Host "==> 强哥小秘 环境安装" -ForegroundColor DarkYellow

function Test-Cmd($name) { return [bool](Get-Command $name -ErrorAction SilentlyContinue) }

# 1. .NET SDK
if (Test-Cmd dotnet) {
    Write-Host "[OK] .NET SDK: $(dotnet --version)"
} else {
    Write-Host "[..] 安装 .NET 8 SDK (winget)"
    winget install --id Microsoft.DotNet.SDK.8 -e --accept-source-agreements --accept-package-agreements --silent
}

# 2. Python 3.12
$py = $null
foreach ($c in @("$env:LOCALAPPDATA\Programs\Python\Python312\python.exe", "C:\Python312\python.exe", "C:\Program Files\Python312\python.exe")) {
    if (Test-Path $c) { $py = $c; break }
}
if (-not $py -and (Test-Cmd python) -and ((python --version 2>&1) -match "3\.1")) { $py = "python" }
if (-not $py) {
    Write-Host "[..] 安装 Python 3.12 (winget)"
    winget install --id Python.Python.3.12 -e --accept-source-agreements --accept-package-agreements --silent
    $py = "$env:LOCALAPPDATA\Programs\Python\Python312\python.exe"
}
Write-Host "[OK] Python: $(& $py --version)"

# 3. FFmpeg（可选，视频功能需要）
if (Test-Cmd ffmpeg) { Write-Host "[OK] FFmpeg 已安装" }
else {
    Write-Host "[!!] 未检测到 FFmpeg。视频压缩/录屏需要它。可执行:" -ForegroundColor Yellow
    Write-Host "     winget install --id Gyan.FFmpeg -e" -ForegroundColor Yellow
}

# 4. 7-Zip（可选，7z/rar 解压需要）
if (Test-Path "C:\Program Files\7-Zip\7z.exe") { Write-Host "[OK] 7-Zip 已安装" }
else { Write-Host "[..] 未检测到 7-Zip（仅影响 7z/rar 解压，ZIP 不需要）" -ForegroundColor Yellow }

# 5. 构建 .NET 解决方案
Write-Host "[..] dotnet build"
dotnet build "$root\QiangAssistant.sln" -v q --nologo
if ($LASTEXITCODE -ne 0) { throw "构建失败" }

# 6. Python venv + 依赖
Write-Host "[..] 创建 agent/.venv 并安装依赖（首次约 5-10 分钟）"
Push-Location "$root\agent"
if (-not (Test-Path ".venv")) { & $py -m venv .venv }
& ".venv\Scripts\python.exe" -m pip install --quiet --upgrade pip
& ".venv\Scripts\python.exe" -m pip install --quiet -r requirements.txt
& ".venv\Scripts\python.exe" -m playwright install chromium
Pop-Location
Write-Host "[OK] Python Agent 依赖就绪"

# 7. 测试夹具
Write-Host "[..] 生成测试夹具"
& "$root\src\QiangAssistant.Cli\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.Cli.exe" make-fixtures --out "$root\tests\fixtures"

Write-Host ""
Write-Host "安装完成。运行 scripts\dev.ps1 启动强哥小秘。" -ForegroundColor Green
