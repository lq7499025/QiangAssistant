# 收集随包自带的转换引擎到 .pack\engines\，布局与安装目录下的 tools\ 一一对应。
# 幂等：已备好的引擎跳过，-Force 重下。LibreOffice 默认从本机已装的那份复制（690MB 下载换成一次本地拷贝）。
#   另一条路：下载 LibreOffice 官方 MSI 后 msiexec /a xxx.msi /qn TARGETDIR=... 抽出来，用 -LibreOfficeSource 指过去。
param(
    [switch]$Force,
    [string]$LibreOfficeSource = $env:QIANG_LIBREOFFICE_SRC,
    [switch]$IncludeGhostscript
)
. "$PSScriptRoot\_common.ps1"

Ensure-Dir $EnginesDir | Out-Null
$manifest = @()

# ---------------- FFmpeg ----------------
$ffmpegDst = Join-Path $EnginesDir 'ffmpeg'
if ($Force -or -not (Test-Path (Join-Path $ffmpegDst 'ffmpeg.exe'))) {
    Write-Step 'FFmpeg (BtbN win64 GPL shared)'
    $zip = Join-Path $PackRoot 'dl\ffmpeg-gpl-shared.zip'
    Invoke-Download 'https://github.com/BtbN/FFmpeg-Builds/releases/latest/download/ffmpeg-master-latest-win64-gpl-shared.zip' $zip -Force:$Force
    $un = Join-Path $PackRoot 'dl\ffmpeg-unpack'
    if (Test-Path $un) { Remove-Item $un -Recurse -Force }
    Expand-Archive -LiteralPath $zip -DestinationPath $un
    $bin = Get-ChildItem $un -Directory | Where-Object { $_.Name -like 'ffmpeg-*' } |
        ForEach-Object { Join-Path $_.FullName 'bin' } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $bin) { throw "解压后没找到 bin 目录: $un" }
    # 整个 bin\（ffmpeg.exe / ffprobe.exe / *.dll）一起走：ffprobe 必须和 ffmpeg 同目录，代码按兄弟进程找它
    if (Test-Path $ffmpegDst) { Remove-Item $ffmpegDst -Recurse -Force }
    Copy-Item $bin $ffmpegDst -Recurse
    Copy-Item (Join-Path (Split-Path -Parent $bin) 'LICENSE.txt') (Join-Path $ffmpegDst 'LICENSE-ffmpeg.txt') -ErrorAction SilentlyContinue
}
$manifest += "ffmpeg       $(Get-DirSizeMB $ffmpegDst)MB  $ffmpegDst"

# ---------------- LibreOffice ----------------
$loDst = Join-Path $EnginesDir 'libreoffice'
if ($Force -or -not (Test-Path (Join-Path $loDst 'program\soffice.exe'))) {
    Write-Step 'LibreOffice（headless 文档转换引擎）'
    if (-not $LibreOfficeSource) { $LibreOfficeSource = 'C:\Program Files\LibreOffice' }
    if (-not (Test-Path (Join-Path $LibreOfficeSource 'program\soffice.exe'))) {
        throw "找不到 LibreOffice 源目录：$LibreOfficeSource（用 -LibreOfficeSource 指定，或先装一份）"
    }
    if (Test-Path $loDst) { Remove-Item $loDst -Recurse -Force }
    # help/示例图集/扩展对 headless 转换没用，留着白占体积；用户配置由 -env:UserInstallation 临时目录提供，不随包走
    Invoke-Robocopy $LibreOfficeSource $loDst @('/XD', "$LibreOfficeSource\help", "$LibreOfficeSource\readmes",
        "$LibreOfficeSource\share\gallery", "$LibreOfficeSource\share\extensions")
}
$manifest += "libreoffice  $(Get-DirSizeMB $loDst)MB  $loDst"

