using QiangAssistant.Core;
using QiangAssistant.Tools.Image;
using QiangAssistant.Tools.Office;
using QiangAssistant.Tools.Pdf;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// PDF 工具箱的公共骨架：取目标文件、把引擎异常翻译成人话、统一 Low 风险。
/// 这些都是进程内操作（PdfSharp/PDFtoImage），但整本渲染以分钟计，所以沿用外部引擎的长超时。
/// </summary>
public abstract class PdfToolShell : ExternalEngineTool
{
    protected PdfToolShell(ToolServices s) : base(s) { }

    /// <summary>话术动词，如「提取页面」；也用于失败信息。</summary>
    protected abstract string Verb { get; }

    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    /// <summary>真正的工作。抛 InvalidOperationException 即视为「给用户看的原因」。</summary>
    protected abstract ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct);

    public sealed override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath();
        if (file is null) return Task.FromResult(ToolResult.Fail($"请拖入要{Verb}的 PDF。"));
        try
        {
            return Task.FromResult(Run(file, r, progress, ct));
        }
        catch (OperationCanceledException) { throw; } // 超时/中止由执行器统一报，别混成「失败」
        catch (InvalidOperationException ex) { return Task.FromResult(ToolResult.Fail(ex.Message)); }
        catch (Exception ex)
        {
            Services.Log.Error($"{Verb}失败 {file}", ex);
            return Task.FromResult(ToolResult.Fail($"{Verb}失败：{ex.Message}"));
        }
    }

    /// <summary>转图类工具的公共出口（PPT 先过一遍办公转换器，再走同一条渲染路径）。</summary>
    protected static ToolResult Export(string file, string format, int dpi, List<int> pages,
        IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var outputs = PdfOps.ToImages(file, pages, format, dpi, progress, ct);
        return ToolResult.Ok($"已把 {outputs.Count} 页导出为 {format.ToUpperInvariant()}（{dpi}dpi）。", outputs);
    }

    /// <summary>页码写法：留空 = 整本（对「转为图片」有意义）。</summary>
    protected static List<int> PagesOf(ToolRequest r, int pageCount) =>
        PdfOps.ResolvePages((r.GetParam<string>("pages", "") ?? "").Trim(), pageCount);

    /// <summary>页码写法是这几条的必填参数：留空「全部」对提取/删除没有意义，直接要用户填。</summary>
    protected static string? PagesSpec(ToolRequest r)
    {
        var spec = (r.GetParam<string>("pages", "") ?? "").Trim();
        return spec.Length == 0 ? null : spec;
    }

    /// <summary>format 参数：png/jpg/webp，写法不对回落 png（菜单里是 Choice，手打错的概率极低）。</summary>
    protected static string FormatOf(ToolRequest r)
    {
        var format = OutputPlanner.NormalizeExt(r.GetParam<string>("format", "png") ?? "png");
        return format is "jpg" or "png" or "webp" ? format : "png";
    }
}

/// <summary>PDF → 逐页图片。</summary>
public sealed class PdfToImagesTool : PdfToolShell
{
    public PdfToImagesTool(ToolServices s) : base(s) { }
    public override string Id => "file.pdf_to_images";
    public override string Name => "PDF 转为图片";
    public override string Description => "按页渲染成 PNG/JPG/WebP，可只导其中几页。输出新文件，不改动原 PDF。";
    protected override string Verb => "转图片";

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var format = FormatOf(r);
        int dpi = Math.Clamp(r.GetParam("dpi", 150), 72, 600);
        return Export(file, format, dpi, PagesOf(r, PdfOps.PageCount(file)), progress, ct);
    }
}

/// <summary>PDF 逐页拆分（每个文件都从原 PDF 复制页面，不改动原件）。</summary>
public sealed class PdfSplitTool : PdfToolShell
{
    private readonly PdfService _pdf;
    public PdfSplitTool(ToolServices s, PdfService pdf) : base(s) { _pdf = pdf; }
    public override string Id => "file.pdf_split";
    public override string Name => "PDF 按页拆分";
    public override string Description => "每一页存成一个单独的 PDF（p01、p02…）。";
    protected override string Verb => "拆分";

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var outputs = _pdf.Split(file, progress);
        return ToolResult.Ok($"已按页拆成 {outputs.Count} 个 PDF。", outputs);
    }
}

