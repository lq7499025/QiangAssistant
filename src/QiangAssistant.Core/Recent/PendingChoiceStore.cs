using System.Text.RegularExpressions;

namespace QiangAssistant.Core;

/// <summary>一个候选项：给用户看的文字 + 选中后要并入参数的键值。</summary>
public sealed record PendingOption(string Label, Dictionary<string, object?> Parameters);

/// <summary>一次「工具列了候选、等用户回一句序号继续」的挂起状态。</summary>
public sealed class PendingChoice
{
    public required string ToolId { get; init; }
    public required IReadOnlyList<PendingOption> Options { get; init; }
    public Dictionary<string, object?> BaseParameters { get; init; } = new();
    public DateTime RecordedAt { get; init; } = DateTime.Now;
}

/// <summary>
/// 候选选择的挂起上下文（进程内单例）。
/// 没有它，「多个候选会让你选」就是一句空话：工具诚实地列了 1./2./3.，
/// 用户回「第2个」却没人认得，功能看起来就等于坏了（网易云播放 AMBIGUOUS 真实踩过）。
/// 单槽 + 5 分钟过期：说别的指令即视为换话题，不会被陈旧候选劫持。
/// </summary>
public sealed class PendingChoiceStore
{
    public static PendingChoiceStore Instance { get; } = new();

    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);
    private readonly object _lock = new();
    private PendingChoice? _current;

    public void Record(PendingChoice choice)
    {
        lock (_lock) _current = choice;
    }

    public void Clear()
    {
        lock (_lock) _current = null;
    }

    /// <summary>当前挂起的候选；过期自动当作没有。</summary>
    public PendingChoice? Peek()
    {
        lock (_lock)
        {
            if (_current is null) return null;
            if (DateTime.Now - _current.RecordedAt > Ttl) { _current = null; return null; }
            return _current;
        }
    }

    /// <summary>
    /// 把「第2个 / 第二个 / 就播第三首 / 2」解析成对挂起候选的一次选择。
    /// 不是序号、或超出候选数 → 返回 null（交回正常路由，绝不瞎猜）。
    /// </summary>
    public ParsedIntent? TryResolve(string text)
    {
        var choice = Peek();
        if (choice is null) return null;
        var index = ParseOrdinal(text);
        if (index is null || index.Value < 1 || index.Value > choice.Options.Count) return null;

        var option = choice.Options[index.Value - 1];
        var parameters = new Dictionary<string, object?>(choice.BaseParameters);
        foreach (var kv in option.Parameters) parameters[kv.Key] = kv.Value;
        Clear();
        return new ParsedIntent
        {
            ToolId = choice.ToolId,
            Parameters = parameters,
            Say = $"按你选的「{Truncate(option.Label)}」继续。",
            Source = "choice",
        };
    }

    private static string Truncate(string label) =>
        label.Length <= 24 ? label : label[..24] + "…";

    // 「第2个」「2」「播放第三个」「就 第二首」——整句只能是一个序号，否则宁可不当选。
    private static readonly Regex OrdinalRx = new(
        @"^\s*(?:播放|播|放|听|选|选择|要|就|用|打开)?\s*(?:第|号|选项)?\s*(?<n>[0-9]{1,2}|[一二三四五六七八九十]{1,3})\s*(?:个|首|条|号|项|只|那首|那个|这首|这个|吧|行|可以)?\s*[。.！!，,、]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static int? ParseOrdinal(string text)
    {
        var m = OrdinalRx.Match(text ?? "");
        if (!m.Success) return null;
        var token = m.Groups["n"].Value;
        return int.TryParse(token, out var digits) ? digits : ChineseNumber(token);
    }

    /// <summary>一…二十、二十一 级别的中文数字；认不出返回 null。</summary>
    internal static int? ChineseNumber(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        const string digits = "一二三四五六七八九";
        var ten = text.IndexOf('十');
        if (ten < 0)
        {
            var single = digits.IndexOf(text);
            if (single >= 0 && text.Length == 1) return single + 1;
            // 「两」「俩」是口语里常见的 2
            return text is "两" or "俩" ? 2 : null;
        }
        var high = ten == 0 ? 1 : digits.IndexOf(text[0]) + 1;
        if (high <= 0) return null;
        var low = text.Length > ten + 1 ? digits.IndexOf(text[^1]) + 1 : 0;
        if (text.Length > ten + 2) return null;
        if (low == 0 && text.Length > ten + 1) return null; // 「十」后面跟了认不出的字
        return high * 10 + low;
    }
}
