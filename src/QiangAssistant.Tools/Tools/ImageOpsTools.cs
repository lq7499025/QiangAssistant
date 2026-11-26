using QiangAssistant.Core;
using QiangAssistant.Tools.Image;
using SkiaSharp;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 图片工具的公共骨架：挑出可处理的图片、逐张执行、把失败与「GIF 只有首帧」这类实话拼进同一段汇总。
/// </summary>
internal static class ImageBatch
{
    /// <param name="Format">已归一化的小写扩展名（jpg/png/webp/bmp/gif/tiff）。</param>
    /// <param name="OutFormat">成品扩展名：GIF 写不出去（只解到首帧），改成 PNG。</param>
    internal readonly record struct Item(string Path, string Format, string OutFormat);

    /// <summary>能写出去的格式；GIF 落到 PNG，免得用户点完只拿到一句「不支持写出 gif」。</summary>
    internal static string OutFormat(string format) => format == "gif" ? "png" : format;

    internal static List<string>? Targets(ToolRequest r)
    {
        var files = r.AllFilePaths().Where(ImageService.IsSupportedInput).ToList();
        return files.Count > 0 ? files : null;
    }

    internal static Task<ToolResult> Fail(string error) => Task.FromResult(ToolResult.Fail(error));

    internal static InvalidOperationException Undecodable() =>
        new("无法解码（文件可能损坏或格式不支持）");

    /// <summary>批量时点明「这个数值是首张的」，别让用户以为每张都这么大。</summary>
    internal static string First(List<string> values, int total) =>
        values.Count == 0 ? "" : values[0] + (total > 1 ? "（首张）" : "");

    internal static (List<string> Outputs, List<string> Notes, int Gifs) Run(
        IReadOnlyList<string> files, string verb, ILog log, IProgress<ToolProgress>? progress, CancellationToken ct,
        Func<Item, string> op)
    {
        var outputs = new List<string>();
        var notes = new List<string>();
        int gifs = 0;
        var inspector = new FileInspector();
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = files[i];
            progress?.Report(new ToolProgress
            {
                Percent = (i + 1) * 100.0 / files.Count,
                Message = $"{verb} {Path.GetFileName(path)}",
            });
            try
            {
                var format = OutputPlanner.NormalizeExt(inspector.Inspect(path).Format);
                if (format == "gif") gifs++;
                outputs.Add(op(new Item(path, format, OutFormat(format))));
            }
            catch (Exception ex)
            {
                log.Error($"{verb}失败 {path}", ex);
                notes.Add($"{Path.GetFileName(path)}：{ex.Message}");
            }
        }
        return (outputs, notes, gifs);
    }

    internal static ToolResult Result(string verb, (List<string> Outputs, List<string> Notes, int Gifs) run,
        int total, string? detail = null)
    {
        if (run.Outputs.Count == 0)
            return ToolResult.Fail(run.Notes.Count > 0
                ? string.Join("；", run.Notes)
                : $"{verb}失败，请确认文件是未损坏的图片。");

        var parts = new List<string>
        {
            run.Outputs.Count == total ? $"已{verb} {run.Outputs.Count} 张" : $"已{verb} {run.Outputs.Count}/{total} 张",
        };
        if (detail is not null) parts.Add(detail);
        var gifNote = ImageOps.AnimatedNote(run.Gifs);
        if (gifNote is not null) parts.Add(gifNote);
        parts.AddRange(run.Notes);
        return ToolResult.Ok(string.Join("；", parts) + "。", run.Outputs);
    }

    /// <summary>转 PDF 的三个排版参数，单图导出与多图合成共用。</summary>
    internal static (string PageSize, int Margin, string Orientation) PdfLayout(ToolRequest r) =>
        (r.GetParam("pageSize", "a4") ?? "a4", r.GetParam("marginPt", 24), r.GetParam("orientation", "auto") ?? "auto");
}

// ============================ 尺寸 / 比例 / 旋转 ============================

