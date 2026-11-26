# 强哥小秘 · 一键测试：单元测试 + 文件工具冒烟（CLI）
# 用法: powershell -ExecutionPolicy Bypass -File scripts\test.ps1
$ErrorActionPreference = "Continue"

# dotnet PATH 回退（winget 安装后旧会话可能取不到）
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    if (Test-Path "C:\Program Files\dotnet\dotnet.exe") { $env:Path += ";C:\Program Files\dotnet" }
}
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$root = Split-Path -Parent $PSScriptRoot
$fail = 0

Write-Host "==> 1. 单元测试 (xUnit)" -ForegroundColor DarkYellow
dotnet test "$root\tests\QiangAssistant.Tests\QiangAssistant.Tests.csproj" --nologo
if ($LASTEXITCODE -ne 0) { $fail++ }

Write-Host "==> 2. 文件工具冒烟（真实执行）" -ForegroundColor DarkYellow
$cli = "$root\src\QiangAssistant.Cli\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.Cli.exe"
if (-not (Test-Path $cli)) { dotnet build "$root\src\QiangAssistant.Cli\QiangAssistant.Cli.csproj" -v q --nologo }

$fixtureDir = "$root\tests\fixtures"
$requiredFixtures = @("sample.jpg", "sample.pdf", "sample.zip")
$missingFixture = $requiredFixtures | Where-Object { -not (Test-Path (Join-Path $fixtureDir $_)) } | Select-Object -First 1
if ($missingFixture) { & $cli make-fixtures --out $fixtureDir | Out-Null }
$tmp = Join-Path $env:TEMP ("qiang_smoke_" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $tmp | Out-Null

function Assert-Tool($desc, $toolArgs) {
    $out = (& $cli @toolArgs) | Out-String | ConvertFrom-Json
    if ($out.success) { Write-Host "[PASS] $desc" -ForegroundColor Green }
    else { Write-Host "[FAIL] $desc => $($out.error)" -ForegroundColor Red; $script:fail++ }
}

Copy-Item "$root\tests\fixtures\sample.jpg" "$tmp\a.jpg"
Assert-Tool "图片压缩" @("run", "file.image.compress", "--target", "$tmp\a.jpg")
Assert-Tool "转 WebP" @("run", "file.image.convert.webp", "--target", "$tmp\a.jpg")
Copy-Item "$root\tests\fixtures\sample.mp4" "$tmp\a.mp4" -ErrorAction SilentlyContinue
if (Test-Path "$tmp\a.mp4") { Assert-Tool "视频压缩" @("run", "file.video.compress", "--target", "$tmp\a.mp4") }
else { Write-Host "[SKIP] 视频压缩（无 ffmpeg 夹具）" -ForegroundColor Yellow }
Copy-Item "$root\tests\fixtures\sample.zip" "$tmp\sample.zip"
Copy-Item "$root\tests\fixtures\sample.pdf" "$tmp\sample.pdf"
Assert-Tool "解压 ZIP" @("run", "file.unzip.here", "--target", "$tmp\sample.zip")
Assert-Tool "PDF 转长图" @("run", "file.pdf_to_long_image", "--target", "$tmp\sample.pdf")

Write-Host ""
if ($fail -eq 0) { Write-Host "全部通过。" -ForegroundColor Green } else { Write-Host "$fail 项失败。" -ForegroundColor Red }
Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
exit $fail
