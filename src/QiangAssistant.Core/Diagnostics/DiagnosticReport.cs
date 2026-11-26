using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace QiangAssistant.Core.Diagnostics;

/// <summary>
/// 「设置 → 诊断」那一份文档的正文。
/// Core 只负责拼装和遮罩：机器信息、引擎路径这些要碰注册表和进程的地方由调用方采集好，
/// 传一堆 (标签, 值) 进来。这样"文档里到底有没有 Key""报错上下文全不全"这两件事是能在单测里问的。
/// </summary>
public sealed partial class DiagnosticReport
{
    /// <summary>日志本身只留 7 天（FileLogger 的滚动窗口），再往前翻也没有。</summary>
    public const int LogDays = 7;
    public const int MaxErrorBlocks = 60;
    public const int ContextEntries = 2;

    public required DateTime GeneratedAt { get; init; }
    public List<(string Label, string Value)> App { get; init; } = [];
    public List<(string Label, string Value)> Machine { get; init; } = [];
    public List<(string Label, string Value)> Engines { get; init; } = [];
    public List<(string Label, string Value)> Ai { get; init; } = [];
    public List<(string Label, string Value)> Directories { get; init; } = [];
    /// <summary>日志原文，按时间正序；一条异常会占好几个物理行。</summary>
    public List<string> LogLines { get; init; } = [];
    public List<string> FailedTasks { get; init; } = [];
    /// <summary>已知敏感值的打码（FileLogger.Redact 就是这一份）。Build 之外还有一道兜底遮罩。</summary>
    public Func<string, string> Redact { get; init; } = static s => s;

    public string Build()
    {
        var sb = new StringBuilder();
        sb.AppendLine("强哥小秘 · 报错诊断");
        sb.AppendLine(new string('=', 40));
        sb.AppendLine($"生成时间：{GeneratedAt:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine("说明：本文档只有机器信息、组件状态、报错日志和失败任务。");
        sb.AppendLine("      不含 API Key，也不含你任何文件的内容，可以直接发给开发者。");
        Section(sb, "版本与运行位置", App);
        Section(sb, "机器与系统", Machine);
        Section(sb, "随包组件", Engines);
        Section(sb, "AI 配置", Ai);
        Section(sb, "目录", Directories);

        sb.AppendLine();
        sb.AppendLine($"【最近 {LogDays} 天的报错与警告】");
        var blocks = ErrorBlocks(LogLines);
        if (blocks.Count == 0)
            sb.AppendLine("（没有记录到报错或警告）");
        foreach (var b in blocks)
            sb.AppendLine(b).AppendLine("----");

        sb.AppendLine();
        sb.AppendLine("【最近失败的任务】");
        if (FailedTasks.Count == 0)
            sb.AppendLine("（没有失败记录）");
        foreach (var t in FailedTasks)
            sb.AppendLine("- " + t);

        // 整份一起过两道：Redact 认得调用方注册过的密钥，Mask 连它没注册过的也拦。
        // 逐段打码迟早漏一段（日志和任务记录就是最容易漏的）。
        return Mask(Redact(sb.ToString()));
    }

    private void Section(StringBuilder sb, string title, List<(string Label, string Value)> rows)
    {
        if (rows.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine($"【{title}】");
        foreach (var (label, value) in rows)
            sb.AppendLine($"{label}：{value}");
    }

    /// <summary>
    /// 把 ERROR/WARN 连同前后各两条一起摘出来 —— 只给报错那一行看不出是什么引起的。
    /// 摘的是「条目」不是「行」：一条异常在文件里占好几行（消息 + 堆栈），
    /// 按行取上下文会把堆栈切成两半。相邻的块自动合并，重复的行不会出两遍。
    /// </summary>
    public static List<string> ErrorBlocks(IReadOnlyList<string> lines,
        int context = ContextEntries, int maxBlocks = MaxErrorBlocks)
    {
        var entries = Entries(lines);
        var hits = new List<int>();
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].Level is "ERROR" or "WARN") hits.Add(i);
        var blocks = new List<string>();
        int from = -1, to = -1;
        foreach (var hit in hits)
        {
            int lo = Math.Max(0, hit - context), hi = Math.Min(entries.Count - 1, hit + context);
            if (from < 0) { from = lo; to = hi; continue; }
            if (lo <= to + 1) { to = Math.Max(to, hi); continue; }
            blocks.Add(Render(lines, entries, from, to));
            if (blocks.Count >= maxBlocks) return blocks;
            from = lo; to = hi;
        }
        if (from >= 0) blocks.Add(Render(lines, entries, from, to));
        return blocks;
    }

    private static string Render(IReadOnlyList<string> lines, List<(int Start, int End, string Level)> entries,
        int from, int to)
    {
        var sb = new StringBuilder();
        for (int i = entries[from].Start; i <= entries[to].End; i++)
            sb.AppendLine(lines[i]);
        return sb.ToString().TrimEnd();
    }

    /// <summary>把物理行归并成条目：带时间戳开头的算新条目，其余（异常堆栈、多行消息）挂到上一条上。</summary>
    private static List<(int Start, int End, string Level)> Entries(IReadOnlyList<string> lines)
    {
        var list = new List<(int Start, int End, string Level)>();
        for (int i = 0; i < lines.Count; i++)
        {
            var m = EntryStart().Match(lines[i]);
            if (m.Success) list.Add((i, i, m.Groups[1].Value));
            else if (list.Count > 0) list[^1] = (list[^1].Start, i, list[^1].Level);
        }
        return list;
    }

    /// <summary>
    /// 最后一道保险：就算调用方忘了传打码函数，形如密钥的长串也不会进文档。
    /// 只遮 <c>sk-</c> 开头和 32 位以上的连续 token，正常的一句话不会被误伤。
    /// </summary>
    internal static string Mask(string text) =>
        Token().Replace(SkKey().Replace(text, "sk-***"), "***");

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-]{8,}")]
    private static partial Regex SkKey();

    [GeneratedRegex(@"\b[A-Za-z0-9]{32,}\b")]
    private static partial Regex Token();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[(\w+)\] ")]
    private static partial Regex EntryStartRegex();

    private static Regex EntryStart() => EntryStartRegex();

    /// <summary>读最近若干天的日志文件，按文件名（=日期）正序拼成一个行列表。</summary>
    public static List<string> CollectLogLines(string? logsDir = null, int days = LogDays, DateTime? now = null)
    {
        var result = new List<string>();
        try
        {
            var dir = logsDir ?? Paths.LogsDir;
            if (!Directory.Exists(dir)) return result;
            var since = (now ?? DateTime.Now).Date.AddDays(-days + 1);
            foreach (var file in Directory.GetFiles(dir, "app-*.log")
                         .Where(f => DateOf(f) is { } d && d >= since)
                         .OrderBy(f => f, StringComparer.Ordinal))
                try { result.AddRange(File.ReadLines(file, Encoding.UTF8)); }
                catch { /* 单个文件被占用或损坏不影响整份文档 */ }
        }
        catch { }
        return result;
    }

    /// <summary>app-20260929.log → 2026-09-29；名字不合式的返回 null。</summary>
    private static DateTime? DateOf(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var digits = name.Length >= 12 ? name[4..] : "";
        return DateTime.TryParseExact(digits, "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d) ? d : null;
    }
}
