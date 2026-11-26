using System.IO;
using System.Runtime.InteropServices;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>COM 服务忙（RPC_E_SERVERCALL_RETRYLATER / CALL_REJECTED）时的重试包装——真实冒烟中 SaveAs2 偶发被拒。</summary>
public static class ComRetry
{
    public static void Run(Action action, int attempts = 4, int delayMs = 700)
    {
        for (int i = 1; ; i++)
        {
            try { action(); return; }
            catch (Exception ex) when (i < attempts && IsBusy(ex))
            {
                Thread.Sleep(delayMs);
            }
        }
    }

    public static T Run<T>(Func<T> func, int attempts = 4, int delayMs = 700)
    {
        for (int i = 1; ; i++)
        {
            try { return func(); }
            catch (Exception ex) when (i < attempts && IsBusy(ex))
            {
                Thread.Sleep(delayMs);
            }
        }
    }

    private static bool IsBusy(Exception ex) =>
        ex is System.Runtime.InteropServices.COMException ce
        && (ce.HResult == unchecked((int)0x8001010A) || ce.HResult == unchecked((int)0x80010001));
}

/// <summary>
/// WPS/Word 文档 COM 会话：wps.new_word 创建的 Word/WPS 进程实例缓存在进程内，
/// 供 wps.insert_text / wps.save_document / wps.export_pdf 继续操作（同一文档不重开）。
/// COM 对象在 Quit 时统一释放；不执行任何宏；不把文档内容写入日志。
/// </summary>
public static class WordComSession
{
    private static dynamic? _app;
    private static readonly object Lock = new();
    public static string Provider { get; private set; } = "";

    /// <summary>取或创建 Word COM（Microsoft Word 优先，回退 WPS 文字 KWPS.Application）。失败返回 null 并记录原因。</summary>
    public static dynamic? GetOrCreate(ILog log, out string? error)
    {
        lock (Lock)
        {
            error = null;
            if (_app is not null)
            {
                try
                {
                    _ = _app!.Version;
                    return _app;
                }
                catch
                {
                    _app = null; // 上一个实例已死（用户关掉了）
                }
            }
            foreach (var (progId, provider) in new[] { ("Word.Application", "Microsoft Word"), ("KWPS.Application", "WPS 文字") })
            {
                var type = Type.GetTypeFromProgID(progId);
                if (type is null) continue;
                try
                {
                    _app = Activator.CreateInstance(type);
                    _app!.Visible = true;
                    _app.DisplayAlerts = 0;
                    Provider = provider;
                    log.Info($"文档 COM 就绪：{provider}（{progId}）");
                    return _app;
                }
                catch (Exception ex)
                {
                    log.Warn($"{provider} COM 启动失败: {ex.Message}");
                    _app = null;
                }
            }
            error = "未检测到 Microsoft Word 或 WPS 文字的 COM 接口，无法执行文档操作。";
            return null;
        }
    }

    /// <summary>活动文档标题（无文档返回空）。</summary>
    public static string ActiveDocumentName(ILog log)
    {
        lock (Lock)
        {
            try
            {
                if (_app is null) return "";
                dynamic doc = _app.ActiveDocument;
                return (string)doc.Name;
            }
            catch { return ""; }
        }
    }

    /// <summary>统一保存：SaveAs2 优先（Word 2010+），WPS 不支持或调度失败时回退 SaveAs；FileFormat 16 = docx。</summary>
    public static void SaveDocument(dynamic doc, string fullPath)
    {
        ComRetry.Run(() => doc.SaveAs2(fullPath, 16));
        if (!File.Exists(fullPath))
        {
            // SaveAs2 可能不存在（WPS 个别版本）→ 回退 SaveAs
            ComRetry.Run(() => doc.SaveAs(fullPath, 16));
        }
    }

    public static void Release(ILog log)
    {
        lock (Lock)
        {
            if (_app is null) return;
            try
            {
                _app.Quit(0); // wdDoNotSaveChanges：退出不保存，避免悄悄写盘
            }
            catch (Exception ex) { log.Warn($"Word COM 退出失败: {ex.Message}"); }
            finally
            {
                try { Marshal.ReleaseComObject(_app); } catch { }
                _app = null;
                Provider = "";
            }
        }
    }
}

