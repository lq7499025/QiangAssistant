using System.Text.Json;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 抖音网页版只读 Skill：douyin.open / douyin.search / douyin.play / douyin.verify_playing。
/// 全部走 AI 浏览器的 snapshot/ref（DOM 优先），只看不写。
/// 明确不实现：发布、删除、点赞、评论、关注、上传（工具层不注册，代码层隔离）。
/// 不调用私有接口，不绕过验证码/风控；遇到验证环境由 browser.verify 暴露并诚实报错。
/// </summary>
public static class DouyinFlow
{
    public const string BaseUrl = "https://www.douyin.com";

    /// <summary>当前是否真的在抖音站点上。名字承诺了抖音的动作，必须先人在抖音再做。</summary>
    public static bool IsDouyin(string? url) =>
        (url ?? "").Contains("douyin.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>从快照节点里挑出搜索框（searchbox/textbox 且 name 含「搜索」）。</summary>
    public static Dictionary<string, object?>? FindSearchBox(Dictionary<string, object?> snapshot)
    {
        var nodes = Nodes(snapshot);
        foreach (var n in nodes)
        {
            var role = n.GetValueOrDefault("role")?.ToString() ?? "";
            var name = n.GetValueOrDefault("name")?.ToString() ?? "";
            if ((role is "searchbox" || role is "textbox") &&
                (name.Contains("搜索", StringComparison.OrdinalIgnoreCase) || name.Length == 0))
                return n;
        }
        return nodes.FirstOrDefault(n => (n.GetValueOrDefault("role")?.ToString()) is "searchbox");
    }

    /// <summary>从快照里挑视频候选（href 含 /video/ 的 link）。</summary>
    public static List<Dictionary<string, object?>> FindVideos(Dictionary<string, object?> snapshot)
    {
        return Nodes(snapshot)
            .Where(n => (n.GetValueOrDefault("href")?.ToString() ?? "").Contains("/video/", StringComparison.OrdinalIgnoreCase))
            .GroupBy(n => n.GetValueOrDefault("href")?.ToString())
            .Select(g => g.First())
            .Take(10)
            .ToList();
    }

    public static List<Dictionary<string, object?>> Nodes(Dictionary<string, object?> snapshot)
    {
        var hits = new List<Dictionary<string, object?>>();
        if (snapshot.TryGetValue("nodes", out var n) && n is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
            foreach (var el in arr.EnumerateArray())
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(el.GetRawText(), Json.Compact);
                if (d is not null) hits.Add(d);
            }
        return hits;
    }
}

public abstract class DouyinToolBase : QiangToolBase
{
    protected DouyinToolBase(ToolServices s, string id, string name, string description, RiskLevel risk) : base(s)
    {
        Id = id; Name = name; Description = description; Risk = risk;
    }
    public override string Id { get; }
    public override string Name { get; }
    public override string Description { get; }
    public override RiskLevel Risk { get; }

    protected ToolResult AgentFail(Dictionary<string, object?>? resp, string what)
    {
        if (resp is null) return ToolResult.Fail($"{what}失败：内置 AI 组件无响应。请重启强哥小秘后再试。");
        if (resp.TryGetValue("error", out var e) && e is not null)
        {
            var code = e.ToString() ?? "";
            var msg = resp.TryGetValue("message", out var m) && m is not null ? m.ToString() : code;
            return new ToolResult
            {
                Success = false,
                Error = $"{code}: {msg}",
                Message = msg ?? code,
                Data = new() { ["error_code"] = code },
            };
        }
        return ToolResult.Fail($"{what}失败。");
    }

    protected Dictionary<string, object?>? Snapshot()
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return null;
        return agent.Post("browser/snapshot", new() { ["max_nodes"] = 400 }, 40);
    }

    protected static string UrlOf(Dictionary<string, object?> resp) =>
        resp.GetValueOrDefault("url")?.ToString() ?? "";
}

