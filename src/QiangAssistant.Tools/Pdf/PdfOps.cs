using QiangAssistant.Core;
using QiangAssistant.Tools.Image;
using PDFtoImage;
using SkiaSharp;
using PdfDocument = global::PdfSharp.Pdf.PdfDocument;
using PdfPage = global::PdfSharp.Pdf.PdfPage;
using PdfDocumentOpenMode = global::PdfSharp.Pdf.IO.PdfDocumentOpenMode;
using PdfReader = global::PdfSharp.Pdf.IO.PdfReader;
using XGraphics = global::PdfSharp.Drawing.XGraphics;
using XImage = global::PdfSharp.Drawing.XImage;
using XUnit = global::PdfSharp.Drawing.XUnit;

namespace QiangAssistant.Tools.Pdf;

/// <summary>
/// PDF 页级操作，全进程内（PdfSharp 改结构，PDFtoImage/Skia 渲染），零安装：
/// 提取/删除指定页、多本合并、逐页转图、图片化瘦身、水印、页码。
///
/// 文本叠加（水印/页码）**不走 PdfSharp 的 XFont**：PdfSharp 6 在 .NET 上默认只有拉丁字形包
/// （PdfSharp.WPFonts.dll），中文会静默画成空白，用户既看不到报错也看不到字。
/// 这里一律先用 Skia 把文字画进透明 PNG 再贴——Skia 能拿到系统字体（见 ImageOps.CjkTypeface）。
/// </summary>
public static class PdfOps
{
    /// <summary>水印整页图层的渲染倍率：2px/pt ≈ 144dpi，够打印也够屏幕看。</summary>
    private const float StampScale = 2f;

    /// <summary>页码小块图层的渲染倍率：字号小，倍率要高一点才不会糊。</summary>
    private const float SmallStampScale = 3f;

    public static int PageCount(string pdfPath)
    {
        using var doc = Open(pdfPath, PdfDocumentOpenMode.Import);
        return doc.PageCount;
    }