/// <summary>wps.new_word：新建空白 Word/WPS 文档（可带初始文字），验证窗口出现。LOW 风险。</summary>
public sealed class WpsNewWordTool : QiangToolBase
{
    public WpsNewWordTool(ToolServices s) : base(s) { }
    public override string Id => "wps.new_word";
    public override string Name => "新建 Word 文档";
    public override string Description => "用 COM 新建空白 Word/WPS 文档（可选写入初始文字并另存到指定路径），不执行宏。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var app = WordComSession.GetOrCreate(Services.Log, out var err);
        if (app is null) return Task.FromResult(ToolResult.Fail(err!));
        try
        {
            dynamic doc = app.Documents.Add();
            var text = r.GetParam<string?>("text", null) ?? r.GetParam<string?>("content", null);
            if (!string.IsNullOrEmpty(text))
            {
                app.Selection.TypeText(text);
            }
            var saveAs = r.GetParam<string?>("path", null) ?? r.GetParam<string?>("save_as", null);
            string savedPath = "";
            if (!string.IsNullOrWhiteSpace(saveAs))
            {
                var full = Path.GetFullPath(saveAs!.Trim().Trim('"'));
                if (File.Exists(full))
                    return Task.FromResult(ToolResult.Fail($"目标文件已存在，拒绝覆盖：{full}（如需覆盖请人工确认后删除或换名）。"));
                var dir = Path.GetDirectoryName(full)!;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                WordComSession.SaveDocument(doc, full);
                savedPath = full;
                if (!File.Exists(full))
                    return Task.FromResult(ToolResult.Fail($"保存命令已执行但文件未出现：{full}（可能被安全软件拦截）。"));
            }
            var docName = WordComSession.ActiveDocumentName(Services.Log);
            return Task.FromResult(new ToolResult
            {
                Success = true,
                Message = $"已用 {WordComSession.Provider} 新建文档「{docName}」"
                        + (text is { Length: > 0 } ? $"，已写入 {text.Length} 个字符" : "")
                        + (savedPath.Length > 0 ? $"，已保存到 {savedPath}" : "（未保存，仅打开）") + "。",
                Data = new()
                {
                    ["provider"] = WordComSession.Provider,
                    ["document"] = docName,
                    ["path"] = savedPath,
                    ["window_title_verified"] = docName.Length > 0,
                },
            });
        }
        catch (Exception ex)
        {
            Services.Log.Warn($"新建文档失败: {ex.Message}");
            return Task.FromResult(ToolResult.Fail($"新建文档失败：{ex.Message}"));
        }
    }
}

/// <summary>wps.open_document：用 COM 打开已有文档（先验证路径存在）。LOW 风险。</summary>
public sealed class WpsOpenDocumentTool : QiangToolBase
{
    public WpsOpenDocumentTool(ToolServices s) : base(s) { }
    public override string Id => "wps.open_document";
    public override string Name => "打开文档";
    public override string Description => "用 Word/WPS COM 打开文档。路径必须存在，不猜测。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var path = r.GetParam<string?>("path", null) ?? r.FirstFilePath();
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult(ToolResult.Fail("缺少 path 参数或文件目标。"));
        var full = Path.GetFullPath(path!.Trim().Trim('"'));
        if (!File.Exists(full))
            return Task.FromResult(new ToolResult
            {
                Success = false,
                Error = "PATH_NOT_FOUND",
                Message = $"文件不存在：{full}（可先用 file.search 查找）。",
                Data = new() { ["error_code"] = "PATH_NOT_FOUND", ["path"] = full },
            });
        var app = WordComSession.GetOrCreate(Services.Log, out var err);
        if (app is null) return Task.FromResult(ToolResult.Fail(err!));
        try
        {
            dynamic doc = app.Documents.Open(full);
            doc.Activate();
            var docName = WordComSession.ActiveDocumentName(Services.Log);
            return Task.FromResult(new ToolResult
            {
                Success = true,
                Message = $"已在 {WordComSession.Provider} 打开 {Path.GetFileName(full)}（窗口「{docName}」）。",
                Data = new() { ["provider"] = WordComSession.Provider, ["path"] = full, ["document"] = docName },
            });
        }
        catch (Exception ex)
        {
            return Task.FromResult(ToolResult.Fail($"打开文档失败：{ex.Message}"));
        }
    }
}

