using System.IO.Compression;
using System.Text;
using QiangAssistant.Core;
using QiangAssistant.Tools.Ebooks;
using QiangAssistant.Tools.Tools;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>测试用的假 epub 造书机：mimetype + container + OPF + NCX + 两章正文。</summary>
internal static class EpubFixture
{
    public static string Build(string dir, string name, bool drm = false, bool textless = false)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".epub");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);

        Add(zip, "mimetype", "application/epub+zip");
        Add(zip, "META-INF/container.xml",
            """<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">"""
            + """<rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
        Add(zip, "OEBPS/content.opf",
            """<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">"""
            + """<metadata xmlns:dc="http://purl.org/dc/elements/1.1/">"""
            + "<dc:title>少年王</dc:title><dc:creator>抚琴的人</dc:creator>"
            + """<dc:publisher>测试出版社</dc:publisher><dc:language>zh</dc:language></metadata>"""
            + "<manifest><item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>"
            + "<item id=\"c1\" href=\"text/ch1.xhtml\" media-type=\"application/xhtml+xml\"/>"
            + "<item id=\"c2\" href=\"text/%20ch2.xhtml\" media-type=\"application/xhtml+xml\"/>"
            + "<item id=\"cover\" href=\"cover.png\" media-type=\"image/png\"/></manifest>"
            + "<spine toc=\"ncx\"><itemref idref=\"c1\"/><itemref idref=\"c2\"/></spine></package>");
        Add(zip, "OEBPS/toc.ncx",
            """<ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1"><head/>"""
            + "<docTitle><text>少年王</text></docTitle><navMap>"
            + "<navPoint id=\"n1\"><navLabel><text>第一章 出山</text></navLabel><content src=\"text/ch1.xhtml#frag\"/></navPoint>"
            + "<navPoint id=\"n2\"><navLabel><text>第二章 入城</text></navLabel><content src=\"text/%20ch2.xhtml\"/></navPoint>"
            + "</navMap></ncx>");

        if (drm)
            Add(zip, "META-INF/encryption.xml",
                "<Encryption xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">"
                + "<EncryptedData xmlns=\"http://www.w3.org/2001/04/xmlenc#\"><EncryptionMethod Algorithm=\"adobe\"/></EncryptedData></Encryption>");

        var body = textless ? "<body><img src=\"cover.png\"/></body>" : "<body><h1>{h}</h1><p>他走了。</p><p>第二段&nbsp;带&amp;符号与&lt;尖括号&gt;。</p></body>";
        Add(zip, "OEBPS/text/ch1.xhtml", Page("第一章 出山", body.Replace("{h}", "第一章 出山")));
        Add(zip, "OEBPS/text/ ch2.xhtml", Page("第二章 入城", body.Replace("{h}", "第二章 入城")));
        Add(zip, "OEBPS/cover.png", "");
        return path;
    }

    private static string Page(string title, string body) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"><html xmlns=\"http://www.w3.org/1999/xhtml\">"
        + $"<head><title>{title}</title><style>p{{color:red}}</style><script>var a = 1 &lt; 2;</script></head>"
        + body + "</html>";

    private static void Add(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}

