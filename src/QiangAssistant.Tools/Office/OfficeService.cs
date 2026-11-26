using System.Diagnostics;
using System.IO;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Office;

/// <summary>
/// Word/PPT/Excel → PDF。优先 Microsoft Office COM（ExportAsFixedFormat），回退 LibreOffice headless。
/// </summary>
public sealed class OfficeService
{
    private readonly AppSettings _settings;
    private readonly ILog _log;

    public OfficeService(AppSettings settings, ILog log) { _settings = settings; _log = log; }

    public bool IsWordInstalled => Type.GetTypeFromProgID("Word.Application") is not null;

    /// <summary>文档转 PDF。输出到源文件旁的 &lt;原名&gt;_小秘/ 目录（不覆盖已有文件）。失败抛出带真实原因的异常。</summary>
    public string ConvertToPdf(string docPath, CancellationToken ct = default)
    {
        var cat = FileTypes.Detect(docPath);
        if (cat == FileCategory.Word && IsWordInstalled)
        {
            try { return WordComToPdf(docPath); }
            catch (Exception ex)
            {
                _log.Warn($"Word COM 转换失败，尝试 LibreOffice: {ex.Message}");
            }
        }
        return LibreOfficeToPdf(docPath, ct);
    }

    /// <summary>Word COM → PDF（wdExportFormatPDF = 17）。</summary>
    private string WordComToPdf(string docPath)
    {
        var outPath = OutputPlanner.EnsureFile(docPath, "pdf", out _);
        var wordType = Type.GetTypeFromProgID("Word.Application")
            ?? throw new InvalidOperationException("未检测到 Microsoft Word。");
        dynamic? word = null;
        dynamic? doc = null;
        try
        {
            word = Activator.CreateInstance(wordType);
            word!.Visible = false;
            word.DisplayAlerts = 0;
            doc = word.Documents.Open(docPath, ReadOnly: true);
            doc.ExportAsFixedFormat(outPath, 17);
            doc.Close(false);
            doc = null;
            word.Quit();
            word = null;
            if (!File.Exists(outPath)) throw new InvalidOperationException("Word 未生成输出文件。");
            _log.Info($"Word→PDF 完成: {outPath}");
            return outPath;
        }
        finally
        {
            try { if (doc is not null) doc.Close(false); } catch { }
            try { if (word is not null) word.Quit(); } catch { }
        }
    }

    /// <summary>LibreOffice 一次只能跑一本：并发会抢同一份用户配置。</summary>
    private static readonly SemaphoreSlim ConversionLock = new(1, 1);

    /// <summary>LibreOffice headless 转 PDF。</summary>
    public string LibreOfficeToPdf(string docPath, CancellationToken ct = default, int timeoutSeconds = 900) =>
        LibreOfficeConvert(docPath, "pdf", ct: ct, timeoutSeconds: timeoutSeconds)[0];

    /// <summary>
    /// Calc 文本导入/导出过滤器名与 token 串：逗号分隔、双引号包裹、字符集 76（UTF-8）。
    /// 用法是「过滤器名:token 串」（中间没有别的段）。导入侧必须显式给：
    /// LibreOffice 默认自己猜编码，无 BOM 的 UTF-8 中文 CSV 会直接变乱码。
    /// </summary>
    public const string CalcTextFilter = "Text - txt - csv (StarCalc)";
    public const string Utf8CsvTokens = "44,34,76,1,,0,false,true,true,false,false,-1";