/// <summary>wps.insert_text：向活动文档写入文字并读回验证。MEDIUM 风险（改文档内容）。</summary>
public sealed class WpsInsertTextTool : QiangToolBase
{
    public WpsInsertTextTool(ToolServices s) : base(s) { }
    public override string Id => "wps.insert_text";
    public override string Name => "写入文档内容";
    public override string Description => "向当前 Word/WPS 文档末尾写入文字，写后读回验证。需要已有活动文档。";
    public override RiskLevel Risk => RiskLevel.Medium;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var text = r.GetParam("text", "") ?? r.GetParam("content", "") ?? "";
        if (text.Length == 0) return Task.FromResult(ToolResult.Fail("缺少 text 参数。"));
        var app = WordComSession.GetOrCreate(Services.Log, out var err);
        if (app is null) return Task.FromResult(ToolResult.Fail(err!));
        try
        {
            dynamic doc;
            try { doc = app.ActiveDocument; }
            catch
            {
                return Task.FromResult(new ToolResult
                {
                    Success = false,
                    Error = "NO_DOCUMENT",
                    Message = "没有活动文档。请先 wps.new_word 新建或 wps.open_document 打开。",
                    Data = new() { ["error_code"] = "NO_DOCUMENT" },
                });
            }
            dynamic range = doc.Content;
            range.Collapse(0); // wdCollapseEnd
            range.InsertAfter(text);
            // 验证：读回文档内容核对
            var body = (string)doc.Content.Text;
            var verified = body.Contains(text.Replace("\r", "").Replace("\n", ""), StringComparison.Ordinal)
                        || body.Replace("\r", " ").Replace("\n", " ").Contains(text.Replace("\r", " ").Replace("\n", " "), StringComparison.Ordinal);
            var docName = WordComSession.ActiveDocumentName(Services.Log);
            Services.Log.Info($"文档写入 {text.Length} 字符 → {docName}（验证 {(verified ? "通过" : "未通过")}，内容不落日志）");
            return Task.FromResult(verified
                ? ToolResult.Ok($"已写入 {text.Length} 个字符到「{docName}」并读回验证通过（内容未写入日志）。")
                : new ToolResult
                {
                    Success = false,
                    Error = "VERIFY_FAILED",
                    Message = $"写入命令已执行，但读回验证未通过（文档「{docName}」）。请人工检查。",
                    Data = new() { ["error_code"] = "VERIFY_FAILED" },
                });
        }
        catch (Exception ex)
        {
            return Task.FromResult(ToolResult.Fail($"写入失败：{ex.Message}"));
        }
    }
}

/// <summary>wps.save_document：保存活动文档（默认另存唯一名，绝不悄悄覆盖）。MEDIUM 风险必确认。</summary>
public sealed class WpsSaveDocumentTool : QiangToolBase
{
    public WpsSaveDocumentTool(ToolServices s) : base(s) { }
    public override string Id => "wps.save_document";
    public override string Name => "保存文档";
    public override string Description => "保存当前 Word/WPS 文档。默认另存为新文件；指定已存在的路径会被拒绝（覆盖必须显式确认）。";
    public override RiskLevel Risk => RiskLevel.Medium;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        // 目标已存在的覆盖拒绝在 COM 启动之前完成（不 launch Word 也能拿到明确拒绝）
        var target = r.GetParam<string?>("path", null);
        if (!string.IsNullOrWhiteSpace(target))
        {
            var full0 = Path.GetFullPath(target!.Trim().Trim('"'));
            if (File.Exists(full0) && !r.GetParam("overwrite", false))
                return Task.FromResult(new ToolResult
                {
                    Success = false,
                    Error = "OVERWRITE_REFUSED",
                    Message = $"目标已存在：{full0}。确认覆盖请重试并带 overwrite=true（会再次弹确认）。",
                    Data = new() { ["error_code"] = "OVERWRITE_REFUSED", ["path"] = full0 },
                });
        }
        var app = WordComSession.GetOrCreate(Services.Log, out var err);
        if (app is null) return Task.FromResult(ToolResult.Fail(err!));
        try
        {
            dynamic doc;
            try { doc = app.ActiveDocument; }
            catch
            {
                return Task.FromResult(new ToolResult
                {
                    Success = false,
                    Error = "NO_DOCUMENT",
                    Message = "没有活动文档可保存。",
                    Data = new() { ["error_code"] = "NO_DOCUMENT" },
                });
            }
            var savedAs = "";
            if (!string.IsNullOrWhiteSpace(target))
            {
                var full = Path.GetFullPath(target!.Trim().Trim('"'));
                WordComSession.SaveDocument(doc, full);
                savedAs = full;
                if (!File.Exists(full))
                    return Task.FromResult(ToolResult.Fail($"保存命令已执行但文件未出现：{full}。"));
            }
            else
            {
                doc.Save();
            }
            var docName = WordComSession.ActiveDocumentName(Services.Log);
            return Task.FromResult(ToolResult.Ok(
                savedAs.Length > 0 ? $"已保存为 {savedAs}。" : $"已保存「{docName}」。"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ToolResult.Fail($"保存失败：{ex.Message}"));
        }
    }
}