public class EbookOpsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qiang_epub_" + Guid.NewGuid().ToString("N")[..8]);

    public EbookOpsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void 按spine顺序读出章节与元数据()
    {
        var book = EbookOps.Load(EpubFixture.Build(_dir, "少年王"));

        Assert.Equal("少年王", book.Title);
        Assert.Equal("抚琴的人", book.Creator);
        Assert.Equal("测试出版社", book.Publisher);
        Assert.Equal("zh", book.Language);
        Assert.Equal(["第一章 出山", "第二章 入城"], book.Chapters.Select(c => c.Title));
        // href 里的 %20 与 navPoint 的 #fragment 都要能对上，否则第二章直接消失
        Assert.Equal(["第一章 出山", "他走了。", "第二段 带&符号与<尖括号>。"], book.Chapters[0].Paragraphs);
        Assert.Equal(2, book.Chapters.Count);
        Assert.True(book.CharCount > 0);
    }

    [Fact]
    public void 正文剥标签解实体跳过script样式()
    {
        var paragraphs = EbookOps.HtmlToParagraphs(
            "<body><script>var a = 1;</script><style>.x{color:red}</style><h1>标题</h1><p>他<b>走</b>了。</p>"
            + "<p>带&nbsp;&amp;&lt;尖括号&gt;与&#x4F60;好。</p></body>");

        Assert.Equal(["标题", "他走了。", "带 &<尖括号>与你好。"], paragraphs);
    }

    [Fact]
    public void TXT正文里章节标题只出现一次()
    {
        var text = EbookOps.PlainText(EbookOps.Load(EpubFixture.Build(_dir, "重复标题")));

        Assert.StartsWith("少年王\n作者：抚琴的人", text);
        Assert.Equal(1, text.Split("第一章 出山").Length - 1);
        // 尖括号来自 &lt;/&gt;：标签已剥完才解码，所以它们是真内容而不是没剥掉的标签
        Assert.DoesNotContain("<h1>", text);
        Assert.DoesNotContain("color:red", text);
    }

    [Fact]
    public void XHTML给排版引擎的是干净的正文结构()
    {
        var html = EbookOps.ToXhtml(EbookOps.Load(EpubFixture.Build(_dir, "排版书")));

        Assert.Contains("<div class=\"cover\"><h1 class=\"book\">少年王</h1>", html);
        Assert.Contains("<p class=\"by\">作者：抚琴的人</p>", html);
        Assert.Contains("<h2>第一章 出山</h2>", html);
        // 正文里的 & 和尖括号必须转义，否则段子里的 < 会把后面整本的标签结构撑坏
        Assert.Contains("<p>第二段 带&amp;符号与&lt;尖括号&gt;。</p>", html);
        // 章节标题本身就是正文第一段时只印一遍
        Assert.Equal(1, html.Split("第一章 出山").Length - 1);
        Assert.DoesNotContain("color:red", html);
    }

    [Fact]
    public void DRM书直接拒绝不解密()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => EbookOps.Load(EpubFixture.Build(_dir, "加密书", drm: true)));
        Assert.Contains("DRM", ex.Message);
    }

    [Fact]
    public void 图片书会明确说没有文字()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => EbookOps.Load(EpubFixture.Build(_dir, "扫描书", textless: true)));
        Assert.Contains("没有可提取的文字", ex.Message);
    }

    [Fact]
    public void 坏文件与假epub都给得出人话()
    {
        var junk = Path.Combine(_dir, "junk.epub");
        File.WriteAllText(junk, "这不是 zip");
        Assert.Contains("打不开", Assert.Throws<InvalidOperationException>(() => EbookOps.Load(junk)).Message);

        var fakeZip = Path.Combine(_dir, "fake.epub");
        using (var zip = ZipFile.Open(fakeZip, ZipArchiveMode.Create))
            zip.CreateEntry("readme.txt");
        Assert.Contains("container.xml", Assert.Throws<InvalidOperationException>(() => EbookOps.Load(fakeZip)).Message);
    }
}

public class EbookToolTests : IDisposable
{
    private sealed class StubLog : ILog
    {
        public void Debug(string m) { } public void Info(string m) { } public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qiang_epubtool_" + Guid.NewGuid().ToString("N")[..8]);

