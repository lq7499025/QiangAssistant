using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;
using QiangAssistant.Core;
using WpfMedia = System.Windows.Media;
using WpfImaging = System.Windows.Media.Imaging;

namespace QiangAssistant.Tools.Image;

/// <summary>
/// 图片几何与编解码（SkiaSharp 为主，TIFF/BMP 与解码兜底走 WPF 自带的 WIC）。
/// 几何部分是纯函数（进尺寸、出尺寸/位图，不碰磁盘），单测直接断言；工具壳只做参数解析与批量循环。
/// </summary>
public static class ImageOps
{
    /// <summary>单边上限：再大只是把内存烧光，Skia/WIC 也会直接返回 null。</summary>
    public const int MaxSide = 20000;

    // ============================ 纯几何 ============================

    /// <summary>
    /// 等比缩放的目标尺寸（fit）：两边都给=装进这个框，只给一边=另一边按比例算。
    /// 结果取偶数——改完尺寸还要拼长图/喂编码器的链路都吃偶数边。
    /// </summary>
    public static (int Width, int Height) FitSize(int srcW, int srcH, int? width, int? height, bool keepRatio)
    {
        srcW = Positive(srcW);
        srcH = Positive(srcH);
        var w = PositiveOrNull(width);
        var h = PositiveOrNull(height);
        if (!keepRatio) return (ClampSide(w ?? srcW), ClampSide(h ?? srcH));
        if (w is null && h is null) return (Even(srcW), Even(srcH));

        double scale = w is not null && h is not null
            ? Math.Min((double)w / srcW, (double)h / srcH)
            : w is not null ? (double)w / srcW : (double)h!.Value / srcH;
        return (ClampSide(Even(srcW * scale)), ClampSide(Even(srcH * scale)));
    }

    /// <summary>填满目标框（cover）所需的缩放尺寸——之后再居中裁掉多出来的一两个像素。</summary>
    public static (int Width, int Height) CoverSize(int srcW, int srcH, int dstW, int dstH)
    {
        srcW = Positive(srcW); srcH = Positive(srcH);
        dstW = Positive(dstW); dstH = Positive(dstH);
        double scale = Math.Max((double)dstW / srcW, (double)dstH / srcH);
        return (Math.Max(dstW, Even(srcW * scale)), Math.Max(dstH, Even(srcH * scale)));
    }

    /// <summary>按目标比例（宽/高）从原图里能取出的最大居中框。</summary>
    public static (int Width, int Height) CropForRatio(int srcW, int srcH, double ratio)
    {
        srcW = Positive(srcW); srcH = Positive(srcH);
        if (!ValidRatio(ratio)) throw new InvalidOperationException("目标比例不合法。");
        int w = srcW, h = Even(srcW / ratio);
        if (h > srcH) { h = srcH; w = Even(srcH * ratio); }
        return (Math.Min(w, srcW), Math.Min(h, srcH));
    }

    /// <summary>按目标比例补齐画布（pad）需要的尺寸：一个像素都不裁。</summary>
    public static (int Width, int Height) PadForRatio(int srcW, int srcH, double ratio)
    {
        srcW = Positive(srcW); srcH = Positive(srcH);
        if (!ValidRatio(ratio)) throw new InvalidOperationException("目标比例不合法。");
        // 保宽补高：目标比例更“瘦”；保高补宽：目标比例更“胖”。两边都取刚好装下原图的最小尺寸。
        return ratio * srcH >= srcW
            ? (Math.Max(srcW, Even(srcH * ratio)), srcH)
            : (srcW, Math.Max(srcH, Even(srcW / ratio)));
    }

    private static bool ValidRatio(double ratio) =>
        ratio > 0 && !double.IsNaN(ratio) && !double.IsInfinity(ratio);

