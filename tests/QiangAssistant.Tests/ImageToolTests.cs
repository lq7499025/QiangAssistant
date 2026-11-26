using QiangAssistant.Core;
using QiangAssistant.Tools.Image;
using QiangAssistant.Tools.Tools;
using SkiaSharp;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>图片几何与编解码的纯函数验证（不落盘、不起工具，跑得快）。</summary>
public class ImageOpsGeometryTests
{
    [Fact]
    public void 等比只给宽时另一边按比例算且取偶数()
    {
        Assert.Equal((640, 448), ImageOps.FitSize(1000, 700, 640, null, keepRatio: true));
        // 300×200 按宽 101 缩放：原始结果 101×67.3，两边都要抬到偶数
        var (w, h) = ImageOps.FitSize(300, 200, 101, null, keepRatio: true);
        Assert.Equal((102, 68), (w, h));
        Assert.Equal(0, w % 2);
        Assert.Equal(0, h % 2);
    }

    [Fact]
    public void 不等比时两边各自独立取目标值()
    {
        Assert.Equal((320, 240), ImageOps.FitSize(1000, 700, 320, 240, keepRatio: false));
        // 只给一边时另一边保持原值；0 当作没填
        Assert.Equal((320, 700), ImageOps.FitSize(1000, 700, 320, 0, keepRatio: false));
    }

    [Fact]
    public void 等比放进框里取更小的那个缩放比()
    {
        // 1000×500 放进 300×300：受宽限制
        Assert.Equal((300, 150), ImageOps.FitSize(1000, 500, 300, 300, keepRatio: true));
    }