/// <summary>多个 PDF 按拖入顺序合并成一本。</summary>
public sealed class PdfMergeTool : PdfToolShell
{
    public PdfMergeTool(ToolServices s) : base(s) { }
    public override string Id => "file.pdf_merge";
    public override string Name => "合并 PDF";
    public override string Description => "把拖入的多本 PDF 按顺序拼成一个文件。原文件不变。";
    protected override string Verb => "合并";
    public override bool CanExecute(ToolRequest r) => Pdfs(r).Count > 1;

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = Pdfs(r);
        if (files.Count < 2) return ToolResult.Fail("合并至少需要两个 PDF（一次拖多本）。");
        var outPath = OutputPlanner.EnsureBatchFile(files, "pdf", out _);
        PdfOps.Merge(files, outPath, progress, ct);
        var pages = PdfOps.PageCount(outPath);
        return ToolResult.Ok($"已把 {files.Count} 本 PDF 合并成一个（共 {pages} 页）。", [outPath]);
    }

    private static List<string> Pdfs(ToolRequest r) =>
        r.AllFilePaths().Where(p => OutputPlanner.NormalizeExt(Path.GetExtension(p)) == "pdf").ToList();
}

/// <summary>提取指定页 → 新 PDF。</summary>
public sealed class PdfExtractPagesTool : PdfToolShell
{
    public PdfExtractPagesTool(ToolServices s) : base(s) { }
    public override string Id => "file.pdf_extract_pages";
    public override string Name => "提取指定页";
    public override string Description => "只保留你写的页（如 1-3,5），存成一个新 PDF。";
    protected override string Verb => "提取页面";

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var spec = PagesSpec(r);
        if (spec is null) return ToolResult.Fail("请先填写要提取的页码，例如 1-3 或 2,5。");
        var pages = PdfOps.ResolvePages(spec, PdfOps.PageCount(file));
        var outPath = OutputPlanner.EnsureFile(file, "pdf", out _, "p" + PageTag(pages));
        PdfOps.PickPages(file, outPath, pages);
        return ToolResult.Ok($"已提取 {pages.Count} 页，存为新 PDF。", [outPath]);
    }

    /// <summary>文件名里的页码段：连续段压成 1-3，段间用 _ 分隔；超过 8 段就只写数量，免得文件名没法看。</summary>
    private static string PageTag(List<int> pages)
    {
        if (pages.Count > 8) return $"{pages.Count}页";
        var parts = new List<string>();
        int start = pages[0], prev = pages[0];
        foreach (var p in pages.Skip(1))
        {
            if (p != prev + 1)
            {
                parts.Add(start == prev ? $"{prev}" : $"{start}-{prev}");
                start = p;
            }
            prev = p;
        }
        parts.Add(start == prev ? $"{prev}" : $"{start}-{prev}");
        return string.Join('_', parts);
    }
}

/// <summary>删除指定页 → 剩余页存成新 PDF。</summary>
public sealed class PdfRemovePagesTool : PdfToolShell
{
    public PdfRemovePagesTool(ToolServices s) : base(s) { }
    public override string Id => "file.pdf_remove_pages";
    public override string Name => "删除指定页";
    public override string Description => "去掉你写的页（如 2,4-6），其余存成一个新 PDF。原文件不变。";
    protected override string Verb => "删除页面";

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var spec = PagesSpec(r);
        if (spec is null) return ToolResult.Fail("请先填写要删除的页码，例如 2 或 4-6。");
        var total = PdfOps.PageCount(file);
        var drop = PdfOps.ResolvePages(spec, total).ToHashSet();
        if (drop.Count == total)
            return ToolResult.Fail($"这份 PDF 一共 {total} 页，全删掉就没有文件了。请少写几页。");
        var keep = Enumerable.Range(1, total).Where(p => !drop.Contains(p)).ToList();
        var outPath = OutputPlanner.EnsureFile(file, "pdf", out _, "已删页");
        PdfOps.PickPages(file, outPath, keep);
        return ToolResult.Ok($"已删除 {drop.Count} 页，剩余 {keep.Count} 页存为新 PDF。", [outPath]);
    }
}

