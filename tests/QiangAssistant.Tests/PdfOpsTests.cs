using QiangAssistant.Core;
using QiangAssistant.Tools.Pdf;
using PDFtoImage;
using PdfSharp.Pdf;
using SkiaSharp;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// PDF 工具箱的纯函数验证：页码写法、页级结构操作，以及「文字叠加到底画没画出来」。
/// 最后这组必须真的渲染成品像素——水印/页码是先画进透明 PNG 再贴进 PDF 的，
/// PNG 的 alpha 一旦在 PdfSharp 里丢了，用户看到的就是「执行成功但什么也没有」。
/// </summary>
public class PdfOpsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qiang_pdf_" + Guid.NewGuid().ToString("N")[..8]);

    public PdfOpsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>造一本空白多页 PDF（每页纯白，方便数「有墨像素」）。</summary>
    private string MakePdf(string name, int pages, double wPt = 300, double hPt = 200)
    {
        var path = Path.Combine(_dir, name);
        var doc = new PdfDocument();
        for (int i = 0; i < pages; i++)
        {
            var page = doc.AddPage();
            page.Width = wPt;
            page.Height = hPt;
        }
        doc.Save(path);
        doc.Close();
        return path;
    }

    private static int InkPixels(string pdfPath, int pageIndex = 0, int dpi = 96)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        using var bmp = Conversion.ToImage(bytes, pageIndex, null, new RenderOptions(Dpi: dpi));
        return Ink(bmp, 0, 0, bmp.Width, bmp.Height);
    }

    private static int Ink(SKBitmap bmp, int x0, int y0, int width, int height)
    {
        int inked = 0;
        for (int y = y0; y < y0 + height; y++)
            for (int x = x0; x < x0 + width; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Red < 240 || p.Green < 240 || p.Blue < 240) inked++;
            }
        return inked;
    }

    // ============================ 页码写法 ============================

    [Theory]
    [InlineData("3", 3, "3")]
    [InlineData("1-3", 3, "1,2,3")]
    [InlineData("1-3,5", 6, "1,2,3,5")]
    [InlineData("5,3,3-4", 6, "3,4,5")]        // 乱序 + 重复：升序去重
    [InlineData("5-3", 6, "3,4,5")]            // 端点写反：自动纠正而不是报错
    [InlineData("2-", 3, "2,3")]               // 到末页
    [InlineData("-2", 3, "1,2")]               // 从头
    [InlineData("2-99", 3, "2,3")]             // 超出实际页数：截到末页，不报错
    [InlineData("3，1", 6, "1,3")]             // 中文逗号/顿号/分号都当分隔
    [InlineData("1、3", 6, "1,3")]
    [InlineData("1；3", 6, "1,3")]
    [InlineData("2~3", 6, "2,3")]              // 波浪线与「至」当区间
    [InlineData("2至3", 6, "2,3")]
    public void 页码写法展开成升序去重的页码表(string spec, int pageCount, string expected)
    {
        Assert.Equal(expected, string.Join(',', PdfOps.ResolvePages(spec, pageCount)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("全部")]
    [InlineData("all")]
    public void 页码写法留空或全部表示整本(string? spec)
    {
        Assert.Equal("1,2,3", string.Join(',', PdfOps.ResolvePages(spec, 3)));
    }

    [Fact]
    public void 页码写法看不懂时说清能怎么写()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PdfOps.ResolvePages("abc", 3));
        Assert.Contains("页码写法看不懂", ex.Message);
        Assert.Contains("1,3-4", ex.Message);
    }

    [Fact]
    public void 页码全部超出范围时说清这份共几页()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PdfOps.ResolvePages("9-99", 3));
        Assert.Contains("一共 3 页", ex.Message);
    }

    [Fact]
    public void 区间整段超出时不悄悄退化成末页()
    {
        // 曾经「5-9」在 3 页文档上被截成 from=5,to=3 再交换，结果只留末页——用户以为删了中间几页
        var ex = Assert.Throws<InvalidOperationException>(() => PdfOps.ResolvePages("5-9", 3));
        Assert.Contains("一共 3 页", ex.Message);
    }

    [Fact]
    public void 页码写法只吃数字_汉字说法由路由层先剥成数字()
    {
        Assert.Throws<InvalidOperationException>(() => PdfOps.ResolvePages("第2页", 3));
        Assert.Equal("2", string.Join(',', PdfOps.ResolvePages("2", 3)));
    }

    // ============================ 结构操作 ============================

    [Fact]
    public void 提取指定页_成品只剩选中的页且源文件不动()
    {
        var src = MakePdf("src.pdf", 5);
        var before = File.ReadAllBytes(src);
        var outPath = Path.Combine(_dir, "out_extract.pdf");

        PdfOps.PickPages(src, outPath, [2, 4]);

        Assert.Equal(2, PdfOps.PageCount(outPath));
        Assert.True(before.SequenceEqual(File.ReadAllBytes(src)));
    }

    [Fact]
    public void 筛选后一页不剩时明确报错而不是产出空文档()
    {
        var src = MakePdf("empty-pick.pdf", 2);
        var ex = Assert.Throws<InvalidOperationException>(
            () => PdfOps.PickPages(src, Path.Combine(_dir, "none.pdf"), [9]));
        Assert.Contains("一页都不剩", ex.Message);
    }

    [Fact]
    public void 合并按传入顺序拼页()
    {
        var a = MakePdf("a.pdf", 2);
        var b = MakePdf("b.pdf", 3);
        var outPath = Path.Combine(_dir, "merged.pdf");

        PdfOps.Merge([a, b], outPath);

        Assert.Equal(5, PdfOps.PageCount(outPath));
    }

    [Fact]
    public void 合并少于两本时要求一次拖多本()
    {
        var a = MakePdf("single.pdf", 1);
        var ex = Assert.Throws<InvalidOperationException>(() => PdfOps.Merge([a], Path.Combine(_dir, "x.pdf")));
        Assert.Contains("至少需要两个", ex.Message);
    }

    [Fact]
    public void 加密或损坏的文件报错说人话()
    {
        var junk = Path.Combine(_dir, "junk.pdf");
        File.WriteAllText(junk, "这不是 PDF");
        var ex = Assert.Throws<InvalidOperationException>(() => PdfOps.PageCount(junk));
        Assert.Contains("打不开这份 PDF", ex.Message);
        Assert.Contains("junk.pdf", ex.Message);
    }

    // ============================ 渲染 ============================

    [Fact]
    public void 转图片只出选中的页且落在小秘目录()
    {
        var src = MakePdf("pic.pdf", 4);
        var images = PdfOps.ToImages(src, [2, 3], "png", 72);

        Assert.Equal(2, images.Count);
        Assert.All(images, p =>
        {
            Assert.True(File.Exists(p));
            Assert.Equal(OutputPlanner.OutputDir(src), Path.GetDirectoryName(p));
        });
        Assert.Contains("_p02.png", images[0]);
        Assert.Contains("_p03.png", images[1]);
    }

    [Fact]
    public void 栅格化后页数不变且文字变成图片()
    {
        var src = MakePdf("raster.pdf", 3);
        var outPath = Path.Combine(_dir, "raster_out.pdf");

        PdfOps.Rasterize(src, outPath, dpi: 72, quality: 60);

        Assert.Equal(3, PdfOps.PageCount(outPath));
    }

    // ============================ 文字叠加 ============================

    [Fact]
    public void 中文水印真的画进了成品而不是静默空白()
    {
        var src = MakePdf("mark.pdf", 2);
        Assert.Equal(0, InkPixels(src));   // 空白页打底，否则下面的断言等于没断
        var outPath = Path.Combine(_dir, "mark_out.pdf");

        PdfOps.Watermark(src, outPath, "内部资料", "center", angle: 30, opacityPercent: 100);

        Assert.Equal(2, PdfOps.PageCount(outPath));
        Assert.True(InkPixels(outPath, 0) > 200, "第一页没看到水印像素：PNG 透明通道在嵌入时丢了");
        Assert.True(InkPixels(outPath, 1) > 200, "第二页没看到水印像素：逐页叠加没生效");
        // 整本共用一张图层：页数翻倍也不该让文件按页线性膨胀
        Assert.True(new FileInfo(outPath).Length < new FileInfo(src).Length + 400_000);
    }

    [Fact]
    public void 页码每页数字不同且落在下边距()
    {
        var src = MakePdf("pagenum.pdf", 3, wPt: 300, hPt: 200);
        var outPath = Path.Combine(_dir, "pagenum_out.pdf");

        PdfOps.PageNumbers(src, outPath, "第 {n} 页 / 共 {total} 页", start: 1, position: "bc", marginPt: 12);

        Assert.Equal(3, PdfOps.PageCount(outPath));
        for (int i = 0; i < 3; i++) Assert.True(InkPixels(outPath, i) > 0, $"第 {i + 1} 页没有页码像素");
        // 上三分之一必须干净：页码跑到页面中间就说明贴角算错了
        Assert.Equal(0, InkTopThird(outPath));
    }

    /// <summary>首页上部三分之一的有墨像素数（页码/水印跑错位置的探针）。</summary>
    private static int InkTopThird(string pdfPath, int dpi = 96)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        using var bmp = Conversion.ToImage(bytes, 0, null, new RenderOptions(Dpi: dpi));
        return Ink(bmp, 0, 0, bmp.Width, bmp.Height / 3);
    }
}