    public EbookToolTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public async Task 整本转TXT_落在小秘目录且不动原书()
    {
        var epub = EpubFixture.Build(_dir, "少年王");
        var before = File.ReadAllBytes(epub);

        var result = await Run(new EpubToTxtTool(Services()), epub);

        Assert.True(result.Success, result.Error);
        var txt = Assert.Single(result.OutputFiles);
        Assert.Equal(Path.Combine(Path.Combine(_dir, "少年王_小秘"), "少年王.txt"), txt);
        Assert.True(File.Exists(txt));
        var bytes = File.ReadAllBytes(txt);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray()); // 无 BOM 时记事本可能猜 GBK → 中文乱码
        Assert.Contains("第一章 出山", File.ReadAllText(txt));
        Assert.True(before.SequenceEqual(File.ReadAllBytes(epub)), "源文件被改写了");
    }

    [Fact]
    public async Task 每章一个TXT_带序号与章节名()
    {
        var epub = EpubFixture.Build(_dir, "分章书");
        var result = await Run(new EpubToTxtTool(Services()), epub, new() { ["split"] = "chapters" });

        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.OutputFiles.Count);
        Assert.All(result.OutputFiles, p => Assert.Equal(Path.Combine(_dir, "分章书_小秘"), Path.GetDirectoryName(p)));
        Assert.Equal("001 第一章 出山.txt", Path.GetFileName(result.OutputFiles[0]));
        Assert.Equal("002 第二章 入城.txt", Path.GetFileName(result.OutputFiles[1]));
    }

    [Fact]
    public async Task 成品再拖一次不会套两层小秘目录()
    {
        // 源文件已经在 _小秘 里时，产物要落在同一个目录，不能出现 _小秘_小秘
        var nested = Path.Combine(_dir, "二次书_小秘");
        var epub = EpubFixture.Build(nested, "二次书");

        var result = await Run(new EpubToTxtTool(Services()), epub);

        Assert.True(result.Success, result.Error);
        Assert.Equal(Path.Combine(nested, "二次书.txt"), Assert.Single(result.OutputFiles));
    }

    [Fact]
    public async Task 书籍信息给得出作者与章节数()
    {
        var result = await Run(new EbookInfoTool(Services()), EpubFixture.Build(_dir, "信息书"));

        Assert.True(result.Success, result.Error);
        Assert.Contains("抚琴的人", result.Message);
        Assert.Contains("2 节", result.Message);
    }

    [Fact]
    public async Task mobi只会被诚实拒绝()
    {
        var mobi = Path.Combine(_dir, "书.mobi");
        File.WriteAllText(mobi, "BOOKMOBI 头都不对也没关系");

        var result = await Run(new EpubToTxtTool(Services()), mobi);
        Assert.False(result.Success);
        Assert.Contains("EPUB", result.Error);
        Assert.Contains("Calibre", result.Error);
    }

    [Fact]
    public async Task 排版组件没起来时转PDF如实说()
    {
        // Services() 里没有 Agent，正是装机上内置组件没起来的那条路径：要说人话，不能把异常抛到界面上
        var result = await Run(new EpubToPdfTool(Services()), EpubFixture.Build(_dir, "转PDF书"));

        Assert.False(result.Success);
        Assert.Contains("重启强哥小秘", result.Error);
    }

    private static ToolServices Services() => new() { Log = new StubLog(), Settings = new AppSettings() };

    private static async Task<ToolResult> Run(IQiangTool tool, string file,
        Dictionary<string, object?>? parameters = null)
    {
        var request = new ToolRequest
        {
            ToolId = tool.Id,
            Targets =
            [
                new TargetContext { TargetType = TargetType.File, FilePath = file, FilePaths = [file] },
            ],
            Parameters = parameters is null ? [] : new Dictionary<string, object?>(parameters),
        };
        return await tool.ExecuteAsync(request, null, CancellationToken.None);
    }
}

public class EbookCatalogTests
{
    private static FileDescriptor Descriptor(string format) =>
        new(@"C:\fixture." + format, false, FileCategory.Ebook, format, "application/epub+zip",
            10, DateTimeOffset.UnixEpoch, 1.0, null);

    private static IReadOnlyCollection<IQiangTool> RealTools() =>
        ToolFactory.CreateDefault(new ToolServices { Log = new NullLog(), Settings = new AppSettings() }).All;