/// <summary>PDF 加水印（中文可用水印：Skia 预渲染透明 PNG 再逐页叠加）。</summary>
public sealed class PdfWatermarkTool : PdfToolShell
{
    public PdfWatermarkTool(ToolServices s) : base(s) { }
    public override string Id => "file.pdf_watermark";
    public override string Name => "PDF 加水印";
    public override string Description => "给每页叠一层文字水印，支持中文、倾斜角度与透明度。输出新文件。";
    protected override string Verb => "加水印";

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var text = (r.GetParam<string>("text", "") ?? "").Trim();
        if (text.Length == 0) return ToolResult.Fail("请先填写水印文字。");
        var outPath = OutputPlanner.EnsureFile(file, "pdf", out _, "水印");
        var pages = PdfOps.PageCount(file);
        PdfOps.Watermark(file, outPath, text,
            r.GetParam("position", "center") ?? "center",
            r.GetParam("angle", 30),
            r.GetParam("opacity", 20),
            r.GetParam("fontSizePt", 0),
            r.GetParam<string>("color", ""),
            progress, ct);
        return ToolResult.Ok($"已给 {pages} 页加上水印「{(text.Length > 20 ? text[..20] + "…" : text)}」。", [outPath]);
    }
}

/// <summary>PDF 加页码。</summary>
public sealed class PdfPageNumbersTool : PdfToolShell
{
    public PdfPageNumbersTool(ToolServices s) : base(s) { }
    public override string Id => "file.pdf_page_numbers";
    public override string Name => "PDF 加页码";
    public override string Description => "在每页页边写上页码（支持「第 N 页 / 共 M 页」这类样式）。输出新文件。";
    protected override string Verb => "加页码";

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var outPath = OutputPlanner.EnsureFile(file, "pdf", out _, "页码");
        var pages = PdfOps.PageCount(file);
        PdfOps.PageNumbers(file, outPath,
            r.GetParam("format", "{n}") ?? "{n}",
            r.GetParam("start", 1),
            r.GetParam("position", "bc") ?? "bc",
            r.GetParam("fontSizePt", 0),
            r.GetParam("marginPt", 24),
            r.GetParam<string>("color", ""),
            progress, ct);
        return ToolResult.Ok($"已给 {pages} 页加上页码。", [outPath]);
    }
}

/// <summary>
/// 幻灯片每页存成图片：先转 PDF，再复用 PDF→图片（不写第二套渲染逻辑）。
/// 中间的 PDF 只是过路产物，用完就删，不留在 _小秘 里碍事。
/// </summary>
public sealed class PptToImagesTool : ExternalEngineTool
{
    private readonly OfficeService _office;
    public PptToImagesTool(ToolServices s, OfficeService office) : base(s) { _office = office; }
    public override string Id => "file.ppt_to_images";
    public override string Name => "幻灯片每页存为图片";
    public override string Description => "PPT/OpenDocument 演示先转 PDF，再逐页导出图片。输出新文件，不改动原文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath();
        if (file is null) return Task.FromResult(ToolResult.Fail("请拖入要导出图片的演示文稿。"));
        string? tempPdf = null;
        try
        {
            progress?.Report(new ToolProgress { Percent = 10, Message = "第 1 步：转换为 PDF…" });
            tempPdf = _office.ConvertToPdf(file, ct);
            progress?.Report(new ToolProgress { Percent = 40, Message = "第 2 步：逐页导出图片…" });
            var format = (r.GetParam<string>("format", "png") ?? "png").Trim().ToLowerInvariant();
            if (format is not ("png" or "jpg" or "webp")) format = "png";
            int dpi = Math.Clamp(r.GetParam("dpi", 150), 72, 600);
            var all = Enumerable.Range(1, PdfOps.PageCount(tempPdf)).ToList();
            var outputs = PdfOps.ToImages(tempPdf, all, format, dpi, progress, ct);
            return Task.FromResult(ToolResult.Ok($"已导出 {outputs.Count} 页为 {format.ToUpperInvariant()}（{dpi}dpi）。", outputs));
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidOperationException ex) { return Task.FromResult(ToolResult.Fail(ex.Message)); }
        catch (Exception ex)
        {
            Services.Log.Error($"幻灯片转图片失败 {file}", ex);
            return Task.FromResult(ToolResult.Fail($"幻灯片转图片失败：{ex.Message}"));
        }
        finally
        {
            if (tempPdf is not null) try { File.Delete(tempPdf); } catch { }
        }
    }
}