public sealed class DouyinOpenTool : DouyinToolBase
{
    public DouyinOpenTool(ToolServices s) : base(s, "douyin.open", "打开抖音网页版",
        "在 AI 浏览器打开抖音网页版并验证页面加载。只读浏览，不含任何发布类能力。", RiskLevel.Low) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要内置 AI 组件。请重启强哥小秘后再试。"));
        var resp = agent.Post("browser/open", new() { ["url"] = DouyinFlow.BaseUrl }, 60);
        if (resp is null || resp.ContainsKey("error")) return Task.FromResult(AgentFail(resp, "打开"));
        // 验证：URL 已到抖音域
        var url = UrlOf(resp);
        var ok = DouyinFlow.IsDouyin(url);
        return Task.FromResult(ok
            ? ToolResult.Ok($"已打开抖音网页版（{url}）。")
            : new ToolResult
            {
                Success = false,
                Error = "VERIFY_FAILED",
                Message = $"已导航，但当前地址不是抖音（{url}）。可能被重定向或需要验证，请人工查看。",
                Data = new() { ["error_code"] = "VERIFY_FAILED", ["url"] = url },
            });
    }
}

public sealed class DouyinSearchTool : DouyinToolBase
{
    public DouyinSearchTool(ToolServices s) : base(s, "douyin.search", "抖音搜索",
        "在抖音网页版搜索用户/视频，返回候选列表（不自动播放）。输入属于 MEDIUM 风险需确认。", RiskLevel.Medium) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return ToolResult.Fail("需要内置 AI 组件。请重启强哥小秘后再试。");
        var query = r.GetParam<string?>("query", null) ?? r.GetParam<string?>("keyword", null) ?? (r.UserText ?? "").Trim();
        if (string.IsNullOrWhiteSpace(query)) return ToolResult.Fail("缺少 query 参数（要搜的用户或视频）。");

        var snapshot = Snapshot();
        if (snapshot is null || snapshot.ContainsKey("error")) return AgentFail(snapshot, "快照");

        // 真实事故（2026-09-25）：浏览器停在博客园，这里拿到的是那个页面的搜索框，
        // 于是「罗永浩，播放他的最新视频」被打进了别人的搜索框。先确保人在抖音。
        if (!DouyinFlow.IsDouyin(UrlOf(snapshot!)))
        {
            var opened = agent.Post("browser/open", new() { ["url"] = DouyinFlow.BaseUrl }, 60);
            if (opened is null || opened.ContainsKey("error")) return AgentFail(opened, "打开抖音");
            if (!DouyinFlow.IsDouyin(UrlOf(opened)))
                return ToolResult.Fail($"已导航，但当前地址不是抖音（{UrlOf(opened)}），不在别人的站点上替你搜索。");
            await Task.Delay(2500, ct);   // 抖音首页要渲染一会儿才有搜索框
            snapshot = Snapshot();
            if (snapshot is null || snapshot.ContainsKey("error")) return AgentFail(snapshot, "快照");
        }

        var box = DouyinFlow.FindSearchBox(snapshot!);
        if (box is null)
            return ToolResult.Fail("页面上没找到搜索框（可能未登录/页面未加载完）。请确认浏览器已打开抖音首页后重试。");

        var snapshotId = snapshot!.GetValueOrDefault("snapshot_id")?.ToString();
        var fill = agent.Post("browser/fill_ref", new()
        {
            ["snapshot_id"] = snapshotId,
            ["ref"] = box.GetValueOrDefault("ref")?.ToString(),
            ["value"] = query,
            ["submit"] = true,
        }, 40);
        if (fill is null || fill.ContainsKey("error")) return AgentFail(fill, "输入搜索词");
        await Task.Delay(3500, ct); // 等结果渲染