public sealed class ImageResizeTool : QiangToolBase
{
    public ImageResizeTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.resize";
    public override string Name => "修改图片尺寸";
    public override string Description => "按宽或高缩放 JPG/PNG/WebP/BMP/TIFF/GIF，可选等比适应、填满裁切、留白补齐；输出新文件";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null) return ImageBatch.Fail("没有可调整的图片（支持 JPG/PNG/WebP/BMP/TIFF/GIF）。");

        int width = r.GetParam("width", 0), height = r.GetParam("height", 0);
        if (width <= 0 && height <= 0) return ImageBatch.Fail("请先填写宽或高（至少一边）。");
        bool keepRatio = r.GetParam("keepRatio", true);
        var mode = r.GetParam("mode", "fit") ?? "fit";
        var bg = ImageOps.ParseColor(r.GetParam<string?>("bg"), SKColors.White);
        var dims = new List<string>();

        var run = ImageBatch.Run(files, "改尺寸", Services.Log, progress, ct, item =>
        {
            using var bmp = ImageOps.Decode(item.Path) ?? throw ImageBatch.Undecodable();
            using var result = ImageOps.Resize(bmp, width > 0 ? width : null, height > 0 ? height : null, keepRatio, mode, bg);
            if (dims.Count == 0) dims.Add($"{result.Width}×{result.Height}");
            var outPath = OutputPlanner.EnsureFile(item.Path, item.OutFormat, out _, "resized");
            ImageOps.Encode(result, outPath, 95);
            return outPath;
        });
        return Task.FromResult(ImageBatch.Result("改尺寸", run, files.Count,
            dims.Count > 0 ? "成品 " + ImageBatch.First(dims, files.Count) : null));
    }
}

public sealed class ImageCropTool : QiangToolBase
{
    public ImageCropTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.crop";
    public override string Name => "裁剪·改比例";
    public override string Description => "把图片改成 1:1、4:3、16:9、9:16 等比例：可居中裁掉多余部分，或保留全部画面改铺白边";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null) return ImageBatch.Fail("没有可裁剪的图片。");

        var ratioText = r.GetParam<string?>("ratio");
        if (string.IsNullOrWhiteSpace(ratioText))
            return ImageBatch.Fail("请先选择目标比例（例如 1:1、16:9）。");
        if (!ImageOps.TryRatio(ratioText, out double ratio))
            return ImageBatch.Fail($"「{ratioText}」不是能理解的比例，请写成 16:9 这样。");
        bool pad = string.Equals(r.GetParam("mode", "crop"), "pad", StringComparison.OrdinalIgnoreCase);
        var bg = ImageOps.ParseColor(r.GetParam<string?>("bg"), SKColors.White);
        var dims = new List<string>();
        var verb = pad ? "补齐比例" : "改比例";

        var run = ImageBatch.Run(files, verb, Services.Log, progress, ct, item =>
        {
            using var bmp = ImageOps.Decode(item.Path) ?? throw ImageBatch.Undecodable();
            using var result = pad ? ImageOps.PadToRatio(bmp, ratio, bg) : ImageOps.CropCenter(bmp, ratio);
            if (dims.Count == 0) dims.Add($"{result.Width}×{result.Height}");
            var outPath = OutputPlanner.EnsureFile(item.Path, item.OutFormat, out _, "ratio");
            ImageOps.Encode(result, outPath, 95);
            return outPath;
        });
        return Task.FromResult(ImageBatch.Result(verb, run, files.Count,
            $"目标比例 {ratioText}，成品 " + ImageBatch.First(dims, files.Count)));
    }
}

public sealed class ImageRotateTool : QiangToolBase
{
    public ImageRotateTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.rotate";
    public override string Name => "旋转·翻转图片";
    public override string Description => "把图片顺时针/逆时针转 90°、转 180°、水平镜像或垂直翻转";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null) return ImageBatch.Fail("没有可旋转的图片。");

        var mode = (r.GetParam("mode", "cw90") ?? "cw90").Trim().ToLowerInvariant();
        var verb = Verb(mode);
        var dims = new List<string>();

        var run = ImageBatch.Run(files, verb, Services.Log, progress, ct, item =>
        {
            using var bmp = ImageOps.Decode(item.Path) ?? throw ImageBatch.Undecodable();
            using var result = ImageOps.RotateFlip(bmp, mode);
            if (dims.Count == 0) dims.Add($"{result.Width}×{result.Height}");
            var outPath = OutputPlanner.EnsureFile(item.Path, item.OutFormat, out _, "rotated");
            ImageOps.Encode(result, outPath, 95);
            return outPath;
        });
        return Task.FromResult(ImageBatch.Result(verb, run, files.Count,
            dims.Count > 0 ? "成品 " + ImageBatch.First(dims, files.Count) : null));
    }

    internal static string Verb(string mode) => mode switch
    {
        "cw90" => "顺时针转90°",
        "ccw90" => "逆时针转90°",
        "180" => "转180°",
        "hflip" => "水平镜像",
        "vflip" => "垂直翻转",
        _ => "旋转",
    };
}

// ============================ 体积 / 水印 ============================