    [Theory]
    [InlineData("16:9", true)]
    [InlineData("16：9", true)]   // 中文全角冒号
    [InlineData("16x9", true)]
    [InlineData("16×9", true)]
    [InlineData("1.7778", true)]
    [InlineData("0:9", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 比例解析认常见写法(string? text, bool ok)
    {
        Assert.Equal(ok, ImageOps.TryRatio(text, out double ratio));
        if (ok) Assert.Equal(16.0 / 9.0, ratio, 3);
    }

    [Fact]
    public void 居中裁比例只裁多出来的那边()
    {
        Assert.Equal((100, 200), ImageOps.CropForRatio(400, 200, 0.5));  // 1:2 竖幅：宽裁一半
        Assert.Equal((200, 200), ImageOps.CropForRatio(200, 400, 1.0));  // 1:1 方图：高裁到与宽同
        Assert.Equal((100, 100), ImageOps.CropForRatio(100, 100, 1.0));  // 已经合比例：一个像素不裁
    }

    [Fact]
    public void 补白改比例一个像素都不裁()
    {
        Assert.Equal((400, 800), ImageOps.PadForRatio(400, 200, 0.5));
        Assert.Equal((400, 200), ImageOps.PadForRatio(400, 200, 2.0));
    }

    [Theory]
    [InlineData("cw90", 200, 400)]
    [InlineData("ccw90", 200, 400)]
    [InlineData("180", 400, 200)]
    [InlineData("hflip", 400, 200)]
    [InlineData("vflip", 400, 200)]
    public void 旋转90交换宽高_其余保持(string mode, int w, int h) =>
        Assert.Equal((w, h), ImageOps.RotatedSize(400, 200, mode));

    [Fact]
    public void 裁剪越界要报错而不是悄悄补黑边()
    {
        using var src = Solid(100, 100, SKColors.Red);
        Assert.Throws<InvalidOperationException>(() => ImageOps.Crop(src, 90, 0, 50, 50).Dispose());
        Assert.Throws<InvalidOperationException>(() => ImageOps.Crop(src, -1, 0, 10, 10).Dispose());
    }

    [Fact]
    public void 写不出的扩展名要直接说明()
    {
        using var src = Solid(10, 10, SKColors.Red);
        var ex = Assert.Throws<InvalidOperationException>(
            () => ImageOps.Encode(src, Path.Combine(Path.GetTempPath(), "qiang_unsupported.heic")));
        Assert.Contains("不支持", ex.Message);
    }

    private static SKBitmap Solid(int w, int h, SKColor color)
    {
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        new SKCanvas(bmp).Clear(color);
        return bmp;
    }
}

/// <summary>位图操作：尺寸、裁剪、旋转、拼接、压体积、水印。</summary>
public class ImageOpsPixelTests
{
    [Fact]
    public void Fill模式成品精确等于目标尺寸()
    {
        using var src = VerticalStripes(1000, 500);
        using var dst = ImageOps.Resize(src, 300, 300, keepRatio: true, "fill", SKColors.White);
        Assert.Equal((300, 300), (dst.Width, dst.Height));
    }

    [Fact]
    public void Pad模式补齐到精确尺寸且四角是底色()
    {
        using var src = Solid(1000, 500, SKColors.Red);
        using var dst = ImageOps.Resize(src, 300, 300, keepRatio: true, "pad", SKColors.Blue);
        Assert.Equal((300, 300), (dst.Width, dst.Height));
        Assert.Equal(SKColors.Blue.WithAlpha(255), dst.GetPixel(1, 1));     // 上留白
        Assert.Equal(SKColors.Red.WithAlpha(255), dst.GetPixel(150, 150));  // 画面居中
    }

    [Fact]
    public void 不等比模式直接拉伸到目标()
    {
        using var src = Solid(100, 100, SKColors.Gray);
        using var dst = ImageOps.Resize(src, 300, 100, keepRatio: false, "fit", SKColors.White);
        Assert.Equal((300, 100), (dst.Width, dst.Height));
    }

    [Fact]
    public void 宽高都没填时拒绝而不是产出原图()
    {
        using var src = Solid(50, 50, SKColors.Gray);
        var ex = Assert.Throws<InvalidOperationException>(
            () => ImageOps.Resize(src, 0, null, keepRatio: true, "fit", SKColors.White).Dispose());
        Assert.Contains("宽或高", ex.Message);
    }

    [Fact]
    public void 居中裁比例留下的是中间那条()
    {
        using var src = HorizontalBands(400, 200);
        using var dst = ImageOps.CropCenter(src, 0.5);
        Assert.Equal((100, 200), (dst.Width, dst.Height));
        Assert.Equal(SKColors.Green.WithAlpha(255), dst.GetPixel(50, 100)); // 中间那条是绿的
    }

    [Fact]
    public void 顺时针转90宽高互换且方向对()
    {
        using var src = Solid(200, 100, SKColors.Red);
        using (var canvas = new SKCanvas(src))
            canvas.DrawRect(0, 0, 100, 50, new SKPaint { Color = SKColors.Blue }); // 左上角一块蓝

        using var dst = ImageOps.RotateFlip(src, "cw90");
        Assert.Equal((100, 200), (dst.Width, dst.Height));
        // 原左上 → 顺时针 90° 后到了右上
        Assert.Equal(SKColors.Blue.WithAlpha(255), dst.GetPixel(98, 5));
        Assert.Equal(SKColors.Red.WithAlpha(255), dst.GetPixel(2, 190));
    }

    [Fact]
    public void 镜像后首末列与首末行互换()
    {
        using var src = new SKBitmap(40, 10, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(src))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(0, 0, 4, 10, new SKPaint { Color = SKColors.Black });
        }
        using var hflip = ImageOps.RotateFlip(src, "hflip");
        Assert.Equal(SKColors.White.WithAlpha(255), hflip.GetPixel(0, 5));
        Assert.Equal(SKColors.Black.WithAlpha(255), hflip.GetPixel(39, 5));

        using var vflip = ImageOps.RotateFlip(src, "vflip");
        Assert.Equal(SKColors.Black.WithAlpha(255), vflip.GetPixel(0, 9));
        Assert.Equal(SKColors.Black.WithAlpha(255), vflip.GetPixel(0, 0));
    }

    [Fact]
    public void 不支持的旋转方式要说清可选值()
    {
        using var src = Solid(10, 10, SKColors.Red);
        var ex = Assert.Throws<InvalidOperationException>(() => ImageOps.RotateFlip(src, "cw45").Dispose());
        Assert.Contains("cw90", ex.Message);
    }

    [Fact]
    public void 纵向拼长图统一宽度并累加高度()
    {
        using var a = Solid(300, 200, SKColors.Red);
        using var b = Solid(150, 100, SKColors.Blue);
        using var dst = ImageOps.Stitch([a, b], "vertical", gap: 10);
        // 统一宽度取最小 150 → a 缩成 150×100，b 原样 150×100，再加 10px 间隔
        Assert.Equal((150, 210), (dst.Width, dst.Height));
        Assert.Equal(SKColors.Red.WithAlpha(255), dst.GetPixel(75, 50));
        Assert.Equal(SKColors.Blue.WithAlpha(255), dst.GetPixel(75, 160));
    }

    [Fact]
    public void 横向拼长图统一高度并累加宽度()
    {
        using var a = Solid(300, 200, SKColors.Red);
        using var b = Solid(150, 100, SKColors.Blue);
        using var dst = ImageOps.Stitch([a, b], "horizontal", gap: 0);
        // 统一高度取最小 100 → a 变 150×100，b 保持 150×100
        Assert.Equal((300, 100), (dst.Width, dst.Height));
    }

    [Fact]
    public void 压缩到指定体积_达标时不超过目标体积()
    {
        using var src = VerticalStripes(2400, 1800);
        const long target = 60 * 1024;
        var (bytes, quality, reached) = ImageOps.CompressToBytes(src, "jpg", target);
        Assert.True(reached, "平滑大图压到 60KB 应该能做到");
        Assert.True(bytes.LongLength <= target, $"实际 {bytes.LongLength} 超出目标 {target}");
        Assert.InRange(quality, 5, 95);
    }

    [Fact]
    public void 压缩到指定体积_做不到时返回最小值并如实标记()
    {
        using var src = Noisy(800, 600, 0);
        var (bytes, _, reached) = ImageOps.CompressToBytes(src, "jpg", 100);
        Assert.False(reached);
        Assert.True(bytes.LongLength > 100);
    }

    [Fact]
    public void 中文字体探测要真的覆盖汉字()
    {
        var face = ImageOps.CjkTypeface();
        // 这台机器（以及任何带中文运行时的 Windows）必须有；真没有也不该抛异常，只是水印会变方块并由工具说明
        Assert.NotNull(face);
        Assert.True(ImageOps.CoversCjk(face!));
    }

    [Fact]
    public void 水印画进像素且不改尺寸()
    {
        using var src = Solid(600, 400, SKColors.White);
        using var dst = ImageOps.Watermark(src, "强哥小秘·内部资料", "br", 90, null,
            color: new SKColor(0x33, 0x33, 0x33));
        Assert.Equal((600, 400), (dst.Width, dst.Height));
        Assert.False(src.Bytes.ToArray().SequenceEqual(dst.Bytes.ToArray()), "加水印后像素必须发生变化");
        // 右下角一带有字，左上角保持干净
        Assert.True(CountInk(dst, 360, 240, 600, 400) > 200, "右下区域应画进水印");
        Assert.Equal(0, CountInk(dst, 0, 0, 200, 120));
    }

    [Fact]
    public void 文字超宽时自动缩到放得下()
    {
        using var src = Solid(200, 60, SKColors.White);
        using var dst = ImageOps.Watermark(src, "很长很长很长的水印文字内容", "center", 90, null,
            color: SKColors.Black);
        Assert.Equal((200, 60), (dst.Width, dst.Height));
        Assert.True(CountInk(dst, 0, 0, 200, 60) > 0, "缩排后文字仍要画得进去");
    }

    [Fact]
    public void 空文字直接拒绝而不是画出空白图()
    {
        using var src = Solid(50, 50, SKColors.White);
        Assert.Throws<InvalidOperationException>(() => ImageOps.Watermark(src, "  ").Dispose());
    }

    [Fact]
    public void 底色解析接受三位六位与非法值()
    {
        Assert.Equal(new SKColor(0xF0, 0xF0, 0xF0), ImageOps.ParseColor("F0F0F0", SKColors.Black));
        Assert.Equal(new SKColor(0xFF, 0x00, 0x00), ImageOps.ParseColor("#f00", SKColors.Black));
        Assert.Equal(SKColors.Black, ImageOps.ParseColor("不是颜色", SKColors.Black));
        Assert.Equal(SKColors.Black, ImageOps.ParseColor(null, SKColors.Black));
    }

    /// <summary>统计矩形范围内被写过（非纯白）的像素数，用来确认水印真画上去了。</summary>
    private static int CountInk(SKBitmap bmp, int x0, int y0, int x1, int y1)
    {
        int count = 0;
        for (int y = y0; y < Math.Min(y1, bmp.Height); y++)
            for (int x = x0; x < Math.Min(x1, bmp.Width); x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Red < 250 || p.Green < 250 || p.Blue < 250) count++;
            }
        return count;
    }

