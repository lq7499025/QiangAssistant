# 把 Python Agent 冻结成免依赖的 tools\agent\qiang-agent.exe，并就地冒烟一次 /health。
# 复用 agent\.venv（开发依赖都在里面），只额外装 PyInstaller。
param(
    [switch]$SkipSmoke,
    [switch]$Force
)
. "$PSScriptRoot\_common.ps1"

$venv = Join-Path $RepoRoot 'agent\.venv'
$py = Join-Path $venv 'Scripts\python.exe'
if (-not (Test-Path $py)) { throw "缺少虚拟环境 $venv（先跑 scripts\setup.ps1）" }

Write-Step 'PyInstaller'
# 幂等：已装则秒退，未装则装。不用探测命令判断——native 命令的 stderr 在 Stop 模式下会变成终止错误
& $py -m pip install -r (Join-Path $RepoRoot 'agent\requirements-build.txt')
if ($LASTEXITCODE -ne 0) { throw 'PyInstaller 安装失败' }

$dist = $AgentDist
$exePath = Join-Path (Join-Path $dist 'qiang-agent') 'qiang-agent.exe'
# 「冻结过就跳过」不能只看 exe 在不在——agent 源码改完之后上一次的 exe 照样在，
# 于是旧行为被悄悄打进安装器：桌面上跑的还是老逻辑，人却在新代码里找 bug。
# 2026-09-25 真踩过（改完 browser_agent.py 出的包，冻结产物是 1 小时前那份）。
$stale = $true
if ((Test-Path $exePath) -and -not $Force) {
    $exeTime = (Get-Item $exePath).LastWriteTime
    $srcs = @(Get-ChildItem (Join-Path $RepoRoot 'agent') -File |
              Where-Object { $_.Extension -in '.py', '.txt' -and $_.Name -notlike 'test_*' -and $_.Name -ne 'agent.log' })
    $srcs += Get-Item (Join-Path $PSScriptRoot 'qiang-agent.spec')
    $newer = @($srcs | Where-Object { $_.LastWriteTime -gt $exeTime } | ForEach-Object Name)
    if ($newer.Count -eq 0) {
        $stale = $false
        Write-Host "    已冻结过且不比任何源码旧（exe $exeTime，-Force 可重来）"
    } else {
        Write-Host ("    冻结产物比源码旧，重冻。改动：{0}" -f ($newer -join '、'))
    }
}
if ($stale) {
    Write-Step '冻结 agent（含 Playwright node driver，不含 Chromium 本体）'
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    & $py -m PyInstaller --noconfirm --clean --distpath $dist --workpath (Join-Path $PackRoot 'agent-build') (Join-Path $PSScriptRoot 'qiang-agent.spec')
    if ($LASTEXITCODE -ne 0) { throw "PyInstaller 失败，退出码 $LASTEXITCODE" }
}
if (-not (Test-Path $exePath)) { throw "冻结后没有 $exePath" }
Write-Host ("    产物 {0}MB：{1}" -f (Get-DirSizeMB (Join-Path $dist 'qiang-agent')), $exePath)

if ($SkipSmoke) { return }

Write-Step '冒烟：起进程 → 探 /health → 关掉'
$port = 17788
$proc = Start-Process -FilePath $exePath -ArgumentList "--port $port" -PassThru -WindowStyle Hidden
try {
    $body = $null
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 1000
        try {
            $body = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:$port/health" -TimeoutSec 3).Content
            break
        } catch { }
    }
    if (-not $body) { throw '60 秒内 /health 没起来' }
    Write-Host "    $body"
    $caps = ($body | ConvertFrom-Json).capabilities
    if (-not $caps.ocr -or -not $caps.doc) { throw "冻结后能力不全：ocr=$($caps.ocr) doc=$($caps.doc)" }
    # 新引擎按类型分流：doc_engine 应为 hybrid（有 pdf2docx）或 fast（仅快速路径），不能再死等 pdf2docx
    if ($caps.doc_engine -notin @('hybrid', 'fast')) { throw "冻结后文档引擎不对：doc_engine=$($caps.doc_engine)（检查 qiang-agent.spec 是否收了 pymupdf/docx）" }
    if (-not $caps.doc_warm) { Write-Host "    提示：文档引擎未预热，首次转换会稍慢" }
    # AI 浏览器的两条腿：node driver 得在包里，浏览器本体走系统 Edge/Chrome 的 channel。
    # 缺 driver 时 import playwright 照样成功、只在真正启动浏览器那一刻炸，所以必须在这里卡住。
    $nodeDriver = Get-ChildItem -Path (Join-Path $dist 'qiang-agent') -Recurse -Filter 'node.exe' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match 'playwright.driver' } | Select-Object -First 1
    if (-not $nodeDriver) { throw '冻结产物里没有 playwright/driver/node.exe（qiang-agent.spec 的 collect_data_files 漏了）' }
    Write-Host ("    Playwright driver：{0}" -f $nodeDriver.FullName.Substring($dist.Length))
    if (-not $caps.browser) { throw "冻结后 browser 能力没起来：检查 driver、以及本机有没有 Edge/Chrome" }

    # epub 转 PDF 靠冻结产物里的 pymupdf 排版。和 PDF→Word 同一个坑：漏收依赖时 /health 照样是 ok，
    # 只在用户点「转 PDF」那一刻才炸，所以这里用一真段中文 XHTML 跑通整条链路。
    Write-Step '冒烟：/doc/html_to_pdf 排出真 PDF'
    $xhtml = Join-Path $env:TEMP 'qiang_smoke_book.xhtml'
    $smokePdf = Join-Path $env:TEMP 'qiang_smoke_book.pdf'
    Remove-Item $smokePdf -ErrorAction SilentlyContinue
    # 带中文：字体子集化只在真有中文字形时才暴露问题，纯 ASCII 的样本会假装一切正常。
    # 不用 Set-Content -Encoding UTF8：PowerShell 5.1 会写 BOM，而 C# 那边是无 BOM 写的，两边要保持一致。
    [IO.File]::WriteAllText($xhtml, '<html><body><div class="cover"><h1 class="book">冒烟测试</h1></div><h2>第一章 开场</h2><p>这一段用来验证冻结后的排版组件真的能把中文排成可选中、自动分页的 PDF。</p></body></html>', (New-Object Text.UTF8Encoding $false))
    $pdfResp = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/doc/html_to_pdf" -ContentType 'application/json; charset=utf-8' `
        -Body (@{ html_path = $xhtml; out_path = $smokePdf; page_size = 'a5' } | ConvertTo-Json -Compress) -TimeoutSec 120
    Remove-Item $xhtml -ErrorAction SilentlyContinue
    if ($pdfResp.error) { throw "冻结后排版失败：$($pdfResp.error)" }
    if (-not (Test-Path $smokePdf) -or (Get-Item $smokePdf).Length -lt 1024) { throw "冻结后 /doc/html_to_pdf 没产出有效 PDF（检查 qiang-agent.spec 是否收了 pymupdf）" }
    Write-Host ("    排版产物 {0}KB：{1}" -f [math]::Round((Get-Item $smokePdf).Length / 1KB), $pdfResp.output_path)
    Remove-Item $smokePdf -ErrorAction SilentlyContinue
} finally {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    Get-Process -Name qiang-agent -ErrorAction SilentlyContinue | Stop-Process -Force
}
Write-Step 'agent 冻结完成'