    private static PdfDocument Open(string pdfPath, PdfDocumentOpenMode mode)
    {
        try
        {
            return PdfReader.Open(pdfPath, mode);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"打不开这份 PDF（{Path.GetFileName(pdfPath)}）：文件可能已加密、损坏或不是 PDF。原始信息：{ex.Message}");
        }
    }

    // ============================ 页码规格 ============================

    /// <summary>
    /// 页码写法 → 1 基、升序、去重的页码表。接受 <c>3</c>、<c>1-5</c>、<c>1,3-4</c>、<c>2-</c>（到末页）、
    /// <c>-3</c>（从头）；空或「全部」= 整本。端点写反自动纠正，超出实际页数的数字丢掉。
    /// </summary>
    public static List<int> ResolvePages(string? spec, int pageCount)
    {
        var text = (spec ?? "").Trim()
            .Replace('，', ',').Replace('、', ',').Replace('；', ',').Replace(';', ',')
            .Replace('－', '-').Replace('~', '-').Replace('至', '-');
        if (text.Length == 0 || text is "全部" or "所有" or "all")
            return Enumerable.Range(1, pageCount).ToList();

        var kept = new List<int>();
        foreach (var token in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = token.Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length == 1)
            {
                AddPage(kept, ParsePage(parts[0], text), pageCount);
                continue;
            }
            if (parts.Length != 2) throw BadPages(text);
            // 先把写反的端点纠正，再截到实际页数：反过来的话「5-9」在 3 页文档上会被悄悄当成「3」，
            // 用户以为删了中间几页，实际只留末页。宁可报「没有对应的页」。
            int rawFrom = parts[0].Length == 0 ? 1 : ParsePage(parts[0], text);
            int rawTo = parts[1].Length == 0 ? pageCount : ParsePage(parts[1], text);
            if (rawFrom > rawTo) (rawFrom, rawTo) = (rawTo, rawFrom);
            for (int p = Math.Max(1, rawFrom); p <= Math.Min(rawTo, pageCount); p++) AddPage(kept, p, pageCount);
        }
        var result = kept.Distinct().OrderBy(p => p).ToList();
        if (result.Count == 0) throw BadPages(text, pageCount);
        return result;
    }

    private static void AddPage(List<int> kept, int page, int pageCount)
    {
        if (page >= 1 && page <= pageCount) kept.Add(page);
    }

    private static int ParsePage(string token, string spec) =>
        int.TryParse(token, out var n) ? n : throw BadPages(spec);

    private static InvalidOperationException BadPages(string spec, int pageCount = 0) => new(
        pageCount == 0
            ? $"页码写法看不懂：「{spec}」。可以用「3」「1-5」「1,3-4」，留空表示全部。"
            : $"「{spec}」在这份 PDF 里没有对应的页（它一共 {pageCount} 页）。");

    // ============================ 结构操作 ============================

    /// <summary>按给定页集合生成新 PDF（提取指定页 / 删除指定页共用）。</summary>
    public static string PickPages(string pdfPath, string outPath, IReadOnlyList<int> keep)
    {
        var wanted = keep.ToHashSet();
        using var source = Open(pdfPath, PdfDocumentOpenMode.Import);
        using var doc = new PdfDocument();
        for (int i = 0; i < source.PageCount; i++)
            if (wanted.Contains(i + 1)) doc.AddPage(source.Pages[i]);
        if (doc.PageCount == 0)
            throw new InvalidOperationException($"筛选后一页都不剩（这份 PDF 共 {source.PageCount} 页）。");
        doc.Save(outPath);
        return outPath;
    }

    /// <summary>多本 PDF 按传入顺序合并成一本文档。</summary>
    public static string Merge(IReadOnlyList<string> pdfPaths, string outPath,
        IProgress<ToolProgress>? progress = null, CancellationToken ct = default)
    {
        if (pdfPaths.Count < 2) throw new InvalidOperationException("合并至少需要两个 PDF（一次拖多本）。");
        var sources = new List<PdfDocument>();
        using var doc = new PdfDocument();
        try
        {
            for (int i = 0; i < pdfPaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var source = Open(pdfPaths[i], PdfDocumentOpenMode.Import);
                sources.Add(source);
                for (int p = 0; p < source.PageCount; p++) doc.AddPage(source.Pages[p]);
                progress?.Report(new ToolProgress
                {
                    Percent = (i + 1) * 100.0 / pdfPaths.Count,
                    Message = $"已并入 {i + 1}/{pdfPaths.Count} 本：{Path.GetFileName(pdfPaths[i])}",
                });
            }
            doc.Save(outPath);
        }
        finally
        {
            // 导入的页引用着源文档，Save 之前不能提前释放
            foreach (var source in sources) source.Dispose();
        }
        return outPath;
    }

    // ============================ 渲染 ============================

    /// <summary>逐页渲染成图片（png/jpg/webp），只输出 keep 里的页。返回成品路径列表。</summary>
    public static List<string> ToImages(string pdfPath, IReadOnlyList<int> keep, string format, int dpi,
        IProgress<ToolProgress>? progress = null, CancellationToken ct = default)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        var pageCount = Conversion.GetPageCount(bytes);
        if (pageCount <= 0) throw new InvalidOperationException("PDF 页数为 0 或文件损坏。");
        var wanted = keep.Where(p => p >= 1 && p <= pageCount).OrderBy(p => p).ToList();
        if (wanted.Count == 0) throw new InvalidOperationException("没有可导出的页面。");

        var dir = OutputPlanner.EnsureDir(OutputPlanner.OutputDir(pdfPath));
        var outputs = new List<string>();
        for (int i = 0; i < wanted.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var page = wanted[i];
            using var bmp = Conversion.ToImage(bytes, page - 1, null, new RenderOptions(Dpi: dpi));
            var path = FileNameGenerator.Unique(OutputPlanner.PlanFile(pdfPath, dir, format, $"p{page:00}"));
            ImageOps.Encode(bmp, path, 92);
            outputs.Add(path);
            progress?.Report(new ToolProgress
            {
                Percent = (i + 1) * 100.0 / wanted.Count,
                Message = $"已导出第 {page} 页（{i + 1}/{wanted.Count}）",
            });
        }
        return outputs;
    }

    /// <summary>
    /// 整本栅格化成图片版 PDF：扫描件/内嵌大图最有效的瘦身手段，本机没有 Ghostscript 也能压。
    /// 页面磅尺寸按渲染结果反算，版式大小不变；代价是文字不能再选中复制（调用方必须提前说明）。
    /// </summary>
    public static string Rasterize(string pdfPath, string outPath, int dpi, int quality,
        IProgress<ToolProgress>? progress = null, CancellationToken ct = default)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        var pageCount = Conversion.GetPageCount(bytes);
        if (pageCount <= 0) throw new InvalidOperationException("PDF 页数为 0 或文件损坏。");

        var images = new List<XImage>();
        using var doc = new PdfDocument();
        var tempDir = Path.Combine(Paths.TempDir, "pdfimg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            for (int i = 0; i < pageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var bmp = Conversion.ToImage(bytes, i, null, new RenderOptions(Dpi: dpi));
                var jpeg = Path.Combine(tempDir, $"p{i:000}.jpg");
                ImageOps.Encode(bmp, jpeg, Math.Clamp(quality, 30, 95));
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(bmp.Width * 72.0 / dpi);
                page.Height = XUnit.FromPoint(bmp.Height * 72.0 / dpi);
                var img = XImage.FromFile(jpeg);
                images.Add(img);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawImage(img, 0, 0, page.Width.Point, page.Height.Point);
                progress?.Report(new ToolProgress
                {
                    Percent = (i + 1) * 100.0 / pageCount,
                    Message = $"已重排第 {i + 1}/{pageCount} 页",
                });
            }
            doc.Save(outPath);
        }
        finally
        {
            foreach (var img in images) img.Dispose();
            try { Directory.Delete(tempDir, true); } catch { }
        }
        return outPath;
    }

    // ============================ 文本叠加 ============================

    /// <summary>
    /// 水印：按首页尺寸渲染**一张**透明 PNG，逐页铺满叠加——只嵌一张图，
    /// 三百页也不会把文件撑爆。position 是九宫格位置，angle 为倾斜角度（0 = 水平）。
    /// </summary>
    public static string Watermark(string pdfPath, string outPath, string text, string position = "center",
        double angle = 30, int opacityPercent = 20, int fontSizePt = 0, string? colorHex = null,
        IProgress<ToolProgress>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("请先输入水印文字。");
        var face = ImageOps.CjkTypeface()
            ?? throw new InvalidOperationException("这台机器找不到可用的中文字体，水印会画成空白。");
        try
        {
            var ink = ImageOps.ParseColor(colorHex, new SKColor(0x80, 0x80, 0x80))
                .WithAlpha((byte)(Math.Clamp(opacityPercent, 3, 100) * 255 / 100));
            using var doc = Open(pdfPath, PdfDocumentOpenMode.Modify);
            if (doc.PageCount == 0) throw new InvalidOperationException("这份 PDF 没有页面。");
            double wPt = Math.Max(1, doc.Pages[0].Width.Point), hPt = Math.Max(1, doc.Pages[0].Height.Point);
            float size = fontSizePt > 0 ? fontSizePt : (float)Math.Clamp(wPt / 7, 14, 110);
            using var stamp = RenderTextStamp(text, (int)(wPt * StampScale), (int)(hPt * StampScale),
                size * StampScale, face, ink, angle, position);

            using var overlay = new Overlay();
            var image = overlay.Add(stamp);
            for (int i = 0; i < doc.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                var page = doc.Pages[i];
                overlay.Draw(image, page, 0, 0, Math.Max(1, page.Width.Point), Math.Max(1, page.Height.Point));
                progress?.Report(new ToolProgress
                {
                    Percent = (i + 1) * 100.0 / doc.PageCount,
                    Message = $"已加水印 {i + 1}/{doc.PageCount} 页",
                });
            }
            doc.Save(outPath);
        }
        finally
        {
            face.Dispose();
        }
        return outPath;
    }

    /// <summary>
    /// 页码：每页只渲染文字那一小块 PNG 贴在角上（不是整页图层），所以逐页文字不同也不会撑大文件。
    /// format 里 <c>{n}</c> 是当前页、<c>{total}</c> 是总页数；start 是第一页显示的数字。
    /// </summary>
    public static string PageNumbers(string pdfPath, string outPath, string format = "{n}", int start = 1,
        string position = "bc", int fontSizePt = 0, int marginPt = 24, string? colorHex = null,
        IProgress<ToolProgress>? progress = null, CancellationToken ct = default)
    {
        var pattern = string.IsNullOrWhiteSpace(format) ? "{n}" : format;
        var face = ImageOps.CjkTypeface()
            ?? throw new InvalidOperationException("这台机器找不到可用的中文字体，页码会画成空白。");
        try
        {
            var ink = ImageOps.ParseColor(colorHex, SKColors.Black);
            float size = fontSizePt > 0 ? Math.Clamp(fontSizePt, 6, 72) : 11;
            int margin = Math.Clamp(marginPt, 0, 200);
            using var doc = Open(pdfPath, PdfDocumentOpenMode.Modify);
            int total = doc.PageCount;
            if (total == 0) throw new InvalidOperationException("这份 PDF 没有页面。");
            using var overlay = new Overlay();
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var page = doc.Pages[i];
                var text = pattern.Replace("{n}", (start + i).ToString()).Replace("{total}", total.ToString());
                var (pxW, pxH) = Measure(text, face, size * SmallStampScale);
                using var stamp = RenderTextStamp(text, pxW, pxH, size * SmallStampScale, face, ink, 0, "center");
                // 画布尺寸就是文字尺寸，换算回磅之后贴角上才对得齐边距
                double textWPt = pxW / SmallStampScale, textHPt = pxH / SmallStampScale;
                var (x, y) = Corner(position, page.Width.Point, page.Height.Point, textWPt, textHPt, margin);
                overlay.Draw(overlay.Add(stamp), page, x, y, textWPt, textHPt);
                progress?.Report(new ToolProgress
                {
                    Percent = (i + 1) * 100.0 / total,
                    Message = $"已加页码 {i + 1}/{total} 页",
                });
            }
            doc.Save(outPath);
        }
        finally
        {
            face.Dispose();
        }
        return outPath;
    }

    /// <summary>文字块在页面上的落点（九宫格 + 页边距）。坐标以页面左上角为原点。</summary>
    private static (double X, double Y) Corner(string position, double w, double h, double tw, double th, double margin)
    {
        var p = (position ?? "bc").Trim().ToLowerInvariant();
        double x = p switch
        {
            "tl" or "bl" or "left" => margin,
            "tc" or "bc" or "bottom" or "top" or "center" => Math.Max(margin, (w - tw) / 2),
            _ => Math.Max(margin, w - margin - tw),
        };
        double y = p switch
        {
            "tl" or "tc" or "tr" or "top" => margin,
            "center" => Math.Max(margin, (h - th) / 2),
            _ => Math.Max(margin, h - margin - th),
        };
        return (Math.Clamp(x, 0, Math.Max(0, w - tw)), Math.Clamp(y, 0, Math.Max(0, h - th)));
    }

    /// <summary>量出一行文字在给定字号下的画布尺寸（含 8px 呼吸位，免得贴边被裁）。</summary>
    private static (int Width, int Height) Measure(string text, SKTypeface face, float fontSize)
    {
        using var font = new SKFont(face, fontSize);
        using var blob = SKTextBlob.Create(text, font, SKPoint.Empty);
        var b = blob?.Bounds ?? new SKRect(0, 0, text.Length * fontSize, fontSize);
        return ((int)Math.Ceiling(b.Width) + 8, (int)Math.Ceiling(b.Height) + 8);
    }

    /// <summary>把一行文字画进透明画布（放不下则整体缩字号），可绕落点中心旋转。</summary>
    private static SKBitmap RenderTextStamp(string text, int widthPx, int heightPx, float fontSize,
        SKTypeface face, SKColor color, double angle, string position)
    {
        var bmp = new SKBitmap(new SKImageInfo(Math.Max(1, widthPx), Math.Max(1, heightPx),
            SKColorType.Bgra8888, SKAlphaType.Premul));
        bmp.Erase(SKColors.Transparent);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        float size = Math.Max(6f, fontSize);
        float availW = Math.Max(1f, bmp.Width - 8f);
        using (var probe = new SKFont(face, size))
        using (var measured = SKTextBlob.Create(text, probe, SKPoint.Empty))
        {
            var width = measured?.Bounds.Width ?? 0;
            if (width > availW) size = Math.Max(6f, size * availW / width);
        }
        using var font = new SKFont(face, size);
        using var blob = SKTextBlob.Create(text, font, SKPoint.Empty)
            ?? throw new InvalidOperationException("文字无法渲染，请检查字体是否可用。");
        var b = blob.Bounds;

        float cx = position switch
        {
            "tl" or "bl" or "left" => b.MidX + 4,
            "tr" or "br" or "right" => bmp.Width - (b.Width - b.MidX) - 4,
            _ => bmp.Width / 2f,
        };
        float cy = position switch
        {
            "tl" or "tr" or "top" => b.MidY + 4,
            "bl" or "br" or "bottom" => bmp.Height - (b.Height - b.MidY) - 4,
            _ => bmp.Height / 2f,
        };
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Save();
            canvas.Translate(cx, cy);
            if (Math.Abs(angle) > 0.01) canvas.RotateDegrees((float)angle);
            // blob 以基线为原点，对齐落点要按字形框中心偏移
            canvas.DrawText(blob, -b.MidX, -b.MidY, paint);
            canvas.Restore();
        }
        return bmp;
    }

    /// <summary>一次叠加操作内共用的 XImage/流句柄：PdfSharp 要到 Save 才写图，提前释放会丢图。</summary>
    private sealed class Overlay : IDisposable
    {
        private readonly List<IDisposable> _owned = new();

        public XImage Add(byte[] png)
        {
            var stream = new MemoryStream(png, writable: false);
            _owned.Add(stream);
            var image = XImage.FromStream(stream);
            _owned.Add(image);
            return image;
        }

        public XImage Add(SKBitmap bmp) => Add(ImageOps.EncodeBytes(bmp, "png", 100));

        public void Draw(XImage image, PdfPage page, double x, double y, double w, double h)
        {
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(image, x, y, w, h);
        }

        public void Dispose()
        {
            foreach (var d in _owned)
            {
                try { d.Dispose(); } catch { }
            }
        }
    }
}
