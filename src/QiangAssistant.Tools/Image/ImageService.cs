using SkiaSharp;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Image;

/// <summary>图片压缩/转格式（SkiaSharp，MIT 许可证）。支持 JPG/PNG/WebP/BMP/GIF 输入。</summary>
public static class ImageService
{
    public static readonly string[] SupportedInput = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];

    public static bool IsSupportedInput(string path)
    {
        if (!File.Exists(path)) return false;
        try { return new FileInspector().Inspect(path).Category == FileCategory.Image; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>压缩单张图。JPEG/WebP 同格式降质量；PNG 转 WebP（保留透明通道、体积显著减小）。</summary>
    public static string Compress(string path, int quality = 75, string suffix = "compressed")
    {
        using var bmp = Decode(path) ?? throw new InvalidOperationException($"无法解码图片: {path}");
        var format = new FileInspector().Inspect(path).Format;
        (SKEncodedImageFormat fmt, string outExt) = format switch
        {
            "jpg" or "jpeg" => (SKEncodedImageFormat.Jpeg, ".jpg"),
            "webp" => (SKEncodedImageFormat.Webp, ".webp"),
            "png" => (SKEncodedImageFormat.Webp, ".webp"),
            _ => (SKEncodedImageFormat.Jpeg, ".jpg"),
        };
        var outPath = OutputPlanner.EnsureFile(path, outExt, out _, suffix);
        Encode(bmp, outPath, fmt, quality);
        return outPath;
    }

    /// <summary>
    /// 转格式。PNG/BMP/TIFF 本来就是逐像素无损的；透明像素在 JPG/BMP/TIFF 这类无 alpha 的目标里填白
    /// （由 ImageOps.Encode 决定）。源是无损格式时 WebP 也走无损，转格式不该顺手掉画质。
    /// </summary>
    public static string Convert(string path, string targetExt, int quality = 95)
    {
        using var bmp = Decode(path) ?? throw new InvalidOperationException($"无法解码图片: {path}");
        var outPath = OutputPlanner.EnsureFile(path, targetExt, out _, "converted");
        var ext = OutputPlanner.NormalizeExt(targetExt);
        var webpLossless = ext == "webp" && LosslessSource(path);
        ImageOps.Encode(bmp, outPath, quality, webpLossless);
        return outPath;
    }

    /// <summary>源格式自己就是无损的（照片类 JPG 除外——它已经掉过画质，再走无损 WebP 只是白胖）。</summary>
    private static bool LosslessSource(string path) =>
        new FileInspector().Inspect(path).Format is "png" or "bmp" or "tiff" or "gif";

    /// <summary>
    /// 无损压缩：输出与输入逐像素一致，只减小体积。
    /// PNG → 最优 PNG（zlib 级别 9 + 多种过滤取最小）；WebP → 无损 WebP；JPG → 不支持（本身已是有损格式）。
    /// 返回 (输出路径, 是否确实变小)。若优化后更大则保留原文件。
    /// </summary>
    public static (string Path, bool Improved) CompressLossless(string path)
    {
        var format = new FileInspector().Inspect(path).Format;
        if (format is "jpg" or "jpeg")
            throw new InvalidOperationException(
                "JPG 本身是有损格式，无法在不损失画质的前提下继续压缩。" +
                "如需明显减小体积请用「压缩图片」（有损，画质 75），或先把图片转成 PNG 再无损压缩。");

        using var bmp = Decode(path) ?? throw new InvalidOperationException($"无法解码图片: {path}");
        var stem = Path.GetFileNameWithoutExtension(path);

        if (format == "webp")
        {
            using var pix = bmp.PeekPixels();
            using var data = pix.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 100));
            if (data is null) throw new InvalidOperationException("WebP 无损编码失败。");
            if (data.Size >= new FileInfo(path).Length)
                return (path, false); // 原图已更优，不替换（也先别建出空的 _小秘 目录）
            var outPath = OutputPlanner.EnsureFile(path, ".webp", out _, "lossless");
            using var fs = File.Create(outPath);
            data.SaveTo(fs);
            return (outPath, true);
        }

        // PNG：多种过滤策略都编码一遍（全部无损），取最小；试编码落在临时目录，不污染源目录
        Directory.CreateDirectory(Paths.TempDir);
        string? best = null; long bestSize = new FileInfo(path).Length;
        foreach (var filter in new[]
                 {
                     SKPngEncoderFilterFlags.NoFilters,
                     SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up,
                     SKPngEncoderFilterFlags.AllFilters,
                 })
        {
            var candidate = Path.Combine(Paths.TempDir, $"{stem}_lossless_tmp{Guid.NewGuid():N}.png");
            using var pix2 = bmp.PeekPixels();
            using var data = pix2.Encode(new SKPngEncoderOptions(filter, 9));
            if (data is null) continue;
            using (var fs = File.Create(candidate)) data.SaveTo(fs);
            var len = new FileInfo(candidate).Length;
            if (len < bestSize)
            {
                if (best is not null) { try { File.Delete(best); } catch { } }
                bestSize = len; best = candidate;
            }
            else File.Delete(candidate);
        }

        if (best is null) return (path, false); // 原图已是最优
        var finalPath = OutputPlanner.EnsureFile(path, ".png", out _, "lossless");
        File.Move(best, finalPath);
        return (finalPath, true);
    }

    /// <summary>校验两个图片文件逐像素一致（无损压缩正确性验证用）。</summary>
    public static bool PixelsEqual(string a, string b)
    {
        using var ba = Decode(a); using var bb = Decode(b);
        if (ba is null || bb is null) return false;
        if (ba.Width != bb.Width || ba.Height != bb.Height) return false;
        var da = ba.Bytes; var db = bb.Bytes;
        if (da.Length != db.Length) return false;
        return da.SequenceEqual(db);
    }

    /// <summary>Skia 优先、WIC 兜底（TIFF 等 Skia 解不动的格式）。</summary>
    private static SKBitmap? Decode(string path) => ImageOps.Decode(path);

    private static void Encode(SKBitmap bmp, string outPath, SKEncodedImageFormat fmt, int quality)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(fmt, quality) ?? throw new InvalidOperationException("图片编码失败");
        using var fs = File.Create(outPath);
        data.SaveTo(fs);
    }
}