public sealed class ImageCompressTargetTool : QiangToolBase
{
    public ImageCompressTargetTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.compress.target";
    public override string Name => "压缩图片到指定体积";
    public override string Description => "按目标 KB 二分质量把图片压进指定大小（JPG 出 JPG，带透明的出保透明的 WebP）；达不到会说清实际大小";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null) return ImageBatch.Fail("没有可压缩的图片。");

        int kb = r.GetParam("targetKB", 0);
        if (kb <= 0) return ImageBatch.Fail("请先填写目标体积（KB）。");
        long target = (long)kb * 1024;

        long after = 0;
        int missed = 0, quality = 0;
        var run = ImageBatch.Run(files, "压缩", Services.Log, progress, ct, item =>
        {
            using var bmp = ImageOps.Decode(item.Path) ?? throw ImageBatch.Undecodable();
            // JPG 仍是 JPG；带透明的（PNG/WebP/GIF/BMP/TIFF）转 WebP，否则透明通道会被压坏
            var outExt = item.Format == "jpg" ? "jpg" : "webp";
            var (bytes, q, reached) = ImageOps.CompressToBytes(bmp, outExt, target);
            var outPath = OutputPlanner.EnsureFile(item.Path, outExt, out _, "target");
            File.WriteAllBytes(outPath, bytes);
            after += bytes.LongLength;
            if (!reached) missed++;
            quality = q;
            return outPath;
        });

        var detail = $"目标 {ImageOps.SizeOf(target)}，实际共 {ImageOps.SizeOf(after)}" + (missed > 0
            ? $"；{missed} 张已到最低质量仍然超出（请先改小尺寸再压）"
            : files.Count == 1 ? $"（质量 {quality}）" : "");
        return Task.FromResult(ImageBatch.Result("压缩", run, files.Count, detail));
    }
}

public sealed class ImageWatermarkTool : QiangToolBase
{
    public ImageWatermarkTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.watermark";
    public override string Name => "给图片加水印";
    public override string Description => "在图片角落或居中叠加文字水印（支持中文、位置、透明度、字号），输出新文件";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null) return ImageBatch.Fail("没有可加水印的图片。");

        var text = r.GetParam<string?>("text");
        if (string.IsNullOrWhiteSpace(text)) return ImageBatch.Fail("请先输入水印文字。");
        var position = r.GetParam("position", "br") ?? "br";
        int opacity = r.GetParam("opacity", 45);
        int fontSize = r.GetParam("fontSize", 0);
        // 默认白色适合照片；浅色底图要让用户填个深色，否则成品看着没变
        var color = ImageOps.ParseColor(r.GetParam<string?>("color"), SKColors.White);

        string? fontNote = null;
        using (var probe = ImageOps.CjkTypeface())
            if (probe is null && text.Any(ch => ch > 0x2E80))
                fontNote = "本机未找到可用中文字体，水印里的中文可能显示成方块";

        var run = ImageBatch.Run(files, "加水印", Services.Log, progress, ct, item =>
        {
            using var bmp = ImageOps.Decode(item.Path) ?? throw ImageBatch.Undecodable();
            // 不传 typeface：每张各自取用并释放，避免跨张复用同一个已被释放的字体对象
            using var result = ImageOps.Watermark(bmp, text, position, opacity, fontSize > 0 ? fontSize : null, color: color);
            var outPath = OutputPlanner.EnsureFile(item.Path, item.OutFormat, out _, "水印");
            ImageOps.Encode(result, outPath, 95);
            return outPath;
        });
        return Task.FromResult(ImageBatch.Result("加水印", run, files.Count, fontNote));
    }
}

// ============================ 导出 PDF / 拼图 ============================

public sealed class ImageToPdfTool : QiangToolBase
{
    public ImageToPdfTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.to_pdf";
    public override string Name => "图片转 PDF";
    public override string Description => "每张图片导出为一个 PDF（A4/信纸/贴合尺寸，JPG 原样嵌入不二次压缩）";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null) return ImageBatch.Fail("没有可导出的图片。");
        var (pageSize, margin, orientation) = ImageBatch.PdfLayout(r);

        var run = ImageBatch.Run(files, "转 PDF", Services.Log, progress, ct, item =>
        {
            var outPath = OutputPlanner.EnsureFile(item.Path, "pdf", out _);
            return ImagePdfService.ToPdf([item.Path], outPath, pageSize, margin, orientation);
        });
        return Task.FromResult(ImageBatch.Result("转 PDF", run, files.Count, $"版式 {pageSize.ToUpperInvariant()}"));
    }
}

