using QiangAssistant.Core;
using QiangAssistant.Tools.Office;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 办公文档批量转换的公共骨架：逐个文件调一次引擎，把「成功几个 / 每个失败原因」的汇总话术收敛到一处。
/// LibreOffice 内部已有全局串行锁，这里循环保持顺序即可。
/// </summary>
public abstract class OfficeBatchTool : ExternalEngineTool
{
    protected OfficeBatchTool(ToolServices s, OfficeService office) : base(s) { Office = office; }

    protected OfficeService Office { get; }

    /// <summary>话术动词，如「转 PDF」。</summary>
    protected abstract string Verb { get; }

    /// <summary>
    /// 转换单个文件，返回成品路径（一个源文件可能产出多个：CSV 导出按工作表分文件）。
    /// 引擎不可用或格式不对时抛 InvalidOperationException，消息直接给人看。
    /// </summary>
    protected abstract IReadOnlyList<string> ConvertOne(string file, CancellationToken ct);

    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths();
        var outputs = new List<string>();
        var notes = new List<string>();
        int done = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = files[i];
            progress?.Report(new ToolProgress
            {
                Percent = (i + 1) * 100.0 / files.Count,
                Message = files.Count > 1 ? $"{Verb} {i + 1}/{files.Count}：{Path.GetFileName(file)}" : Verb + "中…",
            });
            try
            {
                outputs.AddRange(ConvertOne(file, ct));
                done++;
            }
            catch (OperationCanceledException) { throw; } // 超时/中止由执行器统一报，别混成「转换失败」
            catch (InvalidOperationException ex) { notes.Add($"{Path.GetFileName(file)}：{ex.Message}"); }
            catch (Exception ex)
            {
                Services.Log.Error($"{Verb}失败 {file}", ex);
                notes.Add($"{Path.GetFileName(file)}：{ex.Message}");
            }
        }

        if (outputs.Count == 0)
            return Task.FromResult(ToolResult.Fail(notes.Count > 0 ? string.Join("；", notes) : $"{Verb}失败，请确认文件没有损坏或未被占用。"));

        // 按「源文件数」报成功率，产物更多时补一句总数，否则一个工作簿出五张表会被读成只成了一个
        var head = done == files.Count
            ? $"已{Verb} {done} 个" + (outputs.Count > done ? $"（共 {outputs.Count} 个文件）" : "")
            : $"已{Verb} {done}/{files.Count} 个";
        var parts = new List<string> { head };
        parts.AddRange(notes);
        return Task.FromResult(ToolResult.Ok(string.Join("；", parts) + "。", outputs));
    }
}

/// <summary>
/// 办公文档 → PDF：Word/Excel/PPT 及 ODF/RTF/CSV 等。
/// 这是 catalog 给 Excel/PPT 用的入口——旧的 file.word_to_pdf 名义上是 Word，只是恰好也能跑别的。
/// </summary>
public sealed class OfficeToPdfTool : OfficeBatchTool
{
    public OfficeToPdfTool(ToolServices s, OfficeService office) : base(s, office) { }
    public override string Id => "file.office_to_pdf";
    public override string Name => "文档转 PDF";
    public override string Description => "Word/Excel/PPT/OpenDocument/RTF 等办公文档转 PDF，可一次拖多个。输出新文件，不改动原文档。";
    protected override string Verb => "转 PDF";

    protected override IReadOnlyList<string> ConvertOne(string file, CancellationToken ct)
        => [Office.ConvertToPdf(file, ct)];
}

/// <summary>工作表 → CSV（UTF-8，逗号分隔）。LibreOffice 按工作表分文件导出，多表工作簿会出多个 CSV。</summary>
public sealed class ExcelToCsvTool : OfficeBatchTool
{
    private static readonly string[] Supported = [".xlsx", ".xls", ".ods"];

    public ExcelToCsvTool(ToolServices s, OfficeService office) : base(s, office) { }
    public override string Id => "file.excel_to_csv";
    public override string Name => "表格转 CSV";
    public override string Description => "Excel/OpenDocument 表格转 CSV（UTF-8 逗号分隔）。每个工作表单独出一个文件。";
    protected override string Verb => "转 CSV";

    protected override IReadOnlyList<string> ConvertOne(string file, CancellationToken ct)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (!Supported.Contains(ext))
            throw new InvalidOperationException($"{Path.GetFileName(file)} 不是表格文件（支持 {string.Join('/', Supported)}）。");
        return Office.LibreOfficeConvert(file, "csv",
            $"{OfficeService.CalcTextFilter}:{OfficeService.Utf8CsvTokens}", ct: ct);
    }
}

/// <summary>CSV → XLSX。导入时钉死 UTF-8，否则无 BOM 的中文 CSV 会被 LibreOffice 猜错编码变成乱码。</summary>
public sealed class CsvToXlsxTool : OfficeBatchTool
{
    public CsvToXlsxTool(ToolServices s, OfficeService office) : base(s, office) { }
    public override string Id => "file.csv_to_xlsx";
    public override string Name => "CSV 转 Excel";
    public override string Description => "CSV 转成 XLSX（按 UTF-8 读入，逗号分隔）。输出新文件。";
    protected override string Verb => "转 XLSX";

    protected override IReadOnlyList<string> ConvertOne(string file, CancellationToken ct)
    {
        if (!string.Equals(Path.GetExtension(file), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{Path.GetFileName(file)} 不是 CSV 文件。");
        return Office.LibreOfficeConvert(file, "xlsx", "Calc MS Excel 2007 XML",
            $"{OfficeService.CalcTextFilter}:{OfficeService.Utf8CsvTokens}", ct: ct);
    }
}
