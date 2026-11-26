using System.Text;
using System.Text.Json;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 小秘的记忆：两层，都落盘，重启不丢。
/// 1) 会话历史 chat_history.jsonl —— 最近对话原文，重启后能接着聊（注入时仍只取最近若干轮）。
/// 2) 长期记忆 longterm.md —— 每轮对话后异步提炼「值得记住的事」，下次对话注入人设；
///    纯文本 Markdown，强哥可以直接打开看、直接改。
/// 任何记忆读写失败都不能影响对话本身：全部 try/catch 静默降级。
/// </summary>
public static class AssistantMemory
{
    private static readonly object Gate = new();
    private static List<(string Role, string Content)>? _history; // 懒加载，null=尚未从盘上读
    private static string? _factsCache;
    private static DateTime _factsLoadedAt = DateTime.MinValue;

    public static string MemoryDir => Path.Combine(Paths.AppDataDir, "memory");
    public static string ChatHistoryFile => Path.Combine(MemoryDir, "chat_history.jsonl");
    public static string FactsFile => Path.Combine(MemoryDir, "longterm.md");

    /// <summary>落盘保留的最大轮数（一问一答算一轮）。注入模型时另由 ChatTool 截取。</summary>
    public const int MaxStoredTurns = 40;
    /// <summary>长期记忆文本上限（字符），超出裁掉最旧的行。</summary>
    private const int MaxFactsChars = 4000;

    /// <summary>读取会话历史（首次从盘上加载，之后走缓存）。文件损坏时从头开始，不抛异常。</summary>
    public static List<(string Role, string Content)> LoadHistory()
    {
        lock (Gate)
        {
            if (_history is not null) return _history;
            _history = new List<(string Role, string Content)>();
            try
            {
                if (File.Exists(ChatHistoryFile))
                {
                    foreach (var line in File.ReadLines(ChatHistoryFile))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        using var doc = JsonDocument.Parse(line);
                        var role = doc.RootElement.GetProperty("role").GetString();
                        var content = doc.RootElement.GetProperty("content").GetString();
                        if (role is "user" or "assistant" && !string.IsNullOrWhiteSpace(content))
                            _history.Add((role, content!));
                    }
                }
            }
            catch
            {
                _history = new List<(string Role, string Content)>(); // 记忆文件坏了就从零开始，别堵死对话
            }
            return _history;
        }
    }

    /// <summary>一轮对话结束，追加并整份重写落盘。</summary>
    public static void AppendHistory(string userText, string reply)
    {
        List<(string Role, string Content)> snapshot;
        lock (Gate)
        {
            var h = LoadHistory();
            h.Add(("user", userText));
            h.Add(("assistant", reply));
            while (h.Count > MaxStoredTurns * 2) h.RemoveAt(0);
            snapshot = h.ToList();
        }
        try
        {
            Directory.CreateDirectory(MemoryDir);
            var sb = new StringBuilder();
            foreach (var (role, content) in snapshot)
                sb.AppendLine(JsonSerializer.Serialize(new Dictionary<string, string> { ["role"] = role, ["content"] = content }));
            File.WriteAllText(ChatHistoryFile, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // 写盘失败不影响本轮对话
        }
    }

    /// <summary>当前长期记忆文本（注入人设用）。30 秒内重复调用走缓存，提炼线程写入后靠过期刷新。</summary>
    public static string Facts()
    {
        lock (Gate)
        {
            if (_factsCache is not null && DateTime.UtcNow - _factsLoadedAt < TimeSpan.FromSeconds(30))
                return _factsCache;
            try
            {
                _factsCache = File.Exists(FactsFile) ? File.ReadAllText(FactsFile, Encoding.UTF8) : "";
            }
            catch { _factsCache = ""; }
            _factsLoadedAt = DateTime.UtcNow;
            return _factsCache;
        }
    }

    /// <summary>供测试与提炼线程写入后主动失效缓存。</summary>
    public static void InvalidateFactsCache()
    {
        lock (Gate) { _factsCache = null; _factsLoadedAt = DateTime.MinValue; }
    }

    /// <summary>
    /// 对话结束后异步提炼长期记忆，不阻塞回复。llmCall 收提炼提示词、回模型文本（失败回 null）。
    /// </summary>
    public static void RefineAsync(string userText, string reply, Func<string, string?> llmCall, Action<string>? log = null)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var existing = Facts();
                var prompt = BuildRefinePrompt(existing, userText, reply);
                var output = llmCall(prompt);
                if (string.IsNullOrWhiteSpace(output)) return;
                var factText = output.Trim();
                if (factText.StartsWith("NONE", StringComparison.OrdinalIgnoreCase)) return;

                // 每行一条，砍掉空行与明显的模型废话，带日期落盘
                var lines = factText.Split('\n')
                    .Select(l => l.Trim().TrimStart('-', '•', '*').Trim())
                    .Where(l => l.Length > 2 && !l.StartsWith("```", StringComparison.Ordinal))
                    .Distinct()
                    .ToList();
                if (lines.Count == 0) return;

                lock (Gate)
                {
                    Directory.CreateDirectory(MemoryDir);
                    var stamp = DateTime.Now.ToString("MM-dd");
                    var added = string.Join(Environment.NewLine, lines.Select(l => $"- ({stamp}) {l}"));
                    var all = string.IsNullOrWhiteSpace(existing) ? added : existing.TrimEnd() + Environment.NewLine + added;
                    all = TrimOldest(all, MaxFactsChars);
                    File.WriteAllText(FactsFile, all, new UTF8Encoding(false));
                    InvalidateFactsCache();
                }
                log?.Invoke($"长期记忆已更新：+{lines.Count} 条");
            }
            catch (Exception ex)
            {
                log?.Invoke($"记忆提炼失败: {ex.Message}");
            }
        });
    }

    private static string BuildRefinePrompt(string existing, string userText, string reply)
    {
        var sb = new StringBuilder();
        sb.Append("""
            你在帮桌面助手「强哥小秘」维护长期记忆。根据下面这段和强哥的对话，判断有没有值得长期记住的新信息。
            值得记：强哥的身份背景、称呼偏好、在意的项目、交代过要做的事、时间节点、禁忌与习惯。
            不值得记：一次性闲聊（今天累不累、天气、客套）、上下文里已经能看出来的临时信息。
            规则：
            - 已有记忆里已有的内容不要重复。
            - 没有新信息就只输出 NONE，不要解释。
            - 有就每行一条、每条一句话、带具体细节；不要编号、不要加引号、不要多余说明。
            """);
        sb.AppendLine();
        sb.AppendLine("已有记忆：");
        sb.AppendLine(string.IsNullOrWhiteSpace(existing) ? "（还没有）" : existing);
        sb.AppendLine("本轮对话：");
        sb.AppendLine($"强哥：{userText}");
        sb.AppendLine($"小秘：{reply}");
        return sb.ToString();
    }

    /// <summary>超限时从最旧的行开始丢，保证总量不超过 maxChars。</summary>
    private static string TrimOldest(string text, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        var lines = text.Split('\n');
        var keep = new List<string>(lines);
        while (keep.Count > 0 && keep.Sum(l => l.Length + 1) > maxChars)
            keep.RemoveAt(0);
        return string.Join(Environment.NewLine, keep);
    }
}