        var snap2 = Snapshot();
        if (snap2 is null || snap2.ContainsKey("error")) return AgentFail(snap2, "结果快照");
        var videos = DouyinFlow.FindVideos(snap2!);
        if (videos.Count == 0)
            return ToolResult.Fail($"搜索「{query}」完成，但没有解析到视频候选（页面结构可能变化）。{TraceNote()}");
        return new ToolResult
        {
            Success = true,
            Message = $"搜索「{query}」得到 {videos.Count} 个视频候选：\n"
                    + string.Join("\n", videos.Take(8).Select((v, i) => $"{i + 1}. {v.GetValueOrDefault("ref")}: {(v.GetValueOrDefault("name") ?? v.GetValueOrDefault("text") ?? "")}")),
            Data = new()
            {
                ["candidates"] = videos,
                ["snapshot_id"] = snap2!.GetValueOrDefault("snapshot_id"),
            },
        };

        string TraceNote() => "\n提示：候选与引用号来自最后一次快照（90 秒有效），播放请对候选说「播放第 N 个」。";
    }
}

public sealed class DouyinPlayTool : DouyinToolBase
{
    public DouyinPlayTool(ToolServices s) : base(s, "douyin.play", "播放抖音视频",
        "点击搜索结果中的视频开始播放（默认唯一候选或用户指定 ref/序号），播放后验证。LOW 风险。", RiskLevel.Low) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要内置 AI 组件。请重启强哥小秘后再试。"));
        var snapshotId = r.GetParam<string?>("snapshot_id", null);
        var refr = r.GetParam<string?>("ref", null);
        if (string.IsNullOrWhiteSpace(snapshotId) || string.IsNullOrWhiteSpace(refr))
        {
            // 没给 ref：取上一步搜索结果的第一条？——不做。要求先 douyin.search 并选择候选。
            return Task.FromResult(ToolResult.Fail("缺少 snapshot_id / ref 参数。请先 douyin.search，从候选中选择后重试（不默认播放第一个）。"));
        }
        var click = agent.Post("browser/click_ref", new() { ["snapshot_id"] = snapshotId, ["ref"] = refr }, 40);
        if (click is null || click.ContainsKey("error")) return Task.FromResult(AgentFail(click, "点击候选"));
        Thread.Sleep(3000); // 等视频起播
        var verify = agent.Post("browser/verify", new() { ["video_playing"] = true }, 30);
        if (verify is null || verify.ContainsKey("error")) return Task.FromResult(AgentFail(verify, "播放验证"));
        var ok = Json.IsTrue(verify.GetValueOrDefault("ok"));
        var title = verify.TryGetValue("title", out var t) ? t?.ToString() : "";
        return Task.FromResult(ok
            ? ToolResult.Ok($"视频已开始播放（页面「{title}」）。")
            : new ToolResult
            {
                Success = false,
                Error = "NOT_PLAYING",
                Message = $"已点击候选 {refr}，但未检测到视频在播放（可能需要登录或点击了封面外区域）。请人工确认，或让我重试。",
                Data = new() { ["error_code"] = "NOT_PLAYING" },
            });
    }
}

public sealed class DouyinVerifyTool : DouyinToolBase
{
    public DouyinVerifyTool(ToolServices s) : base(s, "douyin.verify_playing", "验证抖音播放",
        "客观验证抖音网页版是否有视频在播放（video 元素 paused/ended/currentTime 三条件）。", RiskLevel.Low) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要内置 AI 组件。"));
        var verify = agent.Post("browser/verify", new() { ["video_playing"] = true }, 30);
        if (verify is null || verify.ContainsKey("error")) return Task.FromResult(AgentFail(verify, "验证"));
        var ok = Json.IsTrue(verify.GetValueOrDefault("ok"));
        var title = verify.TryGetValue("title", out var t) ? t?.ToString() : "";
        return Task.FromResult(new ToolResult
        {
            Success = ok,
            Error = ok ? null : "NOT_PLAYING",
            Message = ok ? $"有视频正在播放（页面「{title}」）。" : "当前没有视频在播放。",
            Data = new() { ["error_code"] = ok ? null : "NOT_PLAYING", ["checks"] = verify.GetValueOrDefault("checks") },
        });
    }
}