public sealed class ImageMergePdfTool : QiangToolBase
{
    public ImageMergePdfTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.merge_pdf";
    public override string Name => "多图合成一个 PDF";
    public override string Description => "按传入顺序把多张图片合成一个 PDF，一张一页";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 1;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null || files.Count < 2)
            return ImageBatch.Fail("合成 PDF 至少需要两张图片（一次拖多张）。");
        var (pageSize, margin, orientation) = ImageBatch.PdfLayout(r);
        ct.ThrowIfCancellationRequested();

        var outPath = OutputPlanner.EnsureBatchFile(files, "pdf", out _);
        progress?.Report(new ToolProgress { Percent = 50, Message = $"正在写入 {files.Count} 页" });
        try
        {
            ImagePdfService.ToPdf(files, outPath, pageSize, margin, orientation);
        }
        catch (Exception ex)
        {
            Services.Log.Error($"多图合成 PDF 失败: {string.Join(", ", files.Take(3))}", ex);
            return Task.FromResult(ToolResult.Fail($"合成 PDF 失败：{ex.Message}"));
        }
        return Task.FromResult(ToolResult.Ok($"已把 {files.Count} 张图片合成一个 PDF（{pageSize} 版式，一张一页）。", [outPath]));
    }
}

public sealed class ImageStitchTool : QiangToolBase
{
    public ImageStitchTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.stitch";
    public override string Name => "多图合成一张长图";
    public override string Description => "按传入顺序把多张图片纵向（或横向）拼成一张，可指定统一宽度与间隔";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 1;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null || files.Count < 2)
            return ImageBatch.Fail("拼长图至少需要两张图片（一次拖多张）。");

        var direction = r.GetParam("direction", "vertical") ?? "vertical";
        int gap = Math.Max(0, r.GetParam("gap", 0));
        int cross = r.GetParam("width", 0);
        var bg = ImageOps.ParseColor(r.GetParam<string?>("bg"), SKColors.White);

        var inspector = new FileInspector();
        var parts = new List<SKBitmap>(files.Count);
        try
        {
            int gifs = 0;
            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new ToolProgress
                {
                    Percent = (i + 1) * 60.0 / files.Count,
                    Message = $"读取 {Path.GetFileName(files[i])}",
                });
                parts.Add(ImageOps.Decode(files[i]) ?? throw ImageBatch.Undecodable());
                if (inspector.Inspect(files[i]).Format == "gif") gifs++;
            }
            using var stitched = ImageOps.Stitch(parts, direction, gap, cross > 0 ? cross : null, bg);
            var ext = ImageBatch.OutFormat(OutputPlanner.NormalizeExt(inspector.Inspect(files[0]).Format));
            var outPath = OutputPlanner.EnsureFile(files[0], ext, out _, "长图");
            ImageOps.Encode(stitched, outPath, 95);
            var note = ImageOps.AnimatedNote(gifs);
            return Task.FromResult(ToolResult.Ok(
                $"已把 {parts.Count} 张拼成一张 {stitched.Width}×{stitched.Height}" +
                (note is null ? "。" : $"；{note}。"),
                [outPath]));
        }
        catch (Exception ex)
        {
            Services.Log.Error($"拼接长图失败: {string.Join(", ", files.Take(3))}", ex);
            return Task.FromResult(ToolResult.Fail($"拼接失败：{ex.Message}"));
        }
        finally
        {
            foreach (var bmp in parts) bmp.Dispose();
        }
    }
}

// ============================ 统一转格式 ============================

public sealed class ImageConvertAnyTool : QiangToolBase
{
    public ImageConvertAnyTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.convert";
    public override string Name => "图片转指定格式";
    public override string Description => "把图片转成 JPG/PNG/WebP/BMP/TIFF 中的任意一种";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = ImageBatch.Targets(r);
        if (files is null) return ImageBatch.Fail("没有可转换的图片。");

        var format = (r.GetParam("format", "png") ?? "png").Trim().TrimStart('.').ToLowerInvariant();
        if (format is not ("jpg" or "jpeg" or "png" or "webp" or "bmp" or "tiff"))
            return ImageBatch.Fail($"暂不支持转成 {format}（可选 JPG/PNG/WebP/BMP/TIFF）。");
        int quality = Math.Clamp(r.GetParam("quality", 95), 1, 100);
        var verb = "转 " + OutputPlanner.NormalizeExt(format).ToUpperInvariant();

        var run = ImageBatch.Run(files, verb, Services.Log, progress, ct,
            item => ImageService.Convert(item.Path, format, quality));
        var note = format is "jpg" or "jpeg" ? "JPG 没有透明通道，透明区域已填白" : null;
        return Task.FromResult(ImageBatch.Result(verb, run, files.Count, note));
    }
}
