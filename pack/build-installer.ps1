# 一键出安装器：引擎缓存 → agent 冻结 → self-contained 发布 → 组装 staging → Inno Setup 编译。
# 想跳过慢步骤：-SkipEngines / -SkipAgent / -NoInstaller（只组 staging）。
param(
    [switch]$SkipEngines,
    [switch]$SkipAgent,
    [switch]$IncludeGhostscript,
    [switch]$NoInstaller,
    [switch]$Clean
)
. "$PSScriptRoot\_common.ps1"

$version = Get-AppVersion
Write-Step "强哥小秘 $version 打包开始（缓存目录 $PackRoot）"
if ($Clean) {
    if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
}
foreach ($d in @($PackRoot, $PublishDir, $OutDir)) { Ensure-Dir $d | Out-Null }

if (-not $SkipEngines) {
    & (Join-Path $PSScriptRoot 'fetch-engines.ps1') -IncludeGhostscript:$IncludeGhostscript
}
if (-not $SkipAgent) {
    & (Join-Path $PSScriptRoot 'freeze-agent.ps1')
}
foreach ($need in @('ffmpeg\ffmpeg.exe', 'libreoffice\program\soffice.exe')) {
    if (-not (Test-Path (Join-Path $EnginesDir $need))) { throw "引擎没备齐：缺 tools\$need" }
}

Write-Step 'dotnet publish（self-contained win-x64，收件人不用装 .NET）'
& dotnet publish (Join-Path $RepoRoot 'src\QiangAssistant.App\QiangAssistant.App.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=none -p:UseAppHost=true -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }
if (-not (Test-Path (Join-Path $PublishDir 'QiangAssistant.exe'))) { throw '发布产物里没有 QiangAssistant.exe' }

# 不再往 staging 里复制一遍 1.4GB：Inno 的 [Files] 直接从各缓存目录取，装完才合成
$agentDir = Join-Path $AgentDist 'qiang-agent'
if (-not (Test-Path (Join-Path $agentDir 'qiang-agent.exe'))) { throw "agent 没冻结：缺 $agentDir\qiang-agent.exe" }
$plan = [ordered]@{
    '应用 self-contained' = $PublishDir
    'tools\ffmpeg'        = (Join-Path $EnginesDir 'ffmpeg')
    'tools\libreoffice'   = (Join-Path $EnginesDir 'libreoffice')
    'tools\7zip'          = (Join-Path $EnginesDir '7zip')
    'tools\agent'         = $agentDir
}
$gsDir = Join-Path $EnginesDir 'gs'
if (Test-Path (Join-Path $gsDir 'bin\gswin64c.exe')) { $plan['tools\gs'] = $gsDir }

Write-Host '    安装器内容（未压缩）：'
$total = 0.0
foreach ($k in $plan.Keys) {
    $mb = Get-DirSizeMB $plan[$k]
    $total += $mb
    Write-Host ("      {0,-22} {1,9}MB" -f $k, $mb)
}
Write-Host ("      {0,-22} {1,9}MB" -f '合计', [math]::Round($total, 1))

if ($NoInstaller) { Write-Step '素材齐了；去掉 -NoInstaller 才会编译安装器'; return }

Write-Step 'Inno Setup 编译'
# 简体中文向导文案不在 Inno 官方发行包里；拿不到就用英文向导（安装功能不受影响）。
# 按 Inno 版本标签取：main 分支已是 Inno 7 的 .isl，消息项和 6.x 对不上，ISCC 会直接报错。
try {
    Invoke-Download 'https://raw.githubusercontent.com/jrsoftware/issrc/is-6_7_3/Files/Languages/Unofficial/ChineseSimplified.isl' (Join-Path $PSScriptRoot 'languages\ChineseSimplified.isl')
} catch { Write-Host "    语言包没下到，安装器将用英文向导" }
$iscc = $env:QIANG_ISCC
if (-not $iscc) {
    $iscc = @('C:\Program Files (x86)\Inno Setup 6\ISCC.exe', 'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')) |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) {
    throw '没找到 Inno Setup 编译器。装一下：winget install --id JRSoftware.InnoSetup -e （或设 QIANG_ISCC 指向 ISCC.exe）'
}
& $iscc "/DAppVersion=$version" "/DPublish=$PublishDir" "/DEngines=$EnginesDir" "/DAgent=$agentDir" "/DLic=$(Join-Path $PSScriptRoot 'licenses')" "/DOutDir=$OutDir" "/DRepo=$RepoRoot" "/DPackRoot=$PSScriptRoot" (Join-Path $PSScriptRoot 'qiang.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC 失败，退出码 $LASTEXITCODE" }

$setup = Get-ChildItem $OutDir -Filter "QiangAssistant-Setup-$version.exe" | Select-Object -First 1
if (-not $setup) { throw "编译说成功了，但 $OutDir 里没找到安装器" }
$sha = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash
Write-Step ("安装器就绪：{0}  {1}MB" -f $setup.FullName, [math]::Round($setup.Length / 1MB, 1))
Write-Host "    SHA256 $sha"
