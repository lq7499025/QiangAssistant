namespace QiangAssistant.Core;

public enum FileCapabilityState
{
    Ready,
    NeedsInput,
    Unavailable,
}

public sealed record FileCapabilityAction(
    string ToolId,
    string Label,
    FileCapabilityState State,
    int Score,
    IReadOnlyDictionary<string, object?> Parameters,
    string? Prefill = null,
    string? UnavailableReason = null,
    IReadOnlyList<ParamField> Schema = default,
    string? ConfirmTemplate = null,
    EngineKind Requires = EngineKind.None,
    string? Group = null)
{
    /// <summary>需要用户在参数层里填/确认的字段。</summary>
    public IReadOnlyList<ParamField> Fields => Schema ?? [];

    public bool NeedsParameters => Fields.Count > 0;
}

/// <summary>
/// 文件菜单的一格。Label 为 null 表示直接渲染成一个按钮；非 null 表示一个「分类」入口。
/// 现行菜单是一级平铺（Arrange 不再产出分类），保留结构是为了兼容历史调用与测试。
/// </summary>
public sealed record FileMenuEntry(string? Label, IReadOnlyList<FileCapabilityAction> Items)
{
    public bool IsGroup => Label is not null;
}

public static class FileMenuLayout
{
    /// <summary>保留常量兼容旧测试引用；平铺模式下不再产生「更多功能」折叠组。</summary>
    public const int CommonScoreCut = 80;
    public const string MoreLabel = "更多功能";

    /// <summary>
    /// 一级平铺：拖入文件后所有可用功能直接排成按钮，不折叠、不分组、不进「更多功能」。
    /// 只按分值从高到低排——常用功能在最上面。
    /// </summary>
    public static List<FileMenuEntry> Arrange(IReadOnlyList<FileCapabilityAction> actions) =>
        actions.OrderByDescending(a => a.Score)
               .ThenBy(a => a.Label, StringComparer.Ordinal)
               .Select(a => new FileMenuEntry(null, [a]))
               .ToList();
}

/// <summary>
/// 确认话术模板展开（文件菜单与路由共用一套占位符，别再各写一份 switch）。
/// <c>{n}</c> 文件数、<c>{name}</c> 首个文件名、<c>{其它}</c> 查动作参数；成对的 <c>{{</c> <c>}}</c> 是字面花括号
/// （批量重命名的 <c>{原名}_{序号}</c> 要原样显示给用户）。
/// </summary>
public static class ConfirmText
{
    public static string Expand(
        string template,
        int fileCount,
        string firstName,
        IReadOnlyDictionary<string, object?> parameters)
    {
        var sb = new System.Text.StringBuilder(template.Length);
        for (int i = 0; i < template.Length; i++)
        {
            var ch = template[i];
            if (ch == '{' && i + 1 < template.Length && template[i + 1] == '{') { sb.Append('{'); i++; continue; }
            if (ch == '}' && i + 1 < template.Length && template[i + 1] == '}') { sb.Append('}'); i++; continue; }
            if (ch != '{') { sb.Append(ch); continue; }
            var end = template.IndexOf('}', i + 1);
            if (end < 0) { sb.Append(ch); continue; }
            sb.Append(Resolve(template[(i + 1)..end], fileCount, firstName, parameters));
            i = end;
        }
        return sb.ToString();
    }

    private static string Resolve(
        string key,
        int fileCount,
        string firstName,
        IReadOnlyDictionary<string, object?> parameters) => key switch
        {
            "n" => fileCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "name" => firstName,
            _ => parameters.TryGetValue(key, out var v) ? v?.ToString() ?? "" : "",
        };
}
