using System.Diagnostics;
using System.IO;
using QiangAssistant.Core;
using PDFtoImage;
using SkiaSharp;

namespace QiangAssistant.Tools.Pdf;

/// <summary>
/// PDF 渲染/长图/拆分（PDFtoImage + PDFium，Apache-2.0；拆分用 PdfSharp，MIT）。
/// 长图分块输出，避免长文档一次性占用巨大内存。
/// </summary>
public sealed class PdfService
{
    private readonly AppSettings _settings;
    private readonly ILog _log;

    public PdfService(AppSettings settings, ILog log) { _settings = settings; _log = log; }

    public int GetPageCount(string pdfPath)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        return Conversion.GetPageCount(bytes);
    }

    /// <summary>PDF → 纵向长图（按宽度统一后逐页拼接）。超过 maxHeightPx 自动分块输出多张 PNG。</summary>
    public List<string> ToLongImage(string pdfPath, int widthPx = 900, int maxHeightPx = 15600, IProgress<ToolProgress>? progress = null, CancellationToken ct = default)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        var pageCount = Conversion.GetPageCount(bytes);
        if (pageCount <= 0) throw new InvalidOperationException("PDF 页数为 0 或文件损坏。");

        var outputs = new List<string>();
        var stem = Path.GetFileNameWithoutExtension(pdfPath);
        var dir = OutputPlanner.EnsureDir(OutputPlanner.OutputDir(pdfPath));

        int chunkIndex = 0;
        SKBitmap? canvas = null;
        SKCanvas? drawing = null;
        int currentY = 0;

        try
        {
            for (int page = 0; page < pageCount; page++)
            {
                ct.ThrowIfCancellationRequested();
                using var pageBmp = Conversion.ToImage(bytes, page, null, new RenderOptions(Width: widthPx, WithAspectRatio: true));
                int targetH = (int)Math.Round((double)pageBmp.Height * widthPx / pageBmp.Width);
                targetH = Math.Max(1, Math.Min(targetH, pageBmp.Height));

                if (canvas is null)
                {
                    chunkIndex++;
                    canvas = new SKBitmap(widthPx, Math.Min(maxHeightPx, targetH * 2));
                    drawing = new SKCanvas(canvas);
                    currentY = 0;
                    canvas.Erase(SKColors.White);
                }

                if (currentY + targetH > canvas.Height)
                {
                    FlushChunk(canvas, drawing, Path.Combine(dir, $"{stem}_长图_{chunkIndex:00}.png"), currentY, outputs);
                    canvas = null; drawing = null;
                    chunkIndex++;
                    canvas = new SKBitmap(widthPx, targetH);
                    drawing = new SKCanvas(canvas);
                    canvas.Erase(SKColors.White);
                    currentY = 0;
                }

                var dest = new SKRect(0, currentY, widthPx, currentY + targetH);
                drawing!.DrawBitmap(pageBmp, dest);
                currentY += targetH;
                progress?.Report(new ToolProgress { Percent = (page + 1) * 100.0 / pageCount, Message = $"已渲染 {page + 1}/{pageCount} 页" });
            }

            if (canvas is not null && currentY > 0)
                FlushChunk(canvas, drawing, Path.Combine(dir, $"{stem}_长图_{chunkIndex:00}.png"), currentY, outputs);
            else if (canvas is not null)
                FlushChunk(canvas, drawing, Path.Combine(dir, $"{stem}_长图_{chunkIndex:00}.png"), canvas.Height, outputs);
        }
        finally
        {
            drawing?.Dispose();
            canvas?.Dispose();
        }

        _log.Info($"PDF→长图: {pdfPath} → {outputs.Count} 张");
        return outputs;
    }

    private void FlushChunk(SKBitmap canvas, SKCanvas? drawing, string path, int usedHeight, List<string> outputs)
    {
        drawing?.Flush();
        path = FileNameGenerator.Unique(path);
        SKBitmap cropped;
        if (usedHeight < canvas.Height)
        {
            cropped = new SKBitmap(canvas.Width, usedHeight);
            using var c2 = new SKCanvas(cropped);
            c2.DrawBitmap(canvas, 0, 0);
        }
        else
        {
            cropped = canvas.Copy();
        }
        try
        {
            using var img = SKImage.FromBitmap(cropped);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(path);
            data.SaveTo(fs);
            outputs.Add(path);
        }
        finally { cropped.Dispose(); }
    }

    /// <summary>拆分 PDF：每页一个文件（xxx_p01.pdf…）。返回输出文件列表。</summary>
    public List<string> Split(string pdfPath, IProgress<ToolProgress>? progress = null)
    {
        var dir = OutputPlanner.EnsureDir(OutputPlanner.OutputDir(pdfPath));
        var outputs = new List<string>();
        using var source = global::PdfSharp.Pdf.IO.PdfReader.Open(pdfPath, global::PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        for (int i = 0; i < source.PageCount; i++)
        {
            var doc = new global::PdfSharp.Pdf.PdfDocument();
            doc.AddPage(source.Pages[i]);
            var outPath = FileNameGenerator.Unique(OutputPlanner.PlanFile(pdfPath, dir, "pdf", $"p{i + 1:00}"));
            doc.Save(outPath);
            doc.Dispose();
            outputs.Add(outPath);
            progress?.Report(new ToolProgress { Percent = (i + 1) * 100.0 / source.PageCount, Message = $"已拆出 {i + 1}/{source.PageCount} 页" });
        }
        return outputs;
    }

    /// <summary>
    /// 压缩 PDF：需要 Ghostscript（gswin64c）。未检测到时抛出明确错误。
    /// 给了 targetMB 就沿 /ebook（150dpi）→ /screen（72dpi）逐档往下退，到达标或退到最低档为止；
    /// 压到最低档还不达标时成品照给（它确实变小了），由调用方按实测体积如实回话。
    /// 没给目标就只跑常用档——没人愿意白拿一张 72dpi 的糊版。
    /// </summary>
    public string Compress(string pdfPath, IProgress<ToolProgress>? progress = null, CancellationToken ct = default,
        int timeoutSeconds = 600, double? targetMB = null)
    {
        var gs = DetectGhostscript()
            ?? throw new InvalidOperationException("压缩 PDF 需要本机安装 Ghostscript，未检测到 gswin64c.exe。请安装 Ghostscript 或在设置中配置路径。");
        var outPath = OutputPlanner.EnsureFile(pdfPath, "pdf", out _, "compressed");
        var before = new FileInfo(pdfPath).Length;
        var targetBytes = targetMB is { } mb ? (long)(mb * 1048576) : 0L;
        // 每一档先写临时文件：gs 跑坏的那一档会把输出文件一起写坏，不能把上一档的成品搭进去。
        var tmp = Path.Combine(Path.GetTempPath(), "QiangAssistant", $"pdfc_{Guid.NewGuid():N}.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        string? fail = null;
        bool hasProduct = false;
        try
        {
            foreach (var level in targetMB is null ? new[] { "/ebook" } : new[] { "/ebook", "/screen" })
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new ToolProgress { Message = level == "/ebook" ? "Ghostscript 压缩（常用档）…" : "还不够小，换最小档再压…" });
                try { File.Delete(tmp); } catch { /* 上一档的残留，下面覆盖写 */ }
                var err = RunGhostscript(gs, level, pdfPath, tmp, timeoutSeconds, ct);
                if (err is not null) { fail = err; continue; }
                var after = new FileInfo(tmp).Length;
                // 文字型 PDF 里图片本来就已经高度压缩，gs 重排对象流反而变大（实测 4.3MB 的报告压成 6.1MB）：
                // 这种情况不能拿一个更大的文件冒充「压缩完成」。
                if (after >= before)
                {
                    fail = $"这个 PDF 压不动了（{Mb(before)} → {Mb(after)}）：里面的图片本来就已经高度压缩，再处理只会因为重排对象而变大。文字型 PDF 属于正常情况。";
                    continue;
                }
                File.Move(tmp, outPath, true);
                hasProduct = true;
                if (targetBytes == 0L || after <= targetBytes) return outPath;
            }
            if (hasProduct) return outPath;
            throw new InvalidOperationException(fail ?? "Ghostscript 压缩失败，文件可能加密或损坏。");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 临时文件删不掉不影响成品 */ }
        }
    }

    /// <summary>跑一次 Ghostscript。成功返回 null，失败返回一句能给人看的原因。</summary>
    private static string? RunGhostscript(string gs, string level, string pdfPath, string outPath, int timeoutSeconds, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = gs,
            Arguments = $"-sDEVICE=pdfwrite -dCompatibilityLevel=1.5 -dPDFSETTINGS={level} -dNOPAUSE -dQUIET -dBATCH -sOutputFile=\"{outPath}\" \"{pdfPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        p.ExitOrKill(ct, timeoutSeconds, "Ghostscript 压缩");
        if (p.ExitCode != 0 || !File.Exists(outPath))
            return $"Ghostscript 压缩失败（退出码 {p.ExitCode}），文件可能加密或损坏。";
        return null;
    }

    // 小 PDF 一律按 MB 报会变成「0MB → 0MB」，看不出到底压动了没有。
    private static string Mb(long bytes) => bytes < 1048576 ? $"{bytes / 1024.0:0.#}KB" : $"{bytes / 1048576.0:0.##}MB";

    public string? DetectGhostscript()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_settings.GhostscriptPath)) candidates.Add(_settings.GhostscriptPath);
        var bundled = BundledTools.Find("gs", "bin", "gswin64c.exe");
        if (bundled is not null) candidates.Add(bundled);
        candidates.AddRange(new[]
        {
            @"C:\Program Files\gs\gs*\bin\gswin64c.exe",
            @"C:\Program Files (x86)\gs\gs*\bin\gswin64c.exe",
        });
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        candidates.AddRange(pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d.Trim(), "gswin64c.exe")));
        foreach (var c in candidates)
        {
            if (c.Contains('*'))
            {
                var found = Glob(c);
                if (found is not null) return found;
            }
            else if (File.Exists(c)) return c;
        }
        return null;
    }

    private static string? Glob(string pattern)
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(pattern))!;
        var gsDir = Path.GetDirectoryName(pattern)!;
        try
        {
            var version = Path.GetFileName(Path.GetDirectoryName(pattern)!);
            var sep = Path.DirectorySeparatorChar;
            var root = dir;
            if (!Directory.Exists(root)) return null;
            foreach (var d in Directory.GetDirectories(root, "gs*"))
            {
                var candidate = Path.Combine(d, "bin", "gswin64c.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch { }
        return null;
    }
}
