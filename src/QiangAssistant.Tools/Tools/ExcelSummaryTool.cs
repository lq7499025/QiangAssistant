using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using QiangAssistant.Core;
using QiangAssistant.Tools.Office;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 表格概况：读出工作表的行数、列数、表头与关键统计（数值列最小/最大/平均，文本列空值数）。
/// 数据全程本机解析，不上传。xlsx/xls/ods 先经 LibreOffice 转出 CSV 再统计（与「表格转 CSV」同链路），
/// 纯 CSV 直接读。只读不改，不产出文件。
/// </summary>
public sealed class ExcelSummaryTool : QiangToolBase
{
    private static readonly string[] OfficeFormats = [".xlsx", ".xls", ".ods"];

    private readonly OfficeService _office;
    public ExcelSummaryTool(ToolServices s, OfficeService office) : base(s) { _office = office; }

    public override string Id => "file.excel.summarize";
    public override string Name => "表格概况";
    public override string Description => "读出表格（Excel/CSV）的行数、列数、表头与关键统计：数值列的最小/最大/平均，文本列的空值数。只读不改，不产出文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths();
        var parts = new List<string>();
        var failures = new List<string>();

        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            progress?.Report(new ToolProgress
            {
                Percent = (i + 1) * 100.0 / files.Count,
                Message = files.Count > 1 ? $"读取 {i + 1}/{files.Count}：{Path.GetFileName(file)}" : "读取表格中…",
            });
            try
            {
                parts.Add(SummarizeOne(file, ct));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Services.Log.Error($"表格概况失败 {file}", ex);
                failures.Add($"{Path.GetFileName(file)}：{ex.Message}");
            }
        }

        if (parts.Count == 0)
            return Task.FromResult(ToolResult.Fail(failures.Count > 0 ? string.Join("；", failures) : "没能读出表格内容，请确认文件没有损坏或被占用。"));

        var msg = string.Join("\n\n", parts);
        if (failures.Count > 0) msg += "\n\n" + string.Join("；", failures);
        // 概况信息量大于普通提示：气泡多留几秒让人读完
        return Task.FromResult(new ToolResult { Success = true, Message = msg, DisplayMs = 26000 });
    }

    private string SummarizeOne(string file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ext = Path.GetExtension(file).ToLowerInvariant();
        List<string[]> rows;
        string tempCsv = "";
        try
        {
            if (ext is ".csv" or ".txt")
            {
                rows = ParseCsv(file, maxRows: 5000, ct);
            }
            else if (ext == ".xlsx")
            {
                // xlsx 本质是 zip+xml，.NET 直接解压解析：零依赖、不装 LibreOffice 也能用
                // （LibreOffice 引擎没随包发行时，「表格转 CSV」那条路本来就不可用，概况不能跟着残废）
                rows = ParseXlsx(file, maxRows: 5000, ct);
            }
            else if (OfficeFormats.Contains(ext))
            {
                var outs = _office.LibreOfficeConvert(file, "csv",
                    $"{OfficeService.CalcTextFilter}:{OfficeService.Utf8CsvTokens}", ct: ct);
                tempCsv = outs[0];
                rows = ParseCsv(tempCsv, maxRows: 5000, ct);
            }
            else
            {
                throw new InvalidOperationException($"{Path.GetFileName(file)} 不是表格文件（支持 xlsx/xls/ods/csv）。");
            }

            return Describe(file, rows);
        }
        finally
        {
            if (tempCsv != "" && tempCsv != file)
                try { File.Delete(tempCsv); } catch { }
        }
    }

    /// <summary>直接解析 .xlsx（zip + OpenXML）：sharedStrings + 第一个工作表。只读，不写任何文件。</summary>
    private static List<string[]> ParseXlsx(string path, int maxRows, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(path);

        // 共享字符串表：t="s" 的单元格按索引引用这里的文本
        var shared = new List<string>();
        var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (ssEntry is not null)
        {
            using var xml = System.Xml.XmlReader.Create(ssEntry.Open());
            var buf = new StringBuilder();
            while (xml.Read())
            {
                if (xml.NodeType == System.Xml.XmlNodeType.Element &&
                    (xml.LocalName == "si" || xml.LocalName == "t") && !xml.IsEmptyElement)
                {
                    if (xml.LocalName == "si")
                    {
                        buf.Clear();
                        // si 内可能含多个 <r><t>（富文本），读到 </si> 为止全部拼接
                        while (xml.Read())
                        {
                            if (xml.NodeType == System.Xml.XmlNodeType.EndElement && xml.LocalName == "si") break;
                            if (xml.NodeType == System.Xml.XmlNodeType.Text) buf.Append(xml.Value);
                        }
                        shared.Add(buf.ToString());
                    }
                }
            }
        }

        // 找第一个工作表：优先 sheet1.xml，找不到就取 worksheets 目录里第一个条目
        var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase)
                                             && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("表里没有工作表数据（可能是个空工作簿）。");

        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        using var xml2 = System.Xml.XmlReader.Create(sheetEntry.Open());
        int lastCol = -1;
        while (xml2.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (rows.Count >= maxRows) break;
            if (xml2.NodeType == System.Xml.XmlNodeType.Element && xml2.LocalName == "row")
            {
                row.Clear(); lastCol = -1;
            }
            else if (xml2.NodeType == System.Xml.XmlNodeType.Element && xml2.LocalName == "c")
            {
                // r="B3" → 列号 B=1；按列号补空格，防止跳列错位
                var refAttr = xml2.GetAttribute("r");
                int col = lastCol + 1;
                if (!string.IsNullOrEmpty(refAttr))
                {
                    int cIdx = 0;
                    foreach (var ch in refAttr)
                    {
                        if (char.IsLetter(ch)) cIdx = cIdx * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
                        else break;
                    }
                    col = cIdx - 1;
                }
                while (row.Count <= col) row.Add("");

                // 纯 Read/Text 收集读 cell 内容。不要用 ReadElementContentAsString：
                // 它读完 <v> 后会越过 </c> 把下一个 cell 的 <t> 文本也吞进来（实测 D2 读成 "1200已缴"、
                // E2 整格消失），数值列全部错乱。
                var type = xml2.GetAttribute("t");
                var value = new StringBuilder();
                var sawInlineT = false;
                var inV = false;
                while (xml2.Read())
                {
                    if (xml2.NodeType == System.Xml.XmlNodeType.EndElement && xml2.LocalName == "c") break;
                    if (xml2.NodeType == System.Xml.XmlNodeType.Element && xml2.LocalName == "v") inV = true;
                    else if (xml2.NodeType == System.Xml.XmlNodeType.EndElement && xml2.LocalName == "v") inV = false;
                    else if (xml2.NodeType == System.Xml.XmlNodeType.Element && xml2.LocalName == "t") sawInlineT = true;
                    else if (xml2.NodeType == System.Xml.XmlNodeType.Text && (inV || sawInlineT)) value.Append(xml2.Value);
                }
                var text = value.ToString();
                if (type == "s" && int.TryParse(text, out var idx) && idx >= 0 && idx < shared.Count)
                    row[row.Count - 1] = shared[idx];
                else
                    row[row.Count - 1] = text;
                lastCol = col;
            }
            else if (xml2.NodeType == System.Xml.XmlNodeType.EndElement && xml2.LocalName == "row")
            {
                rows.Add([.. row]);
                if (rows.Count >= maxRows) break;
            }
        }
        return rows;
    }

    private static string Describe(string file, List<string[]> rows)
    {
        if (rows.Count == 0)
            return $"{Path.GetFileName(file)}：空表，一行数据都没有。";

        var header = rows[0];
        var data = rows.Skip(1).ToList();
        var sb = new StringBuilder();
        sb.Append($"{Path.GetFileName(file)}：{rows.Count - 1} 行数据 × {header.Length} 列");
        if (rows.Count - 1 >= 5000) sb.Append("（超过 5000 行，统计按前 5000 行算）");
        sb.AppendLine();
        sb.Append("表头：").AppendLine(string.Join("、", header.Take(12)) + (header.Length > 12 ? $" 等 {header.Length} 列" : ""));

        // 每列统计：数值列给 min/max/avg，文本列给空值数
        for (int c = 0; c < header.Length && c < 12; c++)
        {
            double min = double.MaxValue, max = double.MinValue, sum = 0;
            int numeric = 0, empty = 0;
            foreach (var row in data)
            {
                var cell = c < row.Length ? row[c].Trim() : "";
                if (cell.Length == 0) { empty++; continue; }
                if (double.TryParse(cell, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ||
                    double.TryParse(cell, NumberStyles.Any, CultureInfo.CurrentCulture, out v))
                {
                    numeric++;
                    min = Math.Min(min, v); max = Math.Max(max, v); sum += v;
                }
            }
            sb.Append($"· {header[c]}：");
            if (numeric > 0 && numeric >= (data.Count - empty) * 0.8)
                sb.Append($"数值列，均 {sum / numeric:0.##}，范围 {min:0.##} ~ {max:0.##}，空 {empty}");
            else
                sb.Append($"文本列，空值 {empty}/{data.Count}");
            sb.AppendLine();
        }
        // 多工作表：LibreOffice 会出多个 CSV，这里只统计了第一张，如实说明
        return sb.ToString().TrimEnd();
    }

    /// <summary>轻量 CSV 解析：支持引号包裹、引号转义、跨行字段。最多读 maxRows 行防止大表卡死。</summary>
    private static List<string[]> ParseCsv(string path, int maxRows, CancellationToken ct)
    {
        var rows = new List<string[]>();
        var field = new StringBuilder();
        var row = new List<string>();
        bool inQuotes = false;
        using var reader = new StreamReader(path, Encoding.UTF8);
        while (!reader.EndOfStream)
        {
            ct.ThrowIfCancellationRequested();
            if (rows.Count >= maxRows && !inQuotes) break;
            var line = reader.ReadLine() ?? "";
            for (int i = 0; i < line.Length; i++)
            {
                var ch = line[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(ch);
                }
                else if (ch == '"') inQuotes = true;
                else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
                else field.Append(ch);
            }
            if (inQuotes) { field.Append('\n'); continue; } // 引号内的换行属于字段内容
            row.Add(field.ToString());
            field.Clear();
            rows.Add([.. row]);
            row.Clear();
        }
        return rows;
    }
}
