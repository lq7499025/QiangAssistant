using QiangAssistant.Core;
using SkiaSharp;

namespace QiangAssistant.Tools.Image;

/// <summary>
/// 图片 → PDF（PdfSharp，MIT）。一页一张图，图片按 96dpi 折算成点后等比放进页面。
/// JPG 由 PdfSharp 以 /DCTDecode 原字节嵌入，不会二次有损压缩。
/// </summary>
public static class ImagePdfService
{
    /// <summary>像素按 96dpi 折成磅：1px = 0.75pt。EXIF 里标 300dpi 的照片也一样，反正都会被等比缩到页面内。</summary>
    private const double PxToPt = 0.75;

    /// <summary>
    /// 导出 PDF。pageSize=a4/letter/auto（auto 表示页面贴合图片，适合扫描件打印）；
    /// orientation=auto/landscape/portrait（auto 时按图片横竖向逐页决定）；marginPt 是页边距。
    /// </summary>
    public static string ToPdf(IReadOnlyList<string> imagePaths, string outPath,
        string pageSize = "a4", int marginPt = 24, string orientation = "auto")
    {
        if (imagePaths.Count == 0) throw new InvalidOperationException("没有要导出的图片。");
        marginPt = Math.Clamp(marginPt, 0, 200);
        var mode = (pageSize ?? "a4").Trim().ToLowerInvariant();
        if (mode is not ("a4" or "letter" or "auto")) mode = "a4";
        var orient = (orientation ?? "auto").Trim().ToLowerInvariant();

        var images = new List<(global::PdfSharp.Drawing.XImage Image, IDisposable? Owned)>();
        using var doc = new global::PdfSharp.Pdf.PdfDocument();
        try
        {
            foreach (var path in imagePaths)
            {
                var loaded = Load(path);
                images.Add(loaded);
                var img = loaded.Image;
                double iw = Math.Max(1, img.PixelWidth * PxToPt), ih = Math.Max(1, img.PixelHeight * PxToPt);
                var page = doc.AddPage();

                if (mode == "auto")
                {
                    page.Width = global::PdfSharp.Drawing.XUnit.FromPoint(iw + 2 * marginPt);
                    page.Height = global::PdfSharp.Drawing.XUnit.FromPoint(ih + 2 * marginPt);
                    Draw(img, page, marginPt, marginPt, iw, ih);
                    continue;
                }

                var (baseW, baseH) = mode == "letter" ? (612.0, 792.0) : (595.28, 841.89);
                bool landscape = orient switch
                {
                    "landscape" => true,
                    "portrait" => false,
                    _ => iw > ih,
                };
                double pw = landscape ? baseH : baseW, ph = landscape ? baseW : baseH;
                page.Width = global::PdfSharp.Drawing.XUnit.FromPoint(pw);
                page.Height = global::PdfSharp.Drawing.XUnit.FromPoint(ph);

                double availW = Math.Max(1, pw - 2 * marginPt), availH = Math.Max(1, ph - 2 * marginPt);
                double scale = Math.Min(availW / iw, availH / ih);
                double w = iw * scale, h = ih * scale;
                Draw(img, page, (pw - w) / 2, (ph - h) / 2, w, h);
            }
            doc.Save(outPath);
        }
        finally
        {
            // XImage 在 Save 之前必须一直持有句柄，否则 JPEG 数据流已被关掉
            foreach (var (img, owned) in images)
            {
                img.Dispose();
                owned?.Dispose();
            }
        }
        return outPath;
    }

    /// <summary>
    /// PdfSharp 只认 JPEG/PNG/GIF/TIFF 的字节，WebP 与 BMP 会直接抛「Unsupported image format」。
    /// 认不出的走 Skia 转一手：不透明的转 JPEG（否则整本 PDF 能涨十倍体积），带透明的转 PNG 保住透明。
    /// </summary>
    private static (global::PdfSharp.Drawing.XImage Image, IDisposable? Owned) Load(string path)
    {
        if (OutputPlanner.NormalizeExt(Path.GetExtension(path)) is "jpg" or "jpeg" or "png")
        {
            try { return (global::PdfSharp.Drawing.XImage.FromFile(path), null); }
            catch (Exception) { /* 后缀与内容对不上：退回转码，别整单失败 */ }
        }

        using var bmp = ImageOps.Decode(path) ?? throw new InvalidOperationException($"读不出这张图片：{path}");
        bool opaque = bmp.AlphaType == SKAlphaType.Opaque;
        var bytes = ImageOps.EncodeBytes(bmp, opaque ? "jpg" : "png", opaque ? 92 : 100);
        var stream = new MemoryStream(bytes, writable: false);
        try
        {
            return (global::PdfSharp.Drawing.XImage.FromStream(stream), stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void Draw(global::PdfSharp.Drawing.XImage img, global::PdfSharp.Pdf.PdfPage page,
        double x, double y, double w, double h)
    {
        using var gfx = global::PdfSharp.Drawing.XGraphics.FromPdfPage(page);
        gfx.DrawImage(img, new global::PdfSharp.Drawing.XRect(x, y, w, h));
    }
}