# ---------------- 7-Zip（.7z / .tar / .gz 解压）----------------
$szDst = Join-Path $EnginesDir '7zip'
if ($Force -or -not (Test-Path (Join-Path $szDst '7z.exe'))) {
    Write-Step '7-Zip'
    $msi = Join-Path $PackRoot 'dl\7z-x64.msi'
    Invoke-Download 'https://www.7-zip.org/a/7z2501-x64.msi' $msi -Force:$Force
    $extract = Join-Path $PackRoot 'dl\7z-msi'
    if (Test-Path $extract) { Remove-Item $extract -Recurse -Force }
    Ensure-Dir $extract | Out-Null
    # 管理员抽取（/a）：只解文件，不往本机装
    Start-Process msiexec.exe -ArgumentList '/a', "`"$msi`"", '/qn', "TARGETDIR=`"$extract`"" -Wait
    $src = Get-ChildItem $extract -Recurse -Filter '7z.exe' | Select-Object -First 1
    if (-not $src) { throw "MSI 抽取后没找到 7z.exe：$extract" }
    if (Test-Path $szDst) { Remove-Item $szDst -Recurse -Force }
    Ensure-Dir $szDst | Out-Null
    $progDir = Split-Path -Parent $src.FullName
    Copy-Item (Join-Path $progDir '7z.exe'), (Join-Path $progDir '7z.dll') $szDst
    Copy-Item (Join-Path $progDir 'License.txt') (Join-Path $szDst 'License.txt') -ErrorAction SilentlyContinue
    if (-not (Test-Path (Join-Path $szDst 'License.txt'))) {
        Get-ChildItem $extract -Recurse -File -Include '*.txt' | ForEach-Object { Copy-Item $_.FullName (Join-Path $szDst 'License.txt'); break }
    }
}
$manifest += "7zip         $(Get-DirSizeMB $szDst)MB  $szDst"

# ---------------- Ghostscript（PDF 压缩，可选）----------------
if ($IncludeGhostscript) {
    $gsDst = Join-Path $EnginesDir 'gs'
    if ($Force -or -not (Test-Path (Join-Path $gsDst 'bin\gswin64c.exe'))) {
        Write-Step 'Ghostscript（PDF 压缩；AGPL，单独作为 tools\gs 进程调用）'
        $exe = Join-Path $PackRoot 'dl\ghostscript-setup.exe'
        Invoke-Download 'https://github.com/ArtifexSoftware/ghostpdl-downloads/releases/download/gs10040/gs10040w64.exe' $exe -Force:$Force
        $un = Join-Path $PackRoot 'dl\ghostscript'
        if (Test-Path $un) { Remove-Item $un -Recurse -Force }
        # NSIS 安装包不落到本机，用刚备好的 7z 抽出来
        & (Join-Path $szDst '7z.exe') x $exe "-o$un" -y | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Ghostscript 解压失败，退出码 $LASTEXITCODE" }
        # 这个 NSIS 包是平铺的（解压目录本身就是 gs 根），老版本会多套一层 gs10.xx.x；两种都要认。
        $inner = $un
        if (-not (Test-Path (Join-Path $un 'bin\gswin64c.exe'))) {
            $found = Get-ChildItem $un -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'bin\gswin64c.exe') } | Select-Object -First 1
            if ($found) { $inner = $found.FullName }
        }
        if (-not (Test-Path (Join-Path $inner 'bin\gswin64c.exe'))) { throw "没在解压结果里找到 gswin64c.exe：$un" }
        if (Test-Path $gsDst) { Remove-Item $gsDst -Recurse -Force }
        # man/doc/examples 是文档，vcredist 是 25MB 的运行库安装器（gsdll64 在这台机上直接能跑），都不进包。
        Invoke-Robocopy $inner $gsDst @('/XD', (Join-Path $inner 'man'), (Join-Path $inner 'doc'), (Join-Path $inner 'examples'), (Join-Path $inner '$PLUGINSDIR'), '/XF', 'vcredist_x64.exe', 'uninstgs.exe.nsis')
    }
    $manifest += "ghostscript  $(Get-DirSizeMB $gsDst)MB  $gsDst"
}

Set-Content -LiteralPath (Join-Path $EnginesDir 'manifest.txt') -Value $manifest -Encoding UTF8
Write-Step ("引擎缓存完成，合计 {0}MB" -f (Get-DirSizeMB $EnginesDir))
$manifest | ForEach-Object { Write-Host "    $_" }