    /// <summary>
    /// LibreOffice headless 通用转换。filter 为空时由 LibreOffice 按扩展名挑导出器，
    /// 需要精确控制时用完整规格（如 <c>xlsx:Calc MS Excel 2007 XML</c>、<c>csv:Text - txt - csv (StarCalc):44,34,76,…</c>）。
    /// 成品先落到一次性临时目录，再移动到源文件旁的 &lt;原名&gt;_小秘/。
    /// 返回值是列表：LibreOffice 自己决定输出文件名，导出器可以一次产出多个（CSV 按工作表分文件）。
    /// </summary>
    public List<string> LibreOfficeConvert(string inputPath, string outExt, string? filter = null, string? inFilter = null,
        CancellationToken ct = default, int timeoutSeconds = 900)
    {
        var soffice = DetectLibreOffice()
            ?? throw new InvalidOperationException("未检测到 Microsoft Word 或 LibreOffice，无法转换文档。请安装其一，或在设置中配置 LibreOffice 路径。");
        outExt = outExt.Trim().TrimStart('.').ToLowerInvariant();
        // 一次性临时目录：既隔离 LibreOffice 的产物，也保证并发/重复调用不会互相搬错文件
        var tag = Guid.NewGuid().ToString("N");
        var tempDir = Path.Combine(Paths.TempDir, "lo_" + tag);
        // 每次转换用独立用户配置：共用默认配置时，只要用户自己开着 LibreOffice 或有第二个转换在跑就会失败。
        var profileDir = Path.Combine(Paths.TempDir, "loprofile_" + tag);
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(profileDir);
        var profileUrl = new Uri(profileDir + Path.DirectorySeparatorChar).AbsoluteUri;
        var convertTo = string.IsNullOrEmpty(filter) ? outExt : $"{outExt}:{filter}";
        var entered = false;
        try
        {
            ConversionLock.Wait(ct);
            entered = true;
            var psi = new ProcessStartInfo
            {
                FileName = soffice,
                Arguments = $"-env:UserInstallation=\"{profileUrl}\" " +
                            $"--headless --norestore {(string.IsNullOrEmpty(inFilter) ? "" : $"--infilter=\"{inFilter}\" ")}" +
                            $"--convert-to \"{convertTo}\" --outdir \"{tempDir}\" \"{inputPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            p.ExitOrKill(ct, timeoutSeconds, "LibreOffice 转换");
            if (p.ExitCode != 0)
                throw new InvalidOperationException($"LibreOffice 转换失败（退出码 {p.ExitCode}）。请确认文件未被占用且为受支持的格式。");
            return Harvest(tempDir, inputPath, outExt);
        }
        finally
        {
            if (entered) ConversionLock.Release();
            try { Directory.Delete(tempDir, true); } catch { }
            try { Directory.Delete(profileDir, true); } catch { }
        }
    }

    /// <summary>把临时目录里所有目标格式的产物搬到 &lt;原名&gt;_小秘/。多产物时用工作表名等区分，单产物不加冗余后缀。</summary>
    private static List<string> Harvest(string tempDir, string inputPath, string outExt)
    {
        var produced = Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories)
            .Where(f => string.Equals(Path.GetExtension(f), "." + outExt, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
        if (produced.Count == 0)
            throw new InvalidOperationException("LibreOffice 没有生成任何输出文件。请确认文件未被占用、未加密且为受支持的格式。");

        var stem = Path.GetFileNameWithoutExtension(inputPath);
        var outputs = new List<string>();
        foreach (var file in produced)
        {
            var suffix = produced.Count > 1 ? TailAfter(Path.GetFileNameWithoutExtension(file), stem) : null;
            var finalPath = OutputPlanner.EnsureFile(inputPath, outExt, out _, suffix);
            File.Move(file, finalPath);
            outputs.Add(finalPath);
        }
        return outputs;
    }

    /// <summary>LibreOffice 用「原名-工作表名」命名分表产物；这里还原成后缀，同名时返回 null。</summary>
    private static string? TailAfter(string producedStem, string sourceStem)
    {
        if (string.Equals(producedStem, sourceStem, StringComparison.OrdinalIgnoreCase)) return null;
        return producedStem.StartsWith(sourceStem, StringComparison.OrdinalIgnoreCase)
            ? producedStem[sourceStem.Length..].TrimStart('-', '_', ' ')
            : producedStem;
    }

    public string? DetectLibreOffice()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_settings.LibreOfficePath)) candidates.Add(_settings.LibreOfficePath);
        var bundled = BundledTools.Find("libreoffice", "program", "soffice.exe");
        if (bundled is not null) candidates.Add(bundled);
        candidates.AddRange(new[]
        {
            @"C:\Program Files\LibreOffice\program\soffice.exe",
            @"C:\Program Files (x86)\LibreOffice\program\soffice.exe",
        });
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        candidates.AddRange(pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d.Trim(), "soffice.exe")));
        return candidates.FirstOrDefault(File.Exists);
    }
}
