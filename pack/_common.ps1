# 打包脚本共用配置。所有中间产物落在仓库根的 .pack\（已 gitignore），最终安装器在 .pack\out\。
# 用 QIANG_PACK_ROOT 可以把缓存挪到别的盘（LibreOffice + agent 冻结产物有 1GB 上下）。
$ErrorActionPreference = 'Stop'
# 脚本里有中文提示，重定向到日志时按 UTF-8 写，否则落成 GBK 乱码
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$RepoRoot = Split-Path -Parent $PSScriptRoot
if ($env:QIANG_PACK_ROOT) { $PackRoot = $env:QIANG_PACK_ROOT } else { $PackRoot = Join-Path $RepoRoot '.pack' }

$EnginesDir = Join-Path $PackRoot 'engines'
$AgentDist  = Join-Path $PackRoot 'agent'
$PublishDir = Join-Path $PackRoot 'publish'
$OutDir     = Join-Path $PackRoot 'out'

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }

function Ensure-Dir([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { New-Item -ItemType Directory -Force -Path $p | Out-Null }
    $p
}

function Get-AppVersion {
    $props = Join-Path $RepoRoot 'Directory.Build.props'
    $m = [regex]::Match((Get-Content -LiteralPath $props -Raw), '<Version>([^<]+)</Version>')
    if (-not $m.Success) { throw "Directory.Build.props 里没有 <Version>，装不了包" }
    $m.Groups[1].Value
}

# 下载并缓存；已存在就跳过（-Force 重下）。用 curl.exe：Invoke-WebRequest 在大文件上会走进度条慢一个数量级。
function Invoke-Download([string]$url, [string]$dest, [switch]$Force) {
    if ((Test-Path -LiteralPath $dest) -and -not $Force) {
        Write-Host "    cached: $dest"
        return
    }
    Ensure-Dir (Split-Path -Parent $dest) | Out-Null
    Write-Host "    GET $url"
    $tmp = "$dest.part"
    # GitHub release 走 HTTP/2 会在几十兆处把流掐掉（curl 92），境内更明显；http1.1 + 断点续传 + 全错误重试才扛得住。
    & curl.exe -sSL --fail --http1.1 -C - --retry 6 --retry-all-errors --retry-delay 3 -o $tmp $url
    if ($LASTEXITCODE -ne 0) { throw "下载失败（curl 退出码 $LASTEXITCODE）: $url" }
    Move-Item -LiteralPath $tmp -Destination $dest -Force
}

function Get-DirSizeMB([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return 0 }
    $sum = (Get-ChildItem -LiteralPath $p -Recurse -File -ErrorAction SilentlyContinue |
        Measure-Object -Property Length -Sum).Sum
    if ($null -eq $sum) { $sum = 0 }
    [math]::Round($sum / 1MB, 1)
}

# robocopy 的退出码 0~7 都算成功，8 以上才是错误
function Invoke-Robocopy([string]$src, [string]$dst, [string[]]$extra) {
    Ensure-Dir $dst | Out-Null
    $all = @($src, $dst, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1')
    if ($extra) { $all += $extra }
    & robocopy.exe @all | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy 失败（退出码 $LASTEXITCODE）: $src -> $dst" }
}