    private static SKBitmap Solid(int w, int h, SKColor color)
    {
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        new SKCanvas(bmp).Clear(color);
        return bmp;
    }

    /// <summary>左红 / 中绿 / 右蓝，验证横向居中裁切保留的是中间那条。</summary>
    private static SKBitmap HorizontalBands(int w, int h)
    {
        var bmp = Solid(w, h, SKColors.White);
        using var canvas = new SKCanvas(bmp);
        canvas.DrawRect(0, 0, w / 3f, h, new SKPaint { Color = SKColors.Red });
        canvas.DrawRect(w / 3f, 0, w / 3f, h, new SKPaint { Color = SKColors.Green });
        canvas.DrawRect(2 * w / 3f, 0, w / 3f, h, new SKPaint { Color = SKColors.Blue });
        return bmp;
    }

    /// <summary>三色竖条：平滑、JPG 压得动，用来验证「压到目标体积」的成功分支。</summary>
    private static SKBitmap VerticalStripes(int w, int h)
    {
        var bmp = Solid(w, h, SKColors.White);
        using var canvas = new SKCanvas(bmp);
        for (int i = 0; i < 3; i++)
            canvas.DrawRect(i * w / 3f, 0, w / 3f, h, new SKPaint { Color = new SKColor((byte)(40 * i), 90, 200) });
        return bmp;
    }