    /// <summary>「16:9」「16：9」「16x9」「1.7778」→ 宽/高。解析失败返回 false，让工具换成一句人话提示。</summary>
    public static bool TryRatio(string? text, out double ratio)
    {
        ratio = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim().Replace('：', ':').Replace('X', ':').Replace('x', ':').Replace('×', ':');
        var parts = normalized.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length == 2)
        {
            if (!TryNum(parts[0], out var w) || !TryNum(parts[1], out var h) || w <= 0 || h <= 0) return false;
            ratio = w / h;
            return true;
        }
        return parts.Length == 1 && TryNum(parts[0], out ratio) && ratio > 0;
    }

    private static bool TryNum(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ||
        double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v);

    /// <summary>旋转 90/270 交换宽高；180 与镜像不改尺寸。</summary>
    public static (int Width, int Height) RotatedSize(int srcW, int srcH, string mode) =>
        (mode ?? "").Trim().ToLowerInvariant() is "cw90" or "ccw90" or "cw270" or "ccw270"
            ? (srcH, srcW) : (srcW, srcH);

    /// <summary>取偶数（四舍五入后为奇数则 +1），并且不小于 1。</summary>
    public static int Even(double v)
    {
        int n = (int)Math.Round(v, MidpointRounding.AwayFromZero);
        if (n < 1) n = 1;
        return n % 2 == 0 ? n : n + 1;
    }

    private static int Positive(int v) => v <= 0 ? 1 : v;
    private static int? PositiveOrNull(int? v) => v is > 0 ? v : null;
    private static int ClampSide(int v) => Math.Clamp(Positive(v), 1, MaxSide);
    private static int ClampSide(double v) => ClampSide((int)Math.Round(v, MidpointRounding.AwayFromZero));

    // ============================ 解码 / 编码 ============================

    /// <summary>
    /// 解码：Skia 优先，解不动时退回 WPF 的 WIC（TIFF、部分 CMYK/渐进式 JPEG 只有 WIC 认）。
    /// 动图只会拿到首帧，调用方负责在消息里说明。
    /// </summary>
    public static SKBitmap? Decode(string path)
    {
        try
        {
            using var bmp = SKBitmap.Decode(path);
            if (bmp is not null) return bmp.Copy();
        }
        catch (Exception) { /* 交给 WIC 再试一次 */ }
        return DecodeWithWic(path);
    }

    private static SKBitmap? DecodeWithWic(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var decoder = WpfImaging.BitmapDecoder.Create(fs,
                WpfImaging.BitmapCreateOptions.PreservePixelFormat, WpfImaging.BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            var frame = new WpfImaging.FormatConvertedBitmap(decoder.Frames[0], WpfMedia.PixelFormats.Bgra32, null, 0);
            int stride = frame.PixelWidth * 4;
            var pixels = new byte[stride * frame.PixelHeight];
            frame.CopyPixels(pixels, stride, 0);

            // InstallPixels 不复制像素，位图必须能一直拿到这块内存 → 固定住，并在位图释放时解固定
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            var bmp = new SKBitmap();
            bmp.InstallPixels(
                new SKImageInfo(frame.PixelWidth, frame.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul),
                handle.AddrOfPinnedObject(), stride,
                static (_, context) => { if (context is GCHandle gch && gch.IsAllocated) gch.Free(); },
                handle);
            return bmp;
        }
        catch (Exception)
        {
            return null; // 两条路都不通 → 调用方报「无法解码图片」
        }
    }

    /// <summary>按扩展名编码落盘。JPG/BMP/TIFF 没有透明通道，透明区域填白。</summary>
    public static void Encode(SKBitmap bmp, string outPath, int quality = 95, bool webpLossless = false)
    {
        var ext = OutputPlanner.NormalizeExt(Path.GetExtension(outPath));
        switch (ext)
        {
            case "jpg": EncodeSk(bmp, outPath, SKEncodedImageFormat.Jpeg, quality, flatten: true); break;
            case "png": EncodeSk(bmp, outPath, SKEncodedImageFormat.Png, 100); break;
            case "webp" when webpLossless: EncodeWebpLossless(bmp, outPath); break;
            case "webp": EncodeSk(bmp, outPath, SKEncodedImageFormat.Webp, quality); break;
            case "bmp": EncodeWic(bmp, outPath, new WpfImaging.BmpBitmapEncoder()); break;
            case "tif" or "tiff":
                // WIC 编码，零新包；TIFF 在这里是存档/交换格式，默认不压缩
                EncodeWic(bmp, outPath, new WpfImaging.TiffBitmapEncoder());
                break;
            default:
                throw new InvalidOperationException($"暂不支持输出 {ext.ToUpperInvariant()} 格式（可选 JPG/PNG/WebP/BMP/TIFF）。");
        }
    }

    /// <summary>编码到内存（压缩到指定体积时反复二分质量，不落盘）。</summary>
    public static byte[] EncodeBytes(SKBitmap bmp, string ext, int quality)
    {
        ext = OutputPlanner.NormalizeExt(ext);
        var (fmt, flatten) = ext switch
        {
            "jpg" => (SKEncodedImageFormat.Jpeg, true),
            "png" => (SKEncodedImageFormat.Png, false),
            "webp" => (SKEncodedImageFormat.Webp, false),
            _ => throw new InvalidOperationException($"按体积压缩支持 JPG/WebP/PNG，收到 {ext}。"),
        };
        using var target = flatten ? Flatten(bmp, SKColors.White) : bmp.Copy();
        using var img = SKImage.FromBitmap(target);
        using var data = img.Encode(fmt, Math.Clamp(quality, 1, 100))
            ?? throw new InvalidOperationException("图片编码失败。");
        return data.ToArray();
    }

    /// <summary>无损 WebP：转格式时源本身就是无损格式（PNG/BMP/TIFF）才用，像素一个都不改。</summary>
    private static void EncodeWebpLossless(SKBitmap bmp, string path)
    {
        using var pix = bmp.PeekPixels();
        using var data = pix.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 100))
            ?? throw new InvalidOperationException("WebP 无损编码失败。");
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    private static void EncodeSk(SKBitmap bmp, string path, SKEncodedImageFormat fmt, int quality, bool flatten = false)
    {
        using var target = flatten ? Flatten(bmp, SKColors.White) : bmp.Copy();
        using var img = SKImage.FromBitmap(target);
        using var data = img.Encode(fmt, Math.Clamp(quality, 1, 100))
            ?? throw new InvalidOperationException("图片编码失败。");
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    private static void EncodeWic(SKBitmap bmp, string path, WpfImaging.BitmapEncoder encoder)
    {
        encoder.Frames.Add(WpfImaging.BitmapFrame.Create(ToBitmapSource(bmp)));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>
    /// Skia 位图 → WPF BitmapSource：先在内存里无损编码成 PNG 再让 WIC 读回来。
    /// 直接把 SKBitmap.Pixels 交给 BitmapSource.Create 会因为数组元素类型不合 WPF 的约定而抛异常。
    /// </summary>
    private static WpfImaging.BitmapSource ToBitmapSource(SKBitmap bmp)
    {
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("图片编码失败。");
        using var stream = new MemoryStream(data.ToArray());
        var decoder = WpfImaging.BitmapDecoder.Create(stream,
            WpfImaging.BitmapCreateOptions.PreservePixelFormat, WpfImaging.BitmapCacheOption.OnLoad);
        return decoder.Frames.Count > 0
            ? decoder.Frames[0]
            : throw new InvalidOperationException("图片转 WIC 帧失败。");
    }

    private static SKBitmap ToBgraPremul(SKBitmap src)
    {
        if (src.Info.ColorType == SKColorType.Bgra8888 && src.Info.AlphaType == SKAlphaType.Premul) return src.Copy();
        var dst = new SKBitmap(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        canvas.DrawBitmap(src, 0, 0);
        return dst;
    }

    /// <summary>透明像素铺到底色上（转 JPG 用）。</summary>
    public static SKBitmap Flatten(SKBitmap src, SKColor bg)
    {
        var dst = new SKBitmap(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(bg);
        canvas.DrawBitmap(src, 0, 0);
        return dst;
    }

    // ============================ 位图操作 ============================

    public static SKBitmap Scale(SKBitmap src, int width, int height) =>
        src.Resize(new SKImageInfo(ClampSide(width), ClampSide(height)),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None))
        ?? throw new InvalidOperationException("图片缩放失败（尺寸过大或内存不足）。");

    /// <summary>从 (x,y) 起取 w×h。越界直接抛错，避免悄悄产出带黑边的成品。</summary>
    public static SKBitmap Crop(SKBitmap src, int x, int y, int width, int height)
    {
        width = Positive(width); height = Positive(height);
        if (x < 0 || y < 0 || x + width > src.Width || y + height > src.Height)
            throw new InvalidOperationException($"裁剪框 {width}×{height} @{x},{y} 超出图片 {src.Width}×{src.Height}。");
        var dst = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(src, -x, -y);
        return dst;
    }

    public static SKBitmap CropCenter(SKBitmap src, double ratio)
    {
        var (w, h) = CropForRatio(src.Width, src.Height, ratio);
        return Crop(src, (src.Width - w) / 2, (src.Height - h) / 2, w, h);
    }

    /// <summary>改比例但不裁像素：原图居中贴到目标比例画布上，空出来的部分铺底色。</summary>
    public static SKBitmap PadToRatio(SKBitmap src, double ratio, SKColor bg)
    {
        var (w, h) = PadForRatio(src.Width, src.Height, ratio);
        var dst = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(bg);
        canvas.DrawBitmap(src, (w - src.Width) / 2f, (h - src.Height) / 2f);
        return dst;
    }

    /// <summary>改尺寸三种方式：fit 适应（成品可能小于给定框）、fill 填满并裁掉多余、pad 留白补齐到精确尺寸。</summary>
    public static SKBitmap Resize(SKBitmap src, int? width, int? height, bool keepRatio, string mode, SKColor bg)
    {
        if (width is not > 0 && height is not > 0) throw new InvalidOperationException("请至少填写宽或高。");
        var box = FitSize(src.Width, src.Height, width, height, keepRatio: false);
        if (!keepRatio) return Scale(src, box.Width, box.Height);

        switch ((mode ?? "fit").Trim().ToLowerInvariant())
        {
            case "fill":
            {
                var cover = CoverSize(src.Width, src.Height, box.Width, box.Height);
                using var scaled = Scale(src, cover.Width, cover.Height);
                return Crop(scaled, (scaled.Width - box.Width) / 2, (scaled.Height - box.Height) / 2, box.Width, box.Height);
            }
            case "pad":
            {
                var inside = FitSize(src.Width, src.Height, box.Width, box.Height, keepRatio: true);
                using var scaled = Scale(src, inside.Width, inside.Height);
                var dst = new SKBitmap(box.Width, box.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var canvas = new SKCanvas(dst);
                canvas.Clear(bg);
                canvas.DrawBitmap(scaled, (box.Width - scaled.Width) / 2f, (box.Height - scaled.Height) / 2f);
                return dst;
            }
            default:
            {
                var target = FitSize(src.Width, src.Height, width, height, keepRatio: true);
                return Scale(src, target.Width, target.Height);
            }
        }
    }

    /// <summary>cw90 / ccw90 / 180 / hflip / vflip（与 file.video.rotate 共用一套取值）。</summary>
    public static SKBitmap RotateFlip(SKBitmap src, string mode)
    {
        mode = (mode ?? "").Trim().ToLowerInvariant();
        int degrees = mode switch { "cw90" => 90, "ccw90" => 270, "180" => 180, _ => 0 };
        bool flipH = mode is "hflip", flipV = mode is "vflip";
        if (degrees == 0 && !flipH && !flipV)
            throw new InvalidOperationException($"不支持的旋转方式「{mode}」（可选 cw90/ccw90/180/hflip/vflip）。");

        var (w, h) = RotatedSize(src.Width, src.Height, mode);
        var dst = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(w / 2f, h / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Scale(flipH ? -1 : 1, flipV ? -1 : 1);
        canvas.Translate(-src.Width / 2f, -src.Height / 2f);
        canvas.DrawBitmap(src, 0, 0);
        return dst;
    }

    /// <summary>
    /// 多图拼成一张。vertical 纵向长图（统一宽度后首尾相接），horizontal 横向长图（统一高度）。
    /// crossSide 指定统一后的宽/高；null 表示取所有图里最小的一边，保证一张都不放大。
    /// </summary>
    public static SKBitmap Stitch(IReadOnlyList<SKBitmap> srcs, string direction = "vertical", int gap = 0,
        int? crossSide = null, SKColor? bg = null)
    {
        if (srcs.Count == 0) throw new InvalidOperationException("没有可拼接的图片。");
        bool vertical = !(direction ?? "vertical").Trim().ToLowerInvariant().StartsWith("h");
        gap = Math.Max(0, gap);
        var background = bg ?? SKColors.White;

        var parts = new List<SKBitmap>(srcs.Count);
        try
        {
            foreach (var b in srcs)
            {
                var target = vertical
                    ? FitSize(b.Width, b.Height, crossSide ?? srcs.Min(x => x.Width), null, keepRatio: true)
                    : FitSize(b.Width, b.Height, null, crossSide ?? srcs.Min(x => x.Height), keepRatio: true);
                parts.Add(Scale(b, target.Width, target.Height));
            }

            int cross = vertical ? parts.Max(b => b.Width) : parts.Max(b => b.Height);
            int along = gap * (parts.Count - 1);
            foreach (var b in parts) along += vertical ? b.Height : b.Width;
            var (dstW, dstH) = vertical ? (cross, along) : (along, cross);

            var dst = new SKBitmap(dstW, dstH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(dst);
            canvas.Clear(background);
            int offset = 0;
            foreach (var b in parts)
            {
                if (vertical) canvas.DrawBitmap(b, (dstW - b.Width) / 2f, offset);
                else canvas.DrawBitmap(b, offset, (dstH - b.Height) / 2f);
                offset += (vertical ? b.Height : b.Width) + gap;
            }
            return dst;
        }
        finally
        {
            foreach (var b in parts) b.Dispose();
        }
    }

    // ============================ 压缩到指定体积 ============================

    /// <summary>
    /// 质量二分（默认 7 次）压到 targetBytes。Reached=false 时 Bytes 是「能做到的最小值」，
    /// 调用方必须把实际大小讲清楚，不能让用户以为达标了。
    /// </summary>
    public static (byte[] Bytes, int Quality, bool Reached) CompressToBytes(SKBitmap bmp, string ext, long targetBytes, int iterations = 7)
    {
        const int lowest = 5, highest = 95;
        targetBytes = Math.Max(1, targetBytes);
        byte[]? fits = null, smallest = EncodeBytes(bmp, ext, lowest);
        int fitsQ = 0, smallestQ = lowest;
        int lo = lowest, hi = highest;
        for (int i = 0; i < iterations && lo < hi; i++)
        {
            int mid = (lo + hi + 1) / 2;
            var candidate = EncodeBytes(bmp, ext, mid);
            if (candidate.LongLength <= targetBytes)
            {
                fits = candidate; fitsQ = mid; lo = mid;
            }
            else
            {
                hi = mid - 1;
                if (candidate.LongLength < smallest.LongLength) { smallest = candidate; smallestQ = mid; }
            }
        }
        if (fits is null) return (smallest, smallestQ, false);
        return (fits, fitsQ, true);
    }

    // ============================ 水印 ============================

    /// <summary>水印位置：tl/tr/center/bl/br（与菜单 Choice 一致）。</summary>
    public static SKBitmap Watermark(SKBitmap src, string text, string position = "br", int opacityPercent = 45,
        int? fontSize = null, SKTypeface? typeface = null, SKColor? color = null)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("请先输入水印文字。");
        var owned = typeface ?? CjkTypeface();
        var face = owned ?? SKTypeface.Default;
        try
        {
            float size = fontSize is > 0 ? fontSize.Value : Math.Max(16f, src.Width / 18f);
            var (textW, textH, ascent, descent) = Measure(face, size, text);
            float margin = Math.Max(8f, size / 2f);
            // 文字比图片还宽时缩到放得下，别裁掉一半
            float avail = src.Width - 2 * margin;
            if (textW > avail && textW > 0)
            {
                size = Math.Max(8f, size * avail / textW);
                (textW, textH, ascent, descent) = Measure(face, size, text);
            }

            var (x, baseline) = Place(position, src.Width, src.Height, textW, textH, ascent, margin);
            byte alpha = (byte)(Math.Clamp(opacityPercent, 5, 100) * 255 / 100);
            var ink = color ?? SKColors.White;

            var dst = src.Info.ColorType == SKColorType.Bgra8888 && src.Info.AlphaType == SKAlphaType.Premul
                ? src.Copy()
                : ToBgraPremul(src);
            using (var canvas = new SKCanvas(dst))
            using (var font = new SKFont(face, size))
            using (var shadow = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(alpha * 0.55)), IsAntialias = true })
            using (var paint = new SKPaint { Color = new SKColor(ink.Red, ink.Green, ink.Blue, alpha), IsAntialias = true })
            {
                float shadowOffset = Math.Max(1f, size / 24f);
                canvas.DrawText(text, x + shadowOffset, baseline + shadowOffset, font, shadow);
                canvas.DrawText(text, x, baseline, font, paint);
            }
            return dst;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    private static (float Width, float Height, float Ascent, float Descent) Measure(SKTypeface face, float size, string text)
    {
        using var font = new SKFont(face, size);
        var m = font.Metrics;
        float width = 0;
        using (var blob = SKTextBlob.Create(text, font, SKPoint.Empty))
            width = blob?.Bounds.Width ?? 0;
        if (width <= 0) width = text.Length * size; // 字体没覆盖这些字：按全宽估，至少别把水印摆错
        return (width, m.Descent - m.Ascent, m.Ascent, m.Descent);
    }

    private static (float X, float Baseline) Place(string position, int w, int h, float textW, float textH,
        float ascent, float margin)
    {
        var p = (position ?? "br").Trim().ToLowerInvariant();
        float x = p switch
        {
            "tl" or "bl" or "left" => margin,
            "tr" or "br" or "right" => w - margin - textW,
            _ => (w - textW) / 2f,
        };
        float top = p switch
        {
            "tl" or "tr" or "top" => margin,
            "bl" or "br" or "bottom" => h - margin - textH,
            _ => (h - textH) / 2f,
        };
        return (Math.Max(0, x), top - ascent);
    }

    /// <summary>
    /// 找一个真能画中文的字体：先按族名问系统，再直接读 Windows 字体文件。
    /// 返回 null 表示这台机器没有可用中文字体，调用方要说明水印可能是方块。
    /// </summary>
    public static SKTypeface? CjkTypeface()
    {
        foreach (var family in new[] { "Microsoft YaHei", "微软雅黑", "Microsoft JhengHei", "SimHei", "SimSun", "Noto Sans CJK SC" })
        {
            var face = TryFamily(family);
            if (face is not null) return face;
        }
        foreach (var file in new[] { @"C:\Windows\Fonts\msyh.ttc", @"C:\Windows\Fonts\msyh.ttf", @"C:\Windows\Fonts\simhei.ttf", @"C:\Windows\Fonts\simsun.ttc" })
        {
            if (!File.Exists(file)) continue;
            try
            {
                using var face = SKTypeface.FromFile(file);
                if (face is not null && CoversCjk(face)) return face;
            }
            catch (Exception) { }
        }
        return null;
    }

    private static SKTypeface? TryFamily(string family)
    {
        try
        {
            var face = SKTypeface.FromFamilyName(family);
            if (face is null) return null;
            if (CoversCjk(face)) return face;
            face.Dispose();
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>「中」有非 .notdef 字形才算真能画中文——拿到族名不代表覆盖 CJK。</summary>
    public static bool CoversCjk(SKTypeface face)
    {
        try { return face.GetGlyph('中') != 0; }
        catch (Exception) { return false; }
    }

    // ============================ 杂项 ============================

    /// <summary>十六进制色值（#RGB / #RRGGBB）；解析失败回落 givenDefault，不让用户因为少打个 # 就失败。</summary>
    public static SKColor ParseColor(string? hex, SKColor givenDefault)
    {
        if (string.IsNullOrWhiteSpace(hex)) return givenDefault;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            return givenDefault;
        return new SKColor((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
    }

    /// <summary>输入里有 GIF 就得说明「只处理首帧」，否则用户以为保住了动画。</summary>
    public static string? AnimatedNote(int gifCount) =>
        gifCount > 0 ? $"其中 {gifCount} 张是 GIF 动图，仅处理了首帧" : null;

    public static string SizeOf(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:F1}MB",
        >= 1024 => $"{bytes / 1024.0:F0}KB",
        _ => $"{bytes}B",
    };
}