/// <summary>wps.export_pdf：活动文档导出 PDF（输出新文件，不覆盖），验证文件生成。LOW 风险。</summary>
public sealed class WpsExportPdfTool : QiangToolBase
{
    public WpsExportPdfTool(ToolServices s) : base(s) { }
    public override string Id => "wps.export_pdf";
    public override string Name => "导出 PDF";
    public override string Description => "把当前 Word/WPS 文档导出为 PDF（与文档同目录唯一新文件），导出后验证文件存在。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var app = WordComSession.GetOrCreate(Services.Log, out var err);
        if (app is null) return Task.FromResult(ToolResult.Fail(err!));
        try
        {
            dynamic doc;
            try { doc = app.ActiveDocument; }
            catch
            {
                return Task.FromResult(new ToolResult
                {
                    Success = false,
                    Error = "NO_DOCUMENT",
                    Message = "没有活动文档可导出。",
                    Data = new() { ["error_code"] = "NO_DOCUMENT" },
                });
            }
            var fullName = (string)doc.FullName;
            var outDir = Path.GetDirectoryName(fullName);
            if (string.IsNullOrEmpty(outDir)) outDir = Paths.DownloadsDir; // 未保存过的新文档 → 输出到下载目录
            var outPath = FileNameGenerator.Unique(Path.Combine(outDir,
                Path.GetFileNameWithoutExtension((string)doc.Name) + ".pdf"));
            doc.ExportAsFixedFormat(outPath, 17); // wdExportFormatPDF
            if (!File.Exists(outPath))
                return Task.FromResult(ToolResult.Fail($"导出命令已执行但 PDF 未生成：{outPath}。"));
            return Task.FromResult(ToolResult.Ok(
                $"已导出 PDF：{outPath}（{new FileInfo(outPath).Length / 1024.0:N0}KB）。", [outPath]));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ToolResult.Fail($"导出 PDF 失败：{ex.Message}"));
        }
    }
}

/// <summary>wps.verify_document：客观验证文档状态（窗口标题 / 文件存在 / 内容包含）。LOW 风险。</summary>
public sealed class WpsVerifyDocumentTool : QiangToolBase
{
    public WpsVerifyDocumentTool(ToolServices s) : base(s) { }
    public override string Id => "wps.verify_document";
    public override string Name => "验证文档状态";
    public override string Description => "验证 Word/WPS 文档：是否有活动文档、文档名匹配、内容包含期望文本（内容不落日志）。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var expectedName = r.GetParam<string?>("document", null);
        var expectedText = r.GetParam<string?>("contains", null);
        var app = WordComSession.GetOrCreate(Services.Log, out var err);
        if (app is null) return Task.FromResult(ToolResult.Fail(err!));
        var docName = WordComSession.ActiveDocumentName(Services.Log);
        if (docName.Length == 0)
            return Task.FromResult(new ToolResult
            {
                Success = false,
                Error = "NO_DOCUMENT",
                Message = "验证未通过：没有活动文档。",
                Data = new() { ["error_code"] = "NO_DOCUMENT" },
            });
        if (!string.IsNullOrWhiteSpace(expectedName) && !docName.Contains(expectedName!, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new ToolResult
            {
                Success = false,
                Error = "VERIFY_FAILED",
                Message = $"验证未通过：活动文档是「{docName}」，不是「{expectedName}」。",
                Data = new() { ["error_code"] = "VERIFY_FAILED" },
            });
        if (!string.IsNullOrWhiteSpace(expectedText))
        {
            try
            {
                var body = ((string)app.ActiveDocument.Content.Text).Replace("\r", " ").Replace("\n", " ");
                var ok = body.Contains(expectedText!.Replace("\r", " ").Replace("\n", " "), StringComparison.Ordinal);
                return Task.FromResult(ok
                    ? ToolResult.Ok($"验证通过：文档「{docName}」包含期望内容（内容不落日志）。")
                    : new ToolResult
                    {
                        Success = false,
                        Error = "VERIFY_FAILED",
                        Message = $"验证未通过：文档「{docName}」不包含期望内容。",
                        Data = new() { ["error_code"] = "VERIFY_FAILED" },
                    });
            }
            catch (Exception ex)
            {
                return Task.FromResult(ToolResult.Fail($"读取文档内容失败：{ex.Message}"));
            }
        }
        return Task.FromResult(ToolResult.Ok($"验证通过：活动文档「{docName}」。"));
    }
}