    private sealed class NullLog : ILog
    {
        public void Debug(string m) { } public void Info(string m) { } public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    [Fact]
    public void epub菜单有可点的转TXT()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions([Descriptor("epub")], RealTools());

        Assert.Contains("转 TXT", actions.Select(a => a.Label));
        var perChapter = Assert.Single(actions, a => a.Label == "转 TXT（一章一个文件）");
        Assert.Equal(FileCapabilityState.Ready, perChapter.State);
        Assert.Equal("chapters", perChapter.Parameters["split"]);
        Assert.Equal(FileCapabilityState.Ready, Assert.Single(actions, a => a.Label == "查看书籍信息").State);
        // 电子书没有「打包为 ZIP」那一类兜底按钮时也不该冒出别的类别动作
        Assert.DoesNotContain(actions, a => a.ToolId.StartsWith("file.video.", StringComparison.Ordinal));
    }

    [Fact]
    public void epub菜单的转PDF是能点的那一行()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions([Descriptor("epub")], RealTools());

        var toPdf = Assert.Single(actions, a => a.ToolId == "file.epub_to_pdf");
        Assert.Equal("转 PDF…", toPdf.Label);
        Assert.Equal(FileCapabilityState.NeedsInput, toPdf.State);
        // 只让人挑开本，而且自带默认值
        Assert.Equal("pageSize", Assert.Single(toPdf.Fields).Key);
        // 它是过线的散项：单本 epub 的菜单不再因为这一行冒出一个只装灰按钮的「更多功能」
        Assert.DoesNotContain(FileMenuLayout.Arrange(actions), e => e.Label == FileMenuLayout.MoreLabel);
    }

    [Fact]
    public void 探针说全灭时转PDF依然不灰显()
    {
        // 装机实测踩到的：App 启动后头十几秒 agent 还在起来，探针这会儿报"没有"。
        // 随包组件不是"用户没装的引擎"，所以这一行不能跟着灰成「重启强哥小秘即可」；
        // 真的缺引擎的行（Ghostscript）必须还是灰的——否则这条断言就只是"探针没生效"的假绿。
        var actions = FileCapabilityCatalog.CreateDefault(_ => false)
            .GetActions([Descriptor("epub")], RealTools());

        var toPdf = Assert.Single(actions, a => a.ToolId == "file.epub_to_pdf");
        Assert.Equal(FileCapabilityState.NeedsInput, toPdf.State);

        var pdfCompress = Assert.Single(
            FileCapabilityCatalog.CreateDefault(_ => false)
                .GetActions([new(@"C:\fixture.pdf", false, FileCategory.Pdf, "pdf", "application/pdf",
                    10, DateTimeOffset.UnixEpoch, 1.0, null)], RealTools()),
            a => a.ToolId == "file.pdf_compress");
        Assert.Equal(FileCapabilityState.Unavailable, pdfCompress.State);
    }

    [Fact]
    public void mobi只给诚实灰显不给假按钮()
    {
        var actions = FileCapabilityCatalog.CreateDefault(_ => true).GetActions([Descriptor("mobi")], RealTools());

        Assert.DoesNotContain(actions, a => a.Label.StartsWith("转 TXT", StringComparison.Ordinal)
            && a.State != FileCapabilityState.Unavailable);
        var grey = Assert.Single(actions, a => a.Label == "转 TXT（非 epub 格式）");
        Assert.Equal(FileCapabilityState.Unavailable, grey.State);
        Assert.Contains("Calibre", grey.UnavailableReason);
        // 探针说一切引擎都在（_ => true）也不能把不支持的格式点亮——这是假按钮的根源
        // mobi 的转 PDF 连灰显都没有：本机解析不了就是没有这件事，留一行灰的只会让人以为差一个开关
        Assert.DoesNotContain(actions, a => a.ToolId == "file.epub_to_pdf");
    }
}
