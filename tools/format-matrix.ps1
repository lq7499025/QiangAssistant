# 文件能力全量矩阵：真夹具 × 真工具 × 真产物校验。
#
#   powershell -File tools/format-matrix.ps1                 # 全跑
#   powershell -File tools/format-matrix.ps1 -Only image     # 只跑 id 含 image 的行
#   powershell -File tools/format-matrix.ps1 -KeepFixtures   # 复用已有夹具（省 soffice 的几十秒）
#
# 为什么要这个脚本：单测能证明「参数拼对了」，证明不了「用户拖进去真能出一个打得开的文件」。
# 用户的验收口径就是后者，所以每一行都真的执行工具，再按产物类型做真校验：
# 媒体走 ffprobe（要能读出时长和流），PDF 走页码正则，Office 新格式走 zip 条目，老格式走 OLE 头，
# 图片走文件签名 + 尺寸。工具报成功但没有产物、或产物打不开，一律算 FAIL，不做「大概没问题」。
param(
    [string]$Only = '',
    [switch]$KeepFixtures,
    [string]$WorkDir = (Join-Path $env:TEMP 'qiang-matrix')
)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$Repo = Split-Path -Parent $PSScriptRoot
$Cli = Join-Path $Repo 'src\QiangAssistant.Cli\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.Cli.exe'
if (-not (Test-Path $Cli)) {
    Write-Host "构建 CLI…"
    dotnet build (Join-Path $Repo 'src\QiangAssistant.Cli\QiangAssistant.Cli.csproj') --nologo -v q | Out-Null
}
if (-not (Test-Path $Cli)) { Write-Error "找不到 CLI：$Cli"; exit 2 }

# 引擎：优先随包自带的那份（装机版用的就是它），退回仓库 engines/
$EngineRoots = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\QiangAssistant\tools'),
    (Join-Path $Repo 'engines')
)
function Find-Engine([string]$Name, [string]$File) {
    foreach ($r in $EngineRoots) {
        $p = Join-Path (Join-Path $r $Name) $File
        if (Test-Path $p) { return $p }
    }
    return $null
}
$FFmpeg = Find-Engine 'ffmpeg' 'ffmpeg.exe'
$FFprobe = Find-Engine 'ffmpeg' 'ffprobe.exe'
$Soffice = Find-Engine 'libreoffice' 'program\soffice.exe'
$SevenZip = Find-Engine '7zip' '7z.exe'
Write-Host "ffmpeg=$FFmpeg"; Write-Host "soffice=$Soffice"; Write-Host "7z=$SevenZip"
# 仓库 Debug 的 CLI 只在自己目录找 tools\，Ghostscript / 7-Zip 都在装机版那边。
# QIANG_TOOLS_DIR 就是给验收留的口子：不指过去，pdf_compress 和 .7z 解压会假报「引擎未安装」。
if (Test-Path $EngineRoots[0]) { $env:QIANG_TOOLS_DIR = $EngineRoots[0] }

