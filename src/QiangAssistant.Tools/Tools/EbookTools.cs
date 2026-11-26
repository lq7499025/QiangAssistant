using QiangAssistant.Core;
using QiangAssistant.Tools.Ebooks;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 电子书工具骨架：取文件、只放行 EPUB、把解析异常翻译成人话。
/// 全部进程内完成（zip + XHTML 抽文本），不碰 DRM，也不要求用户装任何东西。
/// </summary>
public abstract class EbookToolShell : QiangToolBase
{
    protected EbookToolShell(ToolServices s) : base(s) { }

    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    protected abstract ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress);

    public sealed override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath();
        if (file is null) return Task.FromResult(ToolResult.Fail("请拖入要处理的电子书。"));
        try
        {
            if (OutputPlanner.NormalizeExt(Path.GetExtension(file)) != "epub")
                return Task.FromResult(ToolResult.Fail(
                    $"小秘当前只能读取 EPUB；.{Path.GetExtension(file).TrimStart('.')} 需要 Calibre，本版本不接。"));
            return Task.FromResult(Run(file, r, progress));
        }
        catch (OperationCanceledException) { throw; } // 超时/中止由执行器统一报
        catch (InvalidOperationException ex) { return Task.FromResult(ToolResult.Fail(ex.Message)); }
        catch (Exception ex)
        {
            Services.Log.Error($"电子书处理失败 {file}", ex);
            return Task.FromResult(ToolResult.Fail($"电子书处理失败：{ex.Message}"));
        }
    }

    /// <summary>TXT 带 BOM：记事本/WPS/旧阅读器都能认出 UTF-8，不会把中文显示成乱码。</summary>
    protected static readonly System.Text.Encoding TxtEncoding = new System.Text.UTF8Encoding(true);
}

/// <summary>EPUB → TXT（整本一个文件，或一章一个文件）。</summary>
public sealed class EpubToTxtTool : EbookToolShell
{
    public EpubToTxtTool(ToolServices s) : base(s) { }
    public override string Id => "file.epub_to_txt";
    public override string Name => "epub 转 TXT";
    public override string Description => "按书的阅读顺序抽出正文，存成 UTF-8 的 TXT；可整本一个文件，也可一章一个文件。原文件不变。";
    public override int TimeoutSeconds => 300;

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress)
    {
        var book = EbookOps.Load(file);
        var dir = OutputPlanner.OutputDir(file);
        var outputs = new List<string>();

        if (!string.Equals(r.GetParam<string>("split", "single"), "chapters", StringComparison.OrdinalIgnoreCase))
        {
            var outPath = OutputPlanner.EnsureFile(file, "txt", out _);
            File.WriteAllText(outPath, EbookOps.PlainText(book), TxtEncoding);
            return ToolResult.Ok(
                $"已导出 1 个 TXT（{book.Chapters.Count} 章、约 {book.CharCount:N0} 字）。", new List<string> { outPath });
        }

        OutputPlanner.EnsureDir(dir);
        int total = book.Chapters.Count;
        foreach (var (chapter, index) in book.Chapters.Select((chapter, i) => (chapter, i + 1)))
        {
            var name = OutputPlanner.SafeStem($"{index:D3} {chapter.Title}".Trim());
            var path = FileNameGenerator.Unique(Path.Combine(dir, name + ".txt"));
            File.WriteAllText(path, EbookOps.ChapterText(chapter), TxtEncoding);
            outputs.Add(path);
            progress?.Report(new ToolProgress { Percent = (double)index / total, Message = $"已写出 {index}/{total} 章" });
        }
        return ToolResult.Ok($"已按章节导出 {outputs.Count} 个 TXT（约 {book.CharCount:N0} 字）。", outputs);
    }
}

/// <summary>
/// EPUB → PDF：正文由进程内解析（<see cref="EbookOps"/>），排版交给自带组件重排成文字版 PDF。
/// 走组件而不是自己画字，是为了拿到「可选中、可复制、按开本自动分页」的正常 PDF，
/// 并且内嵌的是开源中文字体；直接把系统字体塞进成品里既有版权风险、又会多出十几兆。
/// </summary>
public sealed class EpubToPdfTool : EbookToolShell
{
    public EpubToPdfTool(ToolServices s) : base(s) { }
    public override string Id => "file.epub_to_pdf";
    public override string Name => "epub 转 PDF";
    public override string Description => "按阅读顺序把 epub 正文重排成文字版 PDF：自动分页、文字可选中复制，不含书里的插图。";
    public override int TimeoutSeconds => 900;

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive())
            return ToolResult.Fail("epub 转 PDF 需要内置排版组件，它当前未启动——请重启强哥小秘后再试。");

        var book = EbookOps.Load(file);
        var outPath = OutputPlanner.EnsureFile(file, "pdf", out _);
        var htmlPath = Path.Combine(Path.GetTempPath(), $"qiang_ebook_{Guid.NewGuid():N}.xhtml");
        try
        {
            // 一本书几兆字，塞进 JSON 会被转义成两三倍大，所以落成临时文件让组件去读。
            File.WriteAllText(htmlPath, EbookOps.ToXhtml(book), new System.Text.UTF8Encoding(false));
            progress?.Report(new ToolProgress { Message = $"已抽出 {book.Chapters.Count} 章，正在排版…" });
            var resp = agent.Post("/doc/html_to_pdf", new()
            {
                ["html_path"] = htmlPath,
                ["out_path"] = outPath,
                ["page_size"] = r.GetParam<string>("pageSize", "a5"),
            }, timeoutSec: 600);
            if (resp is null) return ToolResult.Fail("内置排版组件调用失败，请重启强哥小秘后再试。");
            if (resp.TryGetValue("error", out var err) && err is not null)
                return ToolResult.Fail($"epub 转 PDF 失败：{err}");
            var output = resp.TryGetValue("output_path", out var op) ? op?.ToString() : null;
            if (output is null || !File.Exists(output))
                return ToolResult.Fail("内置排版组件未返回成品文件。");
            return ToolResult.Ok(
                $"已排出文字版 PDF：{book.Chapters.Count} 章、约 {book.CharCount:N0} 字（插图未带入，文字可选中）。",
                new List<string> { output });
        }
        finally
        {
            try { File.Delete(htmlPath); } catch { /* 临时文件删不掉不影响成品 */ }
        }
    }
}

/// <summary>读 EPUB 的书名、作者、章节数与字数。</summary>
public sealed class EbookInfoTool : EbookToolShell
{
    public EbookInfoTool(ToolServices s) : base(s) { }
    public override string Id => "file.ebook.info";
    public override string Name => "查看书籍信息";
    public override string Description => "读出 epub 的书名、作者、出版社、章节数与字数。";

    protected override ToolResult Run(string file, ToolRequest r, IProgress<ToolProgress>? progress)
    {
        var book = EbookOps.Load(file);
        var lines = new List<string>
        {
            $"书名：{book.Title ?? "（书里没写）"}",
            $"作者：{book.Creator ?? "（书里没写）"}"
        };
        if (book.Publisher is not null) lines.Add($"出版社：{book.Publisher}");
        if (book.Language is not null) lines.Add($"语言：{book.Language}");
        lines.Add($"章节：{book.Chapters.Count} 节");
        lines.Add($"正文：约 {book.CharCount:N0} 字");
        return ToolResult.Ok(string.Join("\n", lines));
    }
}