    /// <summary>大量随机小色块：高频细节，JPG 压到几百字节绝无可能，用来验证「达不到」这条诚实分支。</summary>
    private static SKBitmap Noisy(int w, int h, int seed)
    {
        var bmp = Solid(w, h, SKColors.White);
        using var canvas = new SKCanvas(bmp);
        var rnd = new Random(seed);
        var paint = new SKPaint();
        for (int i = 0; i < 6000; i++)
        {
            paint.Color = new SKColor((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
            canvas.DrawRect(rnd.Next(w), rnd.Next(h), 4, 4, paint);
        }
        return bmp;
    }
}

/// <summary>图片工具端到端：源文件绝不被改，成品一律落在 &lt;原名&gt;_小秘/ 里。</summary>
public class ImageToolTests : IDisposable
{
    private sealed class StubLog : ILog
    {
        public void Debug(string m) { } public void Info(string m) { } public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qiang_img_" + Guid.NewGuid().ToString("N")[..8]);

    public ImageToolTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public async Task 改尺寸_源文件不动且成品落在小秘目录()
    {
        var png = Write("photo.png", 1000, 700, SKColors.Orange);
        var result = await Run(new ImageResizeTool(Services()), [png],
            new() { ["width"] = "640", ["keepRatio"] = "true" });

        Assert.True(result.Success, result.Error);
        var output = Assert.Single(result.OutputFiles);
        Assert.Equal(Path.Combine(OutputPlanner.OutputDir(png), "photo_resized.png"), output);
        Assert.Contains("640×448", result.Message);
        using (var bmp = ImageOps.Decode(output))
            Assert.Equal((640, 448), (bmp!.Width, bmp.Height));
    }

    [Fact]
    public async Task 改尺寸_宽高都没填时给出可执行的提示()
    {
        var png = Write("blank.png", 100, 100, SKColors.Gray);
        var result = await Run(new ImageResizeTool(Services()), [png]);
        Assert.False(result.Success);
        Assert.Contains("宽或高", result.Error);
        Assert.Empty(result.OutputFiles);
    }

    [Fact]
    public async Task 改比例_裁掉多余并回报成品尺寸()
    {
        var jpg = Write("wide.jpg", 1200, 400, SKColors.Teal);
        var result = await Run(new ImageCropTool(Services()), [jpg], new() { ["ratio"] = "1:1" });

        Assert.True(result.Success, result.Error);
        Assert.Contains("1:1", result.Message);
        using (var bmp = ImageOps.Decode(Assert.Single(result.OutputFiles)))
            Assert.Equal(bmp!.Width, bmp.Height);
    }

    [Fact]
    public async Task 改比例_不选比例时提示先选()
    {
        var png = Write("noratio.png", 100, 100, SKColors.Gray);
        var result = await Run(new ImageCropTool(Services()), [png]);
        Assert.False(result.Success);
        Assert.Contains("比例", result.Error);
    }

    [Fact]
    public async Task 旋转_逆时针90度宽高互换()
    {
        var png = Write("turn.png", 300, 100, SKColors.Navy);
        var result = await Run(new ImageRotateTool(Services()), [png], new() { ["mode"] = "ccw90" });

        Assert.True(result.Success, result.Error);
        Assert.Contains("逆时针转90°", result.Message);
        using (var bmp = ImageOps.Decode(Assert.Single(result.OutputFiles)))
            Assert.Equal((100, 300), (bmp!.Width, bmp.Height));
    }

    [Fact]
    public async Task 压缩到指定体积_达标时回报实际大小()
    {
        var jpg = Path.Combine(_dir, "big.jpg");
        using (var bmp = Noisy(1600, 1200, 3)) Save(jpg, bmp, SKEncodedImageFormat.Jpeg, 98);
        long before = new FileInfo(jpg).Length;
        int targetKB = (int)Math.Max(40, before / 1024 / 4);

        var result = await Run(new ImageCompressTargetTool(Services()), [jpg],
            new() { ["targetKB"] = targetKB.ToString() });

        Assert.True(result.Success, result.Error);
        Assert.DoesNotContain("超出", result.Message);
        var output = Assert.Single(result.OutputFiles);
        Assert.True(new FileInfo(output).Length <= (long)targetKB * 1024,
            $"目标 {targetKB}KB，实际 {new FileInfo(output).Length}");
        Assert.True(new FileInfo(output).Length < before);
        Assert.Contains(ImageOps.SizeOf((long)targetKB * 1024), result.Message);
    }

    [Fact]
    public async Task 压缩到指定体积_达不到时说明是质量到底而不是失败()
    {
        var png = WriteNoise("noise.png", 800, 600);
        var result = await Run(new ImageCompressTargetTool(Services()), [png], new() { ["targetKB"] = "1" });

        Assert.True(result.Success, result.Error);
        Assert.Contains("超出", result.Message);
        Assert.Contains("改小尺寸", result.Message);
    }

    [Fact]
    public async Task 压缩到指定体积_没填目标时提示()
    {
        var png = Write("notarget.png", 100, 100, SKColors.Gray);
        var result = await Run(new ImageCompressTargetTool(Services()), [png]);
        Assert.False(result.Success);
        Assert.Contains("目标体积", result.Error);
    }

    [Fact]
    public async Task 加水印_中文水印真的画进像素()
    {
        var png = Write("mark.png", 640, 480, SKColors.White);
        var result = await Run(new ImageWatermarkTool(Services()), [png], new()
        {
            ["text"] = "强哥小秘 · 严禁外传",
            ["position"] = "center",
            ["opacity"] = "90",
            ["color"] = "333333",
        });

        Assert.True(result.Success, result.Error);
        var output = Assert.Single(result.OutputFiles);
        using (var src = ImageOps.Decode(png))
        using (var dst = ImageOps.Decode(output))
        {
            Assert.Equal((src!.Width, src.Height), (dst!.Width, dst.Height));
            Assert.False(src.Bytes.ToArray().SequenceEqual(dst.Bytes.ToArray()), "水印必须真的画进像素");
        }
    }

    [Fact]
    public async Task 加水印_颜色参数会传进绘制而不是永远白色()
    {
        var png = Write("color.png", 640, 480, SKColors.White);
        var result = await Run(new ImageWatermarkTool(Services()), [png], new()
        {
            ["text"] = "红色水印",
            ["position"] = "center",
            ["opacity"] = "100",
            ["color"] = "FF0000",
        });

        Assert.True(result.Success, result.Error);
        using var dst = ImageOps.Decode(Assert.Single(result.OutputFiles));
        int red = 0;
        for (int y = 160; y < 320; y++)
            for (int x = 140; x < 500; x++)
            {
                var p = dst!.GetPixel(x, y);
                if (p.Red > 150 && p.Green < 110 && p.Blue < 110) red++;
            }
        // 白色水印在这里只留得下一条黑色投影边，个数远到不了这个量级
        Assert.True(red > 300, $"红色像素只有 {red}，color 参数没传进绘制");
    }

    [Fact]
    public async Task 加水印_没填文字时提示而不是产出原图()
    {
        var png = Write("empty.png", 100, 100, SKColors.White);
        var result = await Run(new ImageWatermarkTool(Services()), [png]);
        Assert.False(result.Success);
        Assert.Contains("水印文字", result.Error);
        Assert.Empty(result.OutputFiles);
    }

    [Fact]
    public async Task 单图转PDF_每张图片各出一个PDF()
    {
        var a = Write("a.png", 800, 600, SKColors.Red);
        var b = Write("b.jpg", 800, 600, SKColors.Blue);
        var result = await Run(new ImageToPdfTool(Services()), [a, b], new() { ["pageSize"] = "a4" });

        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.OutputFiles.Count);
        Assert.All(result.OutputFiles, p => Assert.Equal(".pdf", Path.GetExtension(p)));
        Assert.All(result.OutputFiles, p => Assert.Equal(1, PdfPages(p)));
    }

    [Fact]
    public async Task 单图转PDF_贴合纸张模式页面尺寸跟图走()
    {
        var png = Write("scan.png", 700, 300, SKColors.SlateGray);
        var result = await Run(new ImageToPdfTool(Services()), [png], new() { ["pageSize"] = "auto" });
        Assert.True(result.Success, result.Error);
        using var doc = global::PdfSharp.Pdf.IO.PdfReader.Open(Assert.Single(result.OutputFiles),
            global::PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        Assert.Equal(1, doc.PageCount);
        var page = doc.Pages[0];
        Assert.True(page.Width.Point > page.Height.Point, "700×300 的贴合页面应该是宽大于高");
    }

    [Fact]
    public async Task 多图合成PDF_页数等于图片数()
    {
        var a = Write("p1.png", 700, 500, SKColors.Red);
        var b = Write("p2.png", 700, 500, SKColors.Green);
        var c = Write("p3.png", 700, 500, SKColors.Blue);
        var result = await Run(new ImageMergePdfTool(Services()), [a, b, c]);

        Assert.True(result.Success, result.Error);
        Assert.Equal(3, PdfPages(Assert.Single(result.OutputFiles)));
        Assert.Contains("3 张", result.Message);
    }

    [Fact]
    public async Task 多图合成PDF_混合格式也能全部塞进去()
    {
        // PdfSharp 只认 JPEG/PNG/GIF/TIFF 的字节：webp 与 bmp 曾经让整单合成报「Unsupported image format」
        var jpg = Write("m1.jpg", 600, 400, SKColors.Red);
        var webp = Write("m2.webp", 600, 400, SKColors.Green);
        var bmp = Path.Combine(_dir, "m3.bmp");
        using (var raw = new SKBitmap(600, 400, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            new SKCanvas(raw).Clear(SKColors.Blue);
            ImageOps.Encode(raw, bmp); // BMP 只能走 WIC 写：Skia 的 BMP 编码器对 Bgra8888 直接返回 null
        }
        var alpha = WriteTransparent("m4.png", 600, 400);

        var result = await Run(new ImageMergePdfTool(Services()), [jpg, webp, bmp, alpha]);

        Assert.True(result.Success, result.Error);
        Assert.Equal(4, PdfPages(Assert.Single(result.OutputFiles)));
    }

    [Fact]
    public async Task 多图合成PDF_只有一张时说明要拖多张()
    {
        var a = Write("only.png", 100, 100, SKColors.Gray);
        var result = await Run(new ImageMergePdfTool(Services()), [a]);
        Assert.False(result.Success);
        Assert.Contains("两张", result.Error);
    }

    [Fact]
    public async Task 拼长图_按顺序拼成一张()
    {
        var a = Write("s1.png", 400, 200, SKColors.Red);
        var b = Write("s2.png", 400, 300, SKColors.Blue);
        var result = await Run(new ImageStitchTool(Services()), [a, b], new() { ["gap"] = "0" });

        Assert.True(result.Success, result.Error);
        using (var bmp = ImageOps.Decode(Assert.Single(result.OutputFiles)))
            Assert.Equal((400, 500), (bmp!.Width, bmp.Height));
    }

    [Fact]
    public async Task 统一转格式_TIFF与BMP写得出去也读得回来()
    {
        var png = Write("src.png", 120, 90, SKColors.Purple);
        foreach (var format in new[] { "tiff", "bmp" })
        {
            var result = await Run(new ImageConvertAnyTool(Services()), [png], new() { ["format"] = format });
            Assert.True(result.Success, $"{format}: {result.Error}");
            var output = Assert.Single(result.OutputFiles);
            Assert.Equal($".{format}", Path.GetExtension(output).ToLowerInvariant());
            using var bmp = ImageOps.Decode(output);
            Assert.NotNull(bmp);
        }
    }

    [Fact]
    public async Task 统一转格式_转JPG时透明填白并说明()
    {
        var png = WriteTransparent("alpha.png", 60, 60);
        var result = await Run(new ImageConvertAnyTool(Services()), [png], new() { ["format"] = "jpg" });

        Assert.True(result.Success, result.Error);
        Assert.Contains("填白", result.Message);
        using var decoded = ImageOps.Decode(Assert.Single(result.OutputFiles));
        var pixel = decoded!.GetPixel(30, 30);
        Assert.Equal((255, 255, 255), (pixel.Red, pixel.Green, pixel.Blue));
    }

    [Fact]
    public async Task 统一转格式_目标格式无损时逐像素一致()
    {
        // 噪声图是最狠的样本：任何一次有损编码都会被 PixelsEqual 抓到
        var png = WriteNoise("lossless.png", 64, 64);
        foreach (var fmt in new[] { "png", "webp", "tiff" })
        {
            var result = await Run(new ImageConvertAnyTool(Services()), [png], new() { ["format"] = fmt });
            Assert.True(result.Success, result.Error);
            Assert.True(ImageService.PixelsEqual(png, Assert.Single(result.OutputFiles)),
                $"转成 {fmt.ToUpperInvariant()} 不该掉画质");
        }
    }

    [Fact]
    public async Task 统一转格式_有损目标按画质参数走()
    {
        var png = WriteNoise("lossy-src.png", 64, 64);
        var result = await Run(new ImageConvertAnyTool(Services()), [png], new() { ["format"] = "jpg", ["quality"] = "60" });
        Assert.True(result.Success, result.Error);
        Assert.False(ImageService.PixelsEqual(png, Assert.Single(result.OutputFiles)), "JPG 是有损格式，不该假装无损");
    }

    [Fact]
    public async Task 统一转格式_不支持的目标格式给出可选项()
    {
        var png = Write("bad.png", 40, 40, SKColors.Gray);
        var result = await Run(new ImageConvertAnyTool(Services()), [png], new() { ["format"] = "psd" });
        Assert.False(result.Success);
        Assert.Contains("TIFF", result.Error);
    }

    [Fact]
    public async Task TIFF输入_能被认成图片并转成JPG()
    {
        var tiff = Path.Combine(_dir, "scan.tif");
        using (var bmp = new SKBitmap(200, 150, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            new SKCanvas(bmp).Clear(SKColors.DarkOliveGreen);
            ImageOps.Encode(bmp, tiff);   // 用自家编码器造一张真 TIFF
        }
        Assert.Equal(FileCategory.Image, new FileInspector().Inspect(tiff).Category);

        var result = await Run(new ImageConvertAnyTool(Services()), [tiff], new() { ["format"] = "jpg" });
        Assert.True(result.Success, result.Error);
        using (var bmp = ImageOps.Decode(Assert.Single(result.OutputFiles)))
            Assert.Equal((200, 150), (bmp!.Width, bmp.Height));
    }

    [Fact]
    public async Task GIF输入_按PNG输出并说明只处理了首帧()
    {
        var gif = Path.Combine(_dir, "anim.gif");
        File.WriteAllBytes(gif, MinimalGif);
        Assert.Equal("gif", new FileInspector().Inspect(gif).Format);

        var result = await Run(new ImageRotateTool(Services()), [gif], new() { ["mode"] = "180" });
        Assert.True(result.Success, result.Error);
        Assert.Contains("首帧", result.Message);
        Assert.Equal(".png", Path.GetExtension(Assert.Single(result.OutputFiles)));
    }

    [Fact]
    public async Task 二次拖入成品_不会产出小秘小秘目录()
    {
        var png = Write("nest.png", 800, 600, SKColors.SkyBlue);
        var first = Assert.Single((await Run(new ImageResizeTool(Services()), [png], new() { ["width"] = "400" })).OutputFiles);
        var second = await Run(new ImageResizeTool(Services()), [first], new() { ["width"] = "200" });

        var output = Assert.Single(second.OutputFiles);
        Assert.DoesNotContain("_小秘_小秘", output);
        Assert.Equal(OutputPlanner.OutputDir(png), Path.GetDirectoryName(output));
    }

    [Fact]
    public async Task 拖入非图片文件_工具直接说明而不是崩()
    {
        var txt = Path.Combine(_dir, "note.txt");
        File.WriteAllText(txt, "我不是图片");
        var result = await Run(new ImageCropTool(Services()), [txt], new() { ["ratio"] = "1:1" });
        Assert.False(result.Success);
        Assert.Contains("没有可裁剪", result.Error);
    }

    [Fact]
    public async Task 批量里有坏文件_好的照做并点名失败的()
    {
        var good = Write("good.png", 300, 200, SKColors.Red);
        var broken = Path.Combine(_dir, "broken.png");
        File.WriteAllBytes(broken, "PNG"u8.ToArray().Concat(new byte[30]).ToArray());

        var result = await Run(new ImageRotateTool(Services()), [good, broken], new() { ["mode"] = "180" });
        Assert.True(result.Success, result.Error);
        Assert.Contains("1/2", result.Message);
        Assert.Single(result.OutputFiles);
    }

    // ============================ helpers ============================

    private static ToolServices Services() => new() { Log = new StubLog(), Settings = new AppSettings() };

    /// <summary>跑一次工具，并顺手断言所有输入文件的字节前后完全一致——强哥小秘永不改源文件。</summary>
    private static async Task<ToolResult> Run(IQiangTool tool, IReadOnlyList<string> files,
        Dictionary<string, object?>? parameters = null)
    {
        var before = files.ToDictionary(f => f, File.ReadAllBytes);
        var request = new ToolRequest
        {
            ToolId = tool.Id,
            Targets = [.. files.Select(f => new TargetContext
            {
                TargetType = TargetType.File,
                FilePath = f,
                FilePaths = [f],
            })],
            Parameters = parameters is null ? [] : new Dictionary<string, object?>(parameters),
        };
        var result = await tool.ExecuteAsync(request, null, CancellationToken.None);
        foreach (var (path, bytes) in before)
        {
            Assert.True(File.Exists(path), $"源文件被删掉了：{path}");
            Assert.True(bytes.SequenceEqual(File.ReadAllBytes(path)), $"源文件被改写了：{path}");
        }
        return result;
    }

    private string Write(string name, int w, int h, SKColor color, int quality = 95)
    {
        var path = Path.Combine(_dir, name);
        using var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        new SKCanvas(bmp).Clear(color);
        Save(path, bmp, FormatOf(name), quality);
        return path;
    }

    /// <summary>全透明 PNG：验证转 JPG 时的填白分支。</summary>
    private string WriteTransparent(string name, int w, int h)
    {
        var path = Path.Combine(_dir, name);
        using var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        new SKCanvas(bmp).Clear(SKColors.Transparent);
        Save(path, bmp, SKEncodedImageFormat.Png, 100);
        return path;
    }

    /// <summary>噪声 PNG：WebP/JPG 都压不动它，用来走「达不到目标体积」这条分支。</summary>
    private string WriteNoise(string name, int w, int h)
    {
        var path = Path.Combine(_dir, name);
        using var bmp = Noisy(w, h, 7);
        Save(path, bmp, SKEncodedImageFormat.Png, 100);
        return path;
    }

    private static void Save(string path, SKBitmap bmp, SKEncodedImageFormat format, int quality)
    {
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(format, quality)
            ?? throw new InvalidOperationException($"测试夹具编码失败：{path}");
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    private static SKEncodedImageFormat FormatOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
        ".webp" => SKEncodedImageFormat.Webp,
        _ => SKEncodedImageFormat.Png,
    };

    private static int PdfPages(string path)
    {
        using var doc = global::PdfSharp.Pdf.IO.PdfReader.Open(path, global::PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        return doc.PageCount;
    }

    private static SKBitmap Noisy(int w, int h, int seed)
    {
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        var rnd = new Random(seed);
        var paint = new SKPaint();
        for (int i = 0; i < 6000; i++)
        {
            paint.Color = new SKColor((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
            canvas.DrawRect(rnd.Next(w), rnd.Next(h), 4, 4, paint);
        }
        return bmp;
    }

    /// <summary>最小的合法 GIF89a（1×1、一帧）：验证「动图只处理首帧」这条说明够用。</summary>
    private static readonly byte[] MinimalGif =
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00,
        0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x21, 0xF9, 0x04, 0x01, 0x00,
        0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
        0x00, 0x02, 0x02, 0x44, 0x01, 0x00, 0x3B,
    ];
}