# ============================ 夹具 ============================
$Fx = Join-Path $WorkDir 'fixtures'
$Out = Join-Path $WorkDir 'runs'
$ErrDir = Join-Path $WorkDir 'stderr'
# 上一轮的 runs 必须清空：产物是按"目录里出现了新文件"认的，残留会把上一轮的成品算到这一行头上
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path $ErrDir) { Remove-Item $ErrDir -Recurse -Force -ErrorAction SilentlyContinue }
if (-not $KeepFixtures -and (Test-Path $Fx)) { Remove-Item $Fx -Recurse -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force -Path $Fx, $Out, $ErrDir | Out-Null

# 一张「有细节」的图：纯色的话压缩/缩放类工具看不出差别
$base = Join-Path $Fx 'fx.png'
if (-not (Test-Path $base)) {
    & $Cli make-fixtures --out $Fx | Out-Null
    Copy-Item (Join-Path $Fx 'sample.png') $base
}
# 合并/拆分要多份 PDF；make-fixtures 只造一份，另两份直接取仓库里的既有夹具
foreach ($n in @('sample (2).pdf', 'sample (3).pdf')) {
    $src = Join-Path $Repo (Join-Path 'tests\fixtures' $n)
    if ((Test-Path $src) -and -not (Test-Path (Join-Path $Fx $n))) { Copy-Item $src (Join-Path $Fx $n) }
}
function Convert-Fx([string]$src, [string]$dstExt, [string]$tail) {
    $dst = Join-Path $Fx "fx.$dstExt"
    if (Test-Path $dst) { return $dst }
    # $tail 是「-c:v libx264 -preset veryfast」这样的整串：必须拆成数组再 splat，
    # 直接当参数传会变成一整个 argv，ffmpeg 认不出来。
    $extra = @($tail -split '\s+' | Where-Object { $_ -ne '' })
    & $FFmpeg -hide_banner -loglevel error -y -i $src @extra $dst 2>&1 | Out-Null
    if (Test-Path $dst) { return $dst } else { Write-Host "  夹具生成失败：fx.$dstExt" -ForegroundColor DarkYellow; return $null }
}
# 视频夹具：画面用 testsrc2（有细节、能考验压缩），配一条 440Hz 音轨。
# 输入必须都排在输出参数前面，否则 ffmpeg 会把 -f lavfi 当成输出格式直接报错。
$mp4 = Join-Path $Fx 'fx.mp4'
if (-not (Test-Path $mp4)) {
    & $FFmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc2=size=640x360:rate=15:duration=3 `
        -f lavfi -i sine=frequency=440:duration=3 -shortest -c:v libx264 -preset veryfast -pix_fmt yuv420p -c:a aac $mp4 2>&1 | Out-Null
    if (-not (Test-Path $mp4)) { $mp4 = $null }
}
foreach ($pair in @(
    @('mov', '-c:v libx264 -preset veryfast -pix_fmt yuv420p -c:a aac'),
    @('mkv', '-c:v libx264 -preset veryfast -pix_fmt yuv420p -c:a aac'),
    @('avi', '-c:v mpeg4 -qscale:v 5 -c:a mp3'),
    @('webm', '-c:v libvpx-vp9 -crf 34 -b:v 0 -c:a libopus'),
    @('jpg', '-q:v 3'), @('jpeg', '-q:v 3'), @('bmp', ''), @('tiff', ''), @('gif', '-vf fps=5'),
    @('mp3', '-vn -codec:a libmp3lame -qscale:a 4'), @('wav', '-vn'), @('flac', '-vn'),
    @('m4a', '-vn -c:a aac'), @('ogg', '-vn -c:a libvorbis'), @('opus', '-vn -c:a libopus')
)) {
    if ($mp4) { Convert-Fx $mp4 $pair[0] $pair[1] | Out-Null }
}

# 一条 20 秒的裸 PCM：3 秒的 wav 只有 258KB，压到 300KB 的目标根本"无活可干"，测不出压缩
$longWav = Join-Path $Fx 'fx-long.wav'
if (-not (Test-Path $longWav)) {
    & $FFmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=440:duration=20" -vn $longWav 2>&1 | Out-Null
}
# 两种 TIFF：扫描枪/相机那种是 baseline（连续存储），ffmpeg 写的是平面（planar）存储。
# 平面那一版 SkiaSharp 和 Windows WIC 都读不了，产品会诚实报"无法解码"，所以单独一行钉住这个行为。
$gdiTif = Join-Path $Fx 'fx-gdi.tif'
if (-not (Test-Path $gdiTif)) {
    Add-Type -AssemblyName System.Drawing
    $img = [Drawing.Image]::FromFile((Join-Path $Fx 'fx.png'))
    $img.Save($gdiTif, [Drawing.Imaging.ImageFormat]::Tiff)
    $img.Dispose()
}

# 文本类
Set-Content -Path (Join-Path $Fx 'fx.txt') -Value '强哥小秘测试正文。第二行。' -Encoding UTF8
Set-Content -Path (Join-Path $Fx 'fx.md') -Value "# 标题`n`n- 项目一`n- 项目二`n" -Encoding UTF8
Set-Content -Path (Join-Path $Fx 'fx.csv') -Value "姓名,分数`n阿橙,95`n小橘,88`n" -Encoding UTF8
Copy-Item (Join-Path $Fx 'fx.txt') (Join-Path $Fx '说明.txt') -Force
Copy-Item (Join-Path $Fx 'fx.txt') (Join-Path $Fx '说明2.txt') -Force

# 最小真 epub（mimetype 必须第一个且不解压存储）
$epub = Join-Path $Fx 'fx.epub'
if (-not (Test-Path $epub) -and $SevenZip) {
    $book = Join-Path $WorkDir 'epubsrc'
    New-Item -ItemType Directory -Force -Path "$book\META-INF", "$book\OEBPS" | Out-Null
    Set-Content -NoNewline -Path "$book\mimetype" -Value 'application/epub+zip'
    Set-Content -Path "$book\META-INF\container.xml" -Value '<?xml version="1.0"?><container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>' -Encoding UTF8
    Set-Content -Path "$book\OEBPS\content.opf" -Value @'
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="bookid">
 <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
  <dc:title>矩阵测试书</dc:title><dc:creator>小秘</dc:creator>
  <dc:language>zh</dc:language><dc:identifier id="bookid">urn:uuid:1</dc:identifier>
  <dc:date>2026-01-01</dc:date>
  <meta name="cover" content="c"/><spine toc="ncx"><toc href="toc.ncx"/></spine>
 </metadata>
 <manifest><item id="c" href="ch1.xhtml" media-type="application/xhtml+xml"/><item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/></manifest>
 <spine toc="ncx"><itemref idref="c"/></spine>
</package>
'@ -Encoding UTF8
    Set-Content -Path "$book\OEBPS\toc.ncx" -Value @'
<?xml version="1.0" encoding="utf-8"?>
<ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
 <head><meta name="dtb:uid" content="urn:uuid:1"/></head>
 <docTitle><text>矩阵测试书</text></docTitle>
 <navMap><navPoint id="p1" playOrder="1"><navLabel><text>第一章</text></navLabel><content src="ch1.xhtml"/></navPoint></navMap>
</ncx>
'@ -Encoding UTF8
    Set-Content -Path "$book\OEBPS\ch1.xhtml" -Value '<?xml version="1.0" encoding="utf-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title>第一章</title></head><body><h1>第一章</h1><p>这是矩阵测试用的正文，一共两段。</p><p>第二段：强哥小秘。</p></body></html>' -Encoding UTF8
    Push-Location $book
    & $SevenZip a -tzip -mm=copy "$book\pack.zip" mimetype | Out-Null
    & $SevenZip a -tzip "$book\pack.zip" 'META-INF\*' 'OEBPS\*' | Out-Null
    Pop-Location
    Move-Item "$book\pack.zip" $epub -Force
}

# 真 pptx 夹具：LibreOffice 没法从 pdf/csv 变出演示文稿（它按源扩展名选模块，导出滤镜对不上直接失败），
# 所以手搓一个最小的合法 OOXML 包。条目名必须用正斜杠，Compress-Archive 在 PS5.1 会写成反斜杠，
# Office/Impress 认不出来，因此逐个 CreateEntryFromFile 指定名字。
function New-Pptx([string]$dst) {
    if (Test-Path $dst) { return }
    $ns = 'xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"'
    $parts = [ordered]@{
        '[Content_Types].xml' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/><Override PartName="/ppt/slideMasters/slideMaster1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml"/><Override PartName="/ppt/slideLayouts/slideLayout1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml"/><Override PartName="/ppt/slides/slide1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/><Override PartName="/docProps/app.xml" ContentType="application/vnd.openxmlformats-officedocument.extended-properties+xml"/></Types>
'@
        '_rels/.rels' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="ppt/presentation.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/><Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties" Target="docProps/app.xml"/></Relationships>
'@
        'docProps/core.xml' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:title>矩阵测试演示</dc:title><dc:creator>小秘</dc:creator></cp:coreProperties>
'@
        'docProps/app.xml' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"><Application>QiangMatrix</Application><Slides>1</Slides></Properties>
'@
        'ppt/presentation.xml' = "<?xml version=`"1.0`" encoding=`"UTF-8`" standalone=`"yes`"?>`n<p:presentation $ns><p:sldMasterIdLst><p:sldMasterId id=`"2147483648`" r:id=`"rId1`"/></p:sldMasterIdLst><p:sldIdLst><p:sldId id=`"256`" r:id=`"rId2`"/></p:sldIdLst><p:sldSz cx=`"9144000`" cy=`"6858000`"/><p:notesSz cx=`"6858000`" cy=`"9144000`"/></p:presentation>"
        'ppt/_rels/presentation.xml.rels' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster" Target="slideMasters/slideMaster1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide" Target="slides/slide1.xml"/></Relationships>
'@
        'ppt/slideMasters/slideMaster1.xml' = "<?xml version=`"1.0`" encoding=`"UTF-8`" standalone=`"yes`"?>`n<p:sldMaster $ns><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id=`"1`" name=`"`"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/></p:spTree></p:cSld><p:clrMap bg1=`"lt1`" tx1=`"dk1`" bg2=`"lt2`" tx2=`"dk2`" accent1=`"accent1`" accent2=`"accent2`" accent3=`"accent3`" accent4=`"accent4`" accent5=`"accent5`" accent6=`"accent6`" hlink=`"hlink`" folHlink=`"folHlink`"/><p:sldLayoutIdLst><p:sldLayoutId id=`"2147483649`" r:id=`"rId1`"/></p:sldLayoutIdLst></p:sldMaster>"
        'ppt/slideMasters/_rels/slideMaster1.xml.rels' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout" Target="../slideLayouts/slideLayout1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster" Target="../presentation.xml"/></Relationships>
'@
        'ppt/slideLayouts/slideLayout1.xml' = "<?xml version=`"1.0`" encoding=`"UTF-8`" standalone=`"yes`"?>`n<p:sldLayout $ns type=`"blank`"><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id=`"1`" name=`"`"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/></p:spTree></p:cSld></p:sldLayout>"
        'ppt/slideLayouts/_rels/slideLayout1.xml.rels' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster" Target="../slideMasters/slideMaster1.xml"/></Relationships>
'@
        'ppt/slides/slide1.xml' = "<?xml version=`"1.0`" encoding=`"UTF-8`" standalone=`"yes`"?>`n<p:sld $ns><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id=`"1`" name=`"`"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/><p:sp><p:nvSpPr><p:cNvPr id=`"2`" name=`"标题`"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=`"838200`" y=`"762000`"/><a:ext cx=`"7467600`" cy=`"1325563`"/></a:xfrm><a:prstGeom prst=`"rect`"><a:avLst/></a:prstGeom></p:spPr><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang=`"zh-CN`" sz=`"3200`"/><a:t>强哥小秘矩阵测试幻灯片</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>"
        'ppt/slides/_rels/slide1.xml.rels' = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout" Target="../slideLayouts/slideLayout1.xml"/></Relationships>
'@
    }
    $src = Join-Path $WorkDir 'pptxsrc'
    if (Test-Path $src) { Remove-Item $src -Recurse -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::Open($dst, 'Create')
    try {
        foreach ($k in $parts.Keys) {
            $p = Join-Path $src ($k -replace '/', '\')
            New-Item -ItemType Directory -Force -Path (Split-Path $p -Parent) | Out-Null
            [IO.File]::WriteAllText($p, $parts[$k], (New-Object Text.UTF8Encoding $false))
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $p, $k) | Out-Null
        }
    } finally { $z.Dispose() }
}
New-Pptx (Join-Path $Fx 'fx.pptx')

# 老式办公格式 + 新格式：全部用 LibreOffice 从已有夹具转出来（真二进制，不是改扩展名）
if ($Soffice) {
    $loProfile = 'file:///' + ($WorkDir -replace '\\', '/') + '/loprofile'
    function Convert-Office([string]$src, [string]$to, [string]$name) {
        $dst = Join-Path $Fx $name
        if (Test-Path $dst) { return }
        $tmp = Join-Path $WorkDir 'lo-out'
        New-Item -ItemType Directory -Force -Path $tmp | Out-Null
        Remove-Item (Join-Path $tmp '*') -Force -ErrorAction SilentlyContinue
        & $Soffice "-env:UserInstallation=$loProfile" --headless --norestore --convert-to $to --outdir $tmp $src 2>&1 | Out-Null
        $got = Get-ChildItem $tmp -File | Select-Object -First 1
        if ($got) { Move-Item $got.FullName $dst -Force } else { Write-Host "  办公夹具生成失败：$name" -ForegroundColor DarkYellow }
    }
    $docx = Join-Path $Fx 'sample.docx'
    Convert-Office $docx 'doc' 'fx.doc'
    Convert-Office $docx 'rtf' 'fx.rtf'
    Convert-Office $docx 'odt' 'fx.odt'
    Convert-Office (Join-Path $Fx 'fx.csv') 'xlsx' 'fx.xlsx'
    Convert-Office (Join-Path $Fx 'fx.csv') 'xls' 'fx.xls'
    Convert-Office (Join-Path $Fx 'fx.csv') 'ods' 'fx.ods'
    Convert-Office (Join-Path $Fx 'fx.pptx') 'ppt' 'fx.ppt'
}

# 压缩包夹具
$zip = Join-Path $Fx 'fx.zip'
if (-not (Test-Path $zip)) { Compress-Archive -Path (Join-Path $Fx 'fx.txt'), (Join-Path $Fx '说明2.txt') -DestinationPath $zip -Force }
if ($SevenZip) {
    if (-not (Test-Path (Join-Path $Fx 'fx.7z'))) { & $SevenZip a -y (Join-Path $Fx 'fx.7z') (Join-Path $Fx 'fx.txt') | Out-Null }
}
# 假 .rar：7-Zip 打不出真 rar，就用一个改名的 zip —— 工具按文件头挑引擎，7-Zip 认出是 zip 就照解
if (-not (Test-Path (Join-Path $Fx 'fx.rar'))) { Copy-Item $zip (Join-Path $Fx 'fx.rar') }
# 反过来：真 RAR 文件头、后缀写成 .zip（下载站常见）。这种必须走 7-Zip，不能拿 ZipFile 开了再抛「归档损坏」
if (-not (Test-Path (Join-Path $Fx 'rar头装成zip.zip'))) {
    [IO.File]::WriteAllBytes((Join-Path $Fx 'rar头装成zip.zip'), [byte[]](0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00, 0x00, 0x00))
}
# 真 RAR5（本机 WinRAR 的 Rar.exe 打的，7-Zip 造不出 rar）。base64 内联是为了让没有 WinRAR 的机器也能跑这两行：
# 一行必须真出产物（解出 data.csv），一行必须**马上**拒绝——加密包以前会让 7z 在标准输入上等密码，界面卡到超时。
if (-not (Test-Path (Join-Path $Fx '真rar.rar'))) {
    [IO.File]::WriteAllBytes((Join-Path $Fx '真rar.rar'), [Convert]::FromBase64String('UmFyIRoHAQAzkrXlCgEFBgAFAQGAgAD5IHdEJAIDC4YABIYAICAwOjaAAAAIZGF0YS5jc3YKAwLKmHh09k/dAWhlbGxvCh13VlEDBQQA'))
}
if (-not (Test-Path (Join-Path $Fx '加密rar.rar'))) {
    [IO.File]::WriteAllBytes((Join-Path $Fx '加密rar.rar'), [Convert]::FromBase64String('UmFyIRoHAQDz4YLrCwEFBwAGAQGAgIAAqnjiwlkCAzygAASGACA839m9gAMADHNyYy9kYXRhLmNzdjABAAMPMP3FuienA6Fh4kxy8FYbTH7lw8hKQ6L4KqF3CErs50qNDyyTao++XDTm7CgKAwLKmHh09k/dAd6TCiOGmFseJHAWtjy+k6tHr4YJ7aMQ+Mb76aoe/YQSFf1JnlsCAzywAASgACC94aSZgAMADnNyYy/or7TmmI4udHh0MAEAAw8w/cW6J6cDoWHiTHLwVhtMBT8NxBK5zvj3pFOgLbrvqo0PLJNqj75cNObsKAoDAsqYeHT2T90BZfzTAZiUQkdcWNMdY/XbfuVR2mhe5j/hC5Sds5x/OYOX4xvJBo+CAz0yBKtLxekIjiccSRkCAwsAAQAQgAAAA3NyYwoDAsqYeHT2T90BHXdWUQMFBAA='))
}
Set-Content -Path (Join-Path $Fx 'fake.doc') -Value 'this is not a word file' -Encoding UTF8

# ============================ 校验产物 ============================
function Sign([string]$p, [int]$n = 8) {
    $b = [IO.File]::ReadAllBytes($p)
    if ($b.Length -lt $n) { $n = $b.Length }
    ($b[0..($n - 1)] | ForEach-Object { $_.ToString('X2') }) -join ''
}
function Starts([string]$p, [string]$hex) { (Sign $p 6).StartsWith($hex) }

function Get-Product([string]$dir) {
    if (-not (Test-Path $dir)) { return @() }
    Get-ChildItem $dir -Recurse -File | Where-Object { $_.Length -gt 0 }
}

# 返回 $null = 产物合格；字符串 = 不合格原因
function Test-Product($file) {
    $ext = $file.Extension.ToLower()
    if ($file.Length -lt 1) { return '产物是空文件' }
    switch -Regex ($ext) {
        '\.(mp4|mov|mkv|webm|avi|flv|mp3|wav|flac|m4a|aac|ogg|opus|gif|webp)$' {
            # webp 也必须走 ffprobe：System.Drawing 压根不认 webp，拿它校验会把好文件判成"内存不足"
            if (-not $FFprobe) { return $null }
            $j = & $FFprobe -v error -show_entries format=duration -show_entries stream=codec_name -of default=nw=1 $file.FullName 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { return "ffprobe 读不出这个文件：$($j.Split("`n")[0])" }
            if ($j -notmatch 'codec_name=') { return 'ffprobe 里没有一条流' }
            if ($ext -ne '.gif' -and $j -notmatch 'duration=') { return 'ffprobe 读不出时长' }
            return $null
        }
        '\.pdf$' {
            if (-not (Starts $file.FullName '25504446')) { return '不是 PDF 头' }
            $txt = [IO.File]::ReadAllText($file.FullName, [Text.Encoding]::GetEncoding('ISO-8859-1'))
            if ($txt -notmatch '/Type\s*/Page[^s]') { return 'PDF 里没有页对象' }
            return $null
        }
        '\.(docx|xlsx|pptx|epub|zip)$' {
            if (-not (Starts $file.FullName '504B0304')) { return '不是 zip/OOXML 头' }
            try {
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                $z = [IO.Compression.ZipFile]::OpenRead($file.FullName)
                $n = $z.Entries.Count
                $z.Dispose()
                if ($n -lt 1) { return '压缩包是空的' }
            } catch { return "打不开：$($_.Exception.Message)" }
            return $null
        }
        '\.(doc|xls|ppt)$' {
            if ((Sign $file.FullName 8) -ne 'D0CF11E0A1B11AE1') { return '不是 OLE2 复合文档头' }
            return $null
        }
        '\.(png|jpg|jpeg|bmp|tif|tiff|webp)$' {
            $sig = @{ '.png' = '89504E47'; '.jpg' = 'FFD8FF'; '.jpeg' = 'FFD8FF'; '.bmp' = '424D';
                      '.tif' = ''; '.tiff' = ''; '.webp' = '52494646' }
            Add-Type -AssemblyName System.Drawing
            try { $img = [Drawing.Image]::FromFile($file.FullName); $wh = "$($img.Width)x$($img.Height)"; $img.Dispose() }
            catch { return "解码失败：$($_.Exception.Message)" }
            if ($sig.ContainsKey($ext) -and $sig[$ext] -and -not (Starts $file.FullName $sig[$ext])) { return "签名与扩展名不符（$ext）" }
            return $null
        }
        '\.(txt|csv|md|json)$' {
            $t = Get-Content $file.FullName -Raw -Encoding UTF8
            if ([string]::IsNullOrWhiteSpace($t)) { return '文本内容是空的' }
            return $null
        }
        default { return $null }
    }
}

# ============================ 矩阵 ============================
# Expect: product=必须出产物并校验；info=不出产物但要回话；manual=需要多个目标或用户填字（单独算）
$Rows = @(
    # 图片
    @{ T = 'file.image.convert.jpg'; F = 'fx.png'; P = ''; E = 'product' }
    @{ T = 'file.image.convert.png'; F = 'fx.jpg'; P = ''; E = 'product' }
    @{ T = 'file.image.convert.webp'; F = 'fx.png'; P = ''; E = 'product' }
    @{ T = 'file.image.convert.bmp'; F = 'fx.png'; P = ''; E = 'product' }
    @{ T = 'file.image.convert.tiff'; F = 'fx.png'; P = ''; E = 'product' }
    @{ T = 'file.image.convert'; F = 'fx.png'; P = '{"format":"webp","quality":"80"}'; E = 'product' }
    @{ T = 'file.image.convert'; F = 'fx-gdi.tif'; P = '{"format":"jpg"}'; E = 'product' }
    # 平面存储的 TIFF 两个解码器都不认（SkiaSharp + WIC 都试过），只能诚实报错，不许假装转成功
    @{ T = 'file.image.convert'; F = 'fx.tiff'; P = '{"format":"jpg"}'; E = 'refuse' }
    @{ T = 'file.image.compress'; F = 'fx.jpg'; P = ''; E = 'product' }
    @{ T = 'file.image.compress.target'; F = 'fx.jpg'; P = '{"targetKB":"50"}'; E = 'product' }
    @{ T = 'file.image.compress.target'; F = 'fx.png'; P = '{"targetKB":"80"}'; E = 'product' }
    @{ T = 'file.image.compress.lossless'; F = 'fx.png'; P = ''; E = 'product' }
    @{ T = 'file.image.resize'; F = 'fx.png'; P = '{"width":"320"}'; E = 'product' }
    @{ T = 'file.image.crop'; F = 'fx.jpg'; P = '{"ratio":"1:1","mode":"crop"}'; E = 'product' }
    @{ T = 'file.image.rotate'; F = 'fx.jpg'; P = '{"mode":"cw90"}'; E = 'product' }
    @{ T = 'file.image.watermark'; F = 'fx.jpg'; P = '{"text":"小秘测试"}'; E = 'product' }
    @{ T = 'file.image.to_pdf'; F = 'fx.jpg'; P = ''; E = 'product' }
    @{ T = 'file.image.merge_pdf'; F = 'fx.jpg|fx.png'; P = ''; E = 'product' }
    @{ T = 'file.image.stitch'; F = 'fx.jpg|fx.png'; P = ''; E = 'product' }
    # 音频
    @{ T = 'file.audio.convert'; F = 'fx.mp3'; P = '{"format":"wav"}'; E = 'product' }
    @{ T = 'file.audio.convert'; F = 'fx.wav'; P = '{"format":"mp3"}'; E = 'product' }
    @{ T = 'file.audio.convert'; F = 'fx.mp3'; P = '{"format":"flac"}'; E = 'product' }
    @{ T = 'file.audio.convert'; F = 'fx.flac'; P = '{"format":"m4a"}'; E = 'product' }
    @{ T = 'file.audio.convert'; F = 'fx.mp3'; P = '{"format":"ogg"}'; E = 'product' }
    @{ T = 'file.audio.convert'; F = 'fx.opus'; P = '{"format":"mp3"}'; E = 'product' }
    @{ T = 'file.audio.compress'; F = 'fx-long.wav'; P = '{"targetKB":"300"}'; E = 'product' }
    @{ T = 'file.audio.trim'; F = 'fx.mp3'; P = '{"startSec":"0","durationSec":"2"}'; E = 'product' }
    @{ T = 'file.audio.volume'; F = 'fx.mp3'; P = '{"gainDb":"3"}'; E = 'product' }
    @{ T = 'file.audio.denoise'; F = 'fx.mp3'; P = ''; E = 'product' }
    @{ T = 'file.audio.speed'; F = 'fx.mp3'; P = '{"speed":"1.5"}'; E = 'product' }
    @{ T = 'file.audio.info'; F = 'fx.mp3'; P = ''; E = 'info' }
    # 视频
    @{ T = 'file.video.convert'; F = 'fx.mp4'; P = '{"format":"mkv"}'; E = 'product' }
    @{ T = 'file.video.convert'; F = 'fx.mp4'; P = '{"format":"mov"}'; E = 'product' }
    @{ T = 'file.video.convert'; F = 'fx.mkv'; P = '{"format":"mp4"}'; E = 'product' }
    @{ T = 'file.video.convert'; F = 'fx.mp4'; P = '{"format":"webm"}'; E = 'product' }
    @{ T = 'file.video.compress'; F = 'fx.mp4'; P = '{"targetSizeMB":"1"}'; E = 'product' }
    @{ T = 'file.video.compress'; F = 'fx.mp4'; P = ''; E = 'product' }
    @{ T = 'file.video.extract_audio'; F = 'fx.mp4'; P = ''; E = 'product' }
    @{ T = 'file.video.extract_audio'; F = 'fx.mp4'; P = '{"format":"mp3"}'; E = 'product' }
    @{ T = 'file.video.trim'; F = 'fx.mp4'; P = '{"startSec":"0","durationSec":"1"}'; E = 'product' }
    @{ T = 'file.video.rotate'; F = 'fx.mp4'; P = '{"mode":"cw90"}'; E = 'product' }
    @{ T = 'file.video.resize'; F = 'fx.mp4'; P = '{"height":"240"}'; E = 'product' }
    @{ T = 'file.video.crop'; F = 'fx.mp4'; P = '{"ratio":"1:1"}'; E = 'product' }
    @{ T = 'file.video.to_gif'; F = 'fx.mp4'; P = ''; E = 'product' }
    @{ T = 'file.video.speed'; F = 'fx.mp4'; P = '{"speed":"1.5"}'; E = 'product' }
    @{ T = 'file.video.frame'; F = 'fx.mp4'; P = '{"atSec":"1"}'; E = 'product' }
    @{ T = 'file.video.watermark'; F = 'fx.mp4'; P = '{"text":"小秘"}'; E = 'product' }
    @{ T = 'file.video.volume'; F = 'fx.mp4'; P = '{"gainDb":"3"}'; E = 'product' }
    @{ T = 'file.video.denoise'; F = 'fx.mp4'; P = ''; E = 'product' }
    @{ T = 'file.video.concat'; F = 'fx.mp4|fx.mov'; P = ''; E = 'product' }
    @{ T = 'file.video.process'; F = 'fx.mp4'; P = '{"ops":"[{\"action\":\"trim\",\"startSec\":0,\"durationSec\":1}]"}'; E = 'product' }
    # PDF
    @{ T = 'file.pdf_to_word'; F = 'sample.pdf'; P = ''; E = 'product' }
    @{ T = 'file.pdf_to_long_image'; F = 'sample.pdf'; P = ''; E = 'product' }
    @{ T = 'file.pdf_compress'; F = 'sample.pdf'; P = ''; E = 'product' }
    # 填了目标体积：必须真的按目标走，而不是把参数丢掉照默认档压（用户投诉的正是这个）
    @{ T = 'file.pdf_compress'; F = 'sample.pdf'; P = '{"targetSizeMB":5}'; E = 'product' }
    # 0.02MB 是 /ebook 档够不到的目标，这一行走的是第二档 /screen：证明确实逐档下压过
    @{ T = 'file.pdf_compress'; F = 'sample (2).pdf'; P = '{"targetSizeMB":0.02}'; E = 'product' }
    @{ T = 'file.pdf_to_images'; F = 'sample.pdf'; P = '{"format":"png","dpi":"120"}'; E = 'product' }
    @{ T = 'file.pdf_to_images'; F = 'sample.pdf'; P = '{"format":"jpg","pages":"1-2"}'; E = 'product' }
    @{ T = 'file.pdf_split'; F = 'sample.pdf'; P = ''; E = 'product' }
    @{ T = 'file.pdf_extract_pages'; F = 'sample.pdf'; P = '{"pages":"1-2"}'; E = 'product' }
    @{ T = 'file.pdf_remove_pages'; F = 'sample.pdf'; P = '{"pages":"2"}'; E = 'product' }
    @{ T = 'file.pdf_merge'; F = 'sample.pdf|sample (2).pdf'; P = ''; E = 'product' }
    @{ T = 'file.pdf_watermark'; F = 'sample.pdf'; P = '{"text":"内部资料"}'; E = 'product' }
    @{ T = 'file.pdf_page_numbers'; F = 'sample.pdf'; P = ''; E = 'product' }
    @{ T = 'file.pdf.compress.image'; F = 'sample.pdf'; P = '{"dpi":"100","quality":"60"}'; E = 'product' }
    # 办公文档 → PDF（每种都真拖一份，包括老二进制格式）
    @{ T = 'file.office_to_pdf'; F = 'sample.docx'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.doc'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.rtf'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.odt'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.xlsx'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.xls'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.ods'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.pptx'; P = ''; E = 'product' }
    @{ T = 'file.office_to_pdf'; F = 'fx.ppt'; P = ''; E = 'product' }
    @{ T = 'file.word_to_long_image'; F = 'sample.docx'; P = ''; E = 'product' }
    @{ T = 'file.excel_to_csv'; F = 'fx.xlsx'; P = ''; E = 'product' }
    @{ T = 'file.excel_to_csv'; F = 'fx.xls'; P = ''; E = 'product' }
    @{ T = 'file.csv_to_xlsx'; F = 'fx.csv'; P = ''; E = 'product' }
    @{ T = 'file.ppt_to_images'; F = 'fx.pptx'; P = '{"format":"png","dpi":"110"}'; E = 'product' }
    # 电子书
    @{ T = 'file.epub_to_txt'; F = 'fx.epub'; P = ''; E = 'product' }
    @{ T = 'file.epub_to_txt'; F = 'fx.epub'; P = '{"split":"chapters"}'; E = 'product' }
    @{ T = 'file.epub_to_pdf'; F = 'fx.epub'; P = '{"pageSize":"a5"}'; E = 'product' }
    @{ T = 'file.ebook.info'; F = 'fx.epub'; P = ''; E = 'info' }
    # 压缩包 / 文件夹
    @{ T = 'file.unzip.here'; F = 'fx.zip'; P = ''; E = 'product' }
    @{ T = 'file.unzip.subfolder'; F = 'fx.zip'; P = ''; E = 'product' }
    @{ T = 'file.unzip.subfolder'; F = 'fx.7z'; P = ''; E = 'product' }
    @{ T = 'file.zip'; F = 'fx.txt'; P = ''; E = 'product' }
    # 改名的假 .rar：7-Zip 按内容嗅探，认出这是 zip 就照解，用户拿到文件才是正解（不是骗人）
    @{ T = 'file.unzip.here'; F = 'fx.rar'; P = ''; E = 'product' }
    # 真 RAR 文件头却写着 .zip：必须交给 7-Zip（它按内容认），解不动就如实说，不能拿 ZipFile 抛出「归档损坏」那种吓人的话
    @{ T = 'file.unzip.here'; F = 'rar头装成zip.zip'; P = ''; E = 'refuse' }
    # 真 RAR5 本体（WinRAR 打的）：这一行证的才是「RAR 解压能用」，前面的改名样本只证了引擎选择
    @{ T = 'file.unzip.here'; F = '真rar.rar'; P = ''; E = 'product' }
    # 带密码的 rar：没有输密码的地方，但必须**立刻**拒绝。以前 7z 卡在标准输入等密码，用户看到的是「解压中」转到超时
    @{ T = 'file.unzip.subfolder'; F = '加密rar.rar'; P = ''; E = 'refuse' }
    # 改名的假 .doc：LibreOffice 按内容嗅探，能出真 PDF，所以按「出产物」要求（见下方 PDF 正文校验）
    @{ T = 'file.office_to_pdf'; F = 'fake.doc'; P = ''; E = 'product' }
    # 注：mobi/azw3 的 file.ebook.convert 在 catalog 里就是 unsupported: true（菜单灰显、不给假按钮），
    # 本来没注册工具，跑不到这里，所以不进矩阵。
    # 杂项（不出文件，回话即可）
    @{ T = 'file.audio.info'; F = 'fx.flac'; P = ''; E = 'info' }
    @{ T = 'file.verify_path'; F = 'fx.txt'; P = ''; E = 'info' }
)

$results = @()
$idx = 0
foreach ($row in $Rows) {
    $idx++
    if ($Only -and $row.T -notmatch $Only) { continue }
    $files = @($row.F.Split('|') | ForEach-Object { Join-Path $Fx $_ })
    $missing = @($files | Where-Object { -not (Test-Path $_) })
    if ($missing.Count -gt 0) {
        $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'SKIP'; Note = "缺夹具：$($missing -join ',')" }
        continue
    }
    # 每次单独一个工作目录：产物落在 <原名>_橙子/，混在一起分不清是哪一行的
    $run = Join-Path $Out ("r{0:D3}_{1}" -f $idx, ($row.T -replace '[^a-z0-9]', ''))
    New-Item -ItemType Directory -Force -Path $run | Out-Null
    $targets = @()
    foreach ($f in $files) {
        $dst = Join-Path $run (Split-Path $f -Leaf)
        Copy-Item $f $dst
        $targets += $dst
    }
    $argList = @('run', $row.T)
    foreach ($t in $targets) { $argList += @('--target', $t) }
    # PowerShell 会把参数里的双引号吃掉，传给原生 exe 前要自己转义；已经转义过的 (\") 要先补足反斜杠，
    # 否则 file.video.process 那种"JSON 里套 JSON"会被拆成 \a 这种非法转义。
    if ($row.P) { $argList += @('--params', ($row.P -replace '(\\*)"', '$1$1\"')) }
    # stdout 和 stderr 必须分开收：CLI 报错走 stderr（未注册工具、目标类型不匹配），
    # 混进 stdout 会把好好的 JSON 顶成「没回 JSON」的假失败。
    $errFile = Join-Path $ErrDir ("{0:D3}.txt" -f $idx)
    $json = (& $Cli @argList 2>$errFile) | Out-String
    $errText = if (Test-Path $errFile) { [IO.File]::ReadAllText($errFile, [Text.Encoding]::UTF8) } else { '' }
    $obj = $null
    try { $obj = $json | ConvertFrom-Json } catch { }
    if ($null -eq $obj) {
        $why = @(($errText + "`n" + $json).Split("`n") | Where-Object { $_.Trim() -ne '' } | Select-Object -First 1) -join ''
        $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = "CLI 没回 JSON：$why" }
        continue
    }
    if (-not $obj.success) {
        $m = "$($obj.message)$($obj.error)".Trim()
        if ($row.E -eq 'refuse') {
            # 拒绝得有内容：只回一个错误码等于用户看不懂
            if ($m.Length -ge 6) { $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'PASS'; Note = "诚实拒绝：$($m.Substring(0,[Math]::Min(60,$m.Length)))" } }
            else { $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = '拒绝了但没给出能看懂的原因' } }
        } else {
            $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = "工具报错：$($m)" }
        }
        continue
    }
    if ($row.E -eq 'refuse') {
        $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = "本该拒绝却报了成功：$($obj.message)" }
        continue
    }
    if ($row.E -eq 'info') {
        $m = "$($obj.message)$($obj.data)".Trim()
        if ($m.Length -lt 4) { $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = '说是成功但一个字都没回' } }
        else { $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'PASS'; Note = "回话：$($m.Substring(0, [Math]::Min(60, $m.Length)))" } }
        continue
    }
    $produced = @(Get-Product $run | Where-Object { $targets -notcontains $_.FullName })
    if ($produced.Count -eq 0) {
        $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = "报成功但没有新产物（$($obj.message)）" }
        continue
    }
    $bad = @()
    foreach ($p in $produced) {
        $why = Test-Product $p
        if ($why) { $bad += "$($p.Name)：$why" }
    }
    if ($bad.Count -gt 0) {
        $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = ($bad -join '; ') }
    } else {
        $sz = ($produced | Measure-Object Length -Sum).Sum
        $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'PASS'; Note = "$($produced.Count) 个产物 / $([math]::Round($sz / 1KB, 1))KB" }
    }
    # 源文件不许被动过
    foreach ($f in $files) {
        $copy = Join-Path $run (Split-Path $f -Leaf)
        if ((Get-FileHash $f).Hash -ne (Get-FileHash $copy).Hash) {
            $results += [pscustomobject]@{ Idx = $idx; Tool = $row.T; Fixture = $row.F; Verdict = 'FAIL'; Note = "源文件被改写了：$(Split-Path $f -Leaf)" }
        }
    }
}

$pass = @($results | Where-Object Verdict -eq 'PASS').Count
$fail = @($results | Where-Object Verdict -eq 'FAIL').Count
$skip = @($results | Where-Object Verdict -eq 'SKIP').Count
$results | ForEach-Object { '{0,-4} {1,-5} {2,-28} {3,-22} {4}' -f $_.Idx, $_.Verdict, $_.Tool, $_.Fixture, $_.Note }
Write-Host ""
Write-Host "合计 $($results.Count) 行：PASS $pass / FAIL $fail / SKIP $skip" -ForegroundColor ($(if ($fail) { 'Red' } else { 'Green' }))
$log = Join-Path $WorkDir 'matrix.json'
$results | ConvertTo-Json -Depth 4 | Set-Content $log -Encoding UTF8
Write-Host "明细：$log"
exit ($(if ($fail) { 1 } else { 0 }))
