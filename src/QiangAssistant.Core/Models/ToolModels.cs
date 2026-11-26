using System.Globalization;
using System.Text.Json;

namespace QiangAssistant.Core;

/// <summary>传给 Tool 的执行请求。</summary>
public sealed class ToolRequest
{
    public string ToolId { get; set; } = "";
    public List<TargetContext> Targets { get; set; } = new();
    public Dictionary<string, object?> Parameters { get; set; } = new();
    /// <summary>原始用户指令（可选，用于 AI 排错与日志）。</summary>
    public string? UserText { get; set; }

    /// <summary>
    /// 读参数。参数值的来源有三种，都不是工具声明的那个类型：文件操作界面把数字框校验完**仍以字符串**下发
    /// （FileActionWindow.BuildField）、CLI 下发 JsonElement、LLM 路由归一化后下发 long。所以必须先取出目标类型的
    /// 底层类型再解析。
    /// 为什么强调可空：T 写成 double?/int? 时 typeof(T) 和 typeof(double) 不相等，原先那些按 typeof(T) 判断的分支
    /// 一个都不命中，最后 Convert.ChangeType(string, typeof(double?)) 抛异常被 catch 吞掉，返回默认值——
    /// 用户填的数字就这么静默消失了。真实事故：压缩视频填目标体积 10MB，ffmpeg 命令里根本没有 -b:v，
    /// 走的是 crf 24 兜底，59MB 出来 24MB，还报「视频压缩完成」。
    /// </summary>
    public T? GetParam<T>(string key, T? def = default)
    {
        if (!Parameters.TryGetValue(key, out var v) || v is null) return def;
        var t = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        try
        {
            if (v is T tv) return tv;
            var s = v is JsonElement je ? je.ToString() : v.ToString();
            if (t == typeof(int) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                return (T?)(object)i;
            if (t == typeof(double) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                return (T?)(object)d;
            if (t == typeof(bool) && bool.TryParse(s, out var b))
                return (T?)(object)b;
            if (t == typeof(string))
                return (T?)(object)s!;
            return (T?)Convert.ChangeType(s, t, CultureInfo.InvariantCulture);
        }
        catch { return def; }
    }

    public string? FirstFilePath() =>
        Targets.Select(t => t.FilePath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ??
        Targets.SelectMany(t => t.FilePaths).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

    public List<string> AllFilePaths() =>
        Targets.Select(t => t.FilePath).Where(p => !string.IsNullOrWhiteSpace(p)!)
            .Concat(Targets.SelectMany(t => t.FilePaths))
            .Select(p => p!)
            .Distinct().ToList();

    public TargetContext? FirstTargetOfType(params TargetType[] types)
    {
        foreach (var t in Targets)
            if (types.Contains(t.TargetType)) return t;
        return null;
    }
}

public sealed class ToolProgress
{
    public double? Percent { get; set; }
    public string Message { get; set; } = "";
}

public sealed class ToolResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string? Error { get; set; }
    public List<string> OutputFiles { get; set; } = new();
    public Dictionary<string, object?> Data { get; set; } = new();
    /// <summary>
    /// 气泡停留毫秒数，0 表示用默认时长。
    /// 聊天回复比执行提示长得多，按默认 4.2 秒刚读完就没了，得让工具自己定停留时间。
    /// </summary>
    public int DisplayMs { get; set; }

    public static ToolResult Ok(string message, List<string>? outputs = null, Dictionary<string, object?>? data = null) =>
        new() { Success = true, Message = message, OutputFiles = outputs ?? new(), Data = data ?? new() };

    public static ToolResult Fail(string error, string message = "") =>
        new() { Success = false, Message = message, Error = error };

    /// <summary>
    /// 失败时该给用户看的那句话，Message 优先。两条书写约定并存：
    /// <see cref="Fail"/> 把文本塞进 Error，而带结构化错误码的失败（AMBIGUOUS / VERIFY_FAILED /
    /// APP_NOT_FOUND）把人类文案放 Message、码放 Error。只取 Error 就会把「AMBIGUOUS」这种机器码
    /// 端给用户，候选列表整段丢失（真实事故：网易云播放失败只回了三个字母，用户只知道"坏了"）。
    /// 错误码请另走 <see cref="Error"/> 记日志。
    /// </summary>
    public string FailureText() =>
        !string.IsNullOrWhiteSpace(Message) ? Message
        : !string.IsNullOrWhiteSpace(Error) ? Error
        : "执行失败，没有任何输出信息。";
}

/// <summary>Task Router 的输出：一个可执行的工具调用。</summary>
public sealed class ParsedIntent
{
    public string ToolId { get; set; } = "";
    public Dictionary<string, object?> Parameters { get; set; } = new();
    /// <summary>执行前展示给用户的简短确认语，例如「准备压缩桌面上的 xx.mp4，目标约 50MB」。</summary>
    public string Say { get; set; } = "";
    /// <summary>-1 表示使用当前 TargetContext；>=0 表示 targets 的下标。</summary>
    public int TargetIndex { get; set; } = -1;
    public double Confidence { get; set; } = 0.9;
    /// <summary>rules / llm。</summary>
    public string Source { get; set; } = "rules";
    public bool NeedsConfirm { get; set; }
}
