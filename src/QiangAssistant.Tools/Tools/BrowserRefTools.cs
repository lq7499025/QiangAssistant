using System.Text.Json;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 浏览器快照/引用号工具集：browser.snapshot / browser.find / browser.click_ref /
/// browser.fill_ref / browser.scroll / browser.verify。
/// ref 由 Agent 服务（Playwright）签发，90 秒有效期；页面跳转/过期一律要求重新快照。
/// 保留原有截图/OCR/坐标点击与视觉兜底（vision.agent），本工具集只是把「网页结构化操作」补齐。
/// </summary>
public static class BrowserRefHelpers
{
    /// <summary>从快照响应解析 ref 记录；过期返回错误（C# 侧双重校验，可单测）。</summary>
    public static (string? Error, Dictionary<string, object?>? Node) CheckSnapshotFresh(
        Dictionary<string, object?>? snapshot, int nowUnixSeconds)
    {
        if (snapshot is null) return ("快照不可用（内置 AI 组件无响应）。", null);
        if (snapshot.TryGetValue("expires_at", out var exp) && exp is { } e
            && int.TryParse(e.ToString(), out var expiresAt) && expiresAt < nowUnixSeconds)
            return ("REF_EXPIRED: 快照已过期，请重新执行 browser.snapshot。", null);
        return (null, null);
    }

    /// <summary>在快照节点里按关键词找候选（name/text/href 匹配）。</summary>
    public static List<Dictionary<string, object?>> FindNodes(Dictionary<string, object?> snapshot, string keyword)
    {
        var hits = new List<Dictionary<string, object?>>();
        if (snapshot.TryGetValue("nodes", out var n) && n is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(el.GetRawText(), Json.Compact);
                if (d is null) continue;
                var name = d.GetValueOrDefault("name")?.ToString() ?? "";
                var text = d.GetValueOrDefault("text")?.ToString() ?? "";
                var href = d.GetValueOrDefault("href")?.ToString() ?? "";
                if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                    || text.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                    || href.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    hits.Add(d);
            }
        }
        return hits;
    }
}

public abstract class BrowserRefToolBase : QiangToolBase
{
    protected BrowserRefToolBase(ToolServices s, string id, string name, string description, RiskLevel risk) : base(s)
    {
        Id = id;
        Name = name;
        Description = description;
        Risk = risk;
    }
    public override string Id { get; }
    public override string Name { get; }
    public override string Description { get; }
    public override RiskLevel Risk { get; }

    protected ToolResult AgentFail(Dictionary<string, object?>? resp, string what)
    {
        if (resp is null) return ToolResult.Fail($"浏览器操作失败：本机未安装浏览器内核，安装版暂不支持该功能。");
        if (resp.TryGetValue("error", out var e) && e is not null)
        {
            var code = e.ToString() ?? "";
            var msg = resp.TryGetValue("message", out var m) && m is not null ? m.ToString() : code;
            // 不可逆动作被拦是**预期结局**，不是故障：单独给 error_code，路由层才不会当成可重试错误再撞一次
            if (code == "IRREVERSIBLE_ACTION_BLOCKED")
                return new ToolResult
                {
                    Success = false,
                    Error = $"{code}: {msg}",
                    Message = msg ?? code,
                    Data = new() { ["error_code"] = code },
                };
            return new ToolResult
            {
                Success = false,
                Error = $"{code}: {msg}",
                Message = msg ?? code,
                Data = new() { ["error_code"] = code.StartsWith("REF") || code == "PAGE_CHANGED" ? code : "BROWSER_ERROR" },
            };
        }
        return ToolResult.Fail($"{what}失败（浏览器返回异常）。");
    }
}

/// <summary>对 AI 浏览器当前页生成结构化快照（元素 + 引用号，90 秒有效）。</summary>
public sealed class BrowserSnapshotTool : BrowserRefToolBase
{
    public BrowserSnapshotTool(ToolServices s) : base(s, "browser.snapshot", "网页快照",
        "给 AI 浏览器当前页生成可点击元素清单（引用号），后续 click_ref/fill_ref 用 ref 定位，不猜坐标。", RiskLevel.Low) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要浏览器自动化组件。本机未安装浏览器内核，安装版暂不支持该功能。"));
        var resp = agent.Post("browser/snapshot", new()
        {
            ["max_nodes"] = Math.Clamp(r.GetParam("max_nodes", 300), 50, 600),
        }, 30);
        if (resp is null || resp.ContainsKey("error"))
            return Task.FromResult(AgentFail(resp, "快照"));
        var count = resp.TryGetValue("node_count", out var n) ? n?.ToString() : "?";
        var url = resp.TryGetValue("url", out var u) ? u?.ToString() : "";
        var expires = resp.TryGetValue("expires_at", out var ex) ? ex?.ToString() : "";
        var lines = new List<string>();
        if (resp.TryGetValue("nodes", out var nodesObj) && nodesObj is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray().Take(25))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(el.GetRawText(), Json.Compact);
                if (d is null) continue;
                lines.Add($"{d.GetValueOrDefault("ref")}: [{d.GetValueOrDefault("role")}]「{(d.GetValueOrDefault("name") ?? "")}」{(d.GetValueOrDefault("href") is { } h ? $"→ {Trunc(h.ToString(), 40)}" : "")}");
            }
        }
        return Task.FromResult(new ToolResult
        {
            Success = true,
            Message = $"快照完成：{count} 个元素 @ {url}\n（ref 有效期至 unix {expires}，过期需重新快照）\n" + string.Join("\n", lines),
            Data = new() { ["snapshot"] = resp },
        });
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}

/// <summary>在快照中按关键词查找元素（返回候选 ref，不执行动作）。</summary>
public sealed class BrowserFindTool : BrowserRefToolBase
{
    public BrowserFindTool(ToolServices s) : base(s, "browser.find", "查找网页元素",
        "在最近一次网页快照里按关键词查找元素，返回候选引用号。没有快照时自动先拍。", RiskLevel.Low) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var keyword = r.GetParam<string?>("keyword", null) ?? r.GetParam<string?>("text", null);
        if (string.IsNullOrWhiteSpace(keyword)) return ToolResult.Fail("缺少 keyword 参数。");
        // 只认调用方当场给出的快照字典。以前还会用 snapshot_id 去 GET browser/snapshot，
        // 但 agent 那边只注册了 POST（真实踩坑：405 的错误体被当成快照，于是永远报「快照里没有找到」）。
        var snapshot = r.Parameters.TryGetValue("snapshot", out var snap) && snap is Dictionary<string, object?> sd
            ? sd
            : null;
        if (snapshot is null)
        {
            // 没有现成快照 → 现拍一张再找
            var snapTool = new BrowserSnapshotTool(Services);
            var snapResult = await snapTool.ExecuteAsync(new ToolRequest { ToolId = "browser.snapshot" }, progress, ct);
            if (!snapResult.Success) return snapResult;
            snapshot = snapResult.Data.TryGetValue("snapshot", out var s2) && s2 is Dictionary<string, object?> s3 ? s3 : null;
        }
        if (snapshot is null) return ToolResult.Fail("无法获得快照。");
        var hits = BrowserRefHelpers.FindNodes(snapshot, keyword!);
        return new ToolResult
        {
            Success = hits.Count > 0,
            Error = hits.Count == 0 ? "ELEMENT_NOT_FOUND" : null,
            Message = hits.Count == 0
                ? $"快照里没有找到含「{keyword}」的元素。"
                : $"找到 {hits.Count} 个候选：\n" + string.Join("\n", hits.Take(10).Select(h =>
                    $"{h.GetValueOrDefault("ref")}: [{h.GetValueOrDefault("role")}]「{h.GetValueOrDefault("name")}」")),
            Data = new() { ["candidates"] = hits, ["snapshot_id"] = snapshot.GetValueOrDefault("snapshot_id") },
        };
    }
}

public sealed class BrowserClickRefTool : BrowserRefToolBase
{
    public BrowserClickRefTool(ToolServices s) : base(s, "browser.click_ref", "按引用号点击",
        "点击快照里的元素（需 snapshot_id + ref）。快照过期或页面跳转时明确报错要求重新快照。", RiskLevel.Medium) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要浏览器自动化组件。本机未安装浏览器内核，安装版暂不支持该功能。"));
        var snapshotId = r.GetParam<string?>("snapshot_id", null);
        var refr = r.GetParam<string?>("ref", null);
        if (string.IsNullOrWhiteSpace(snapshotId) || string.IsNullOrWhiteSpace(refr))
            return Task.FromResult(ToolResult.Fail("缺少 snapshot_id / ref 参数（先 browser.snapshot）。"));
        var resp = agent.Post("browser/click_ref", new() { ["snapshot_id"] = snapshotId, ["ref"] = refr }, 30);
        if (resp is null || resp.ContainsKey("error")) return Task.FromResult(AgentFail(resp, "点击"));
        var url = resp.TryGetValue("url", out var u) ? u?.ToString() : "";
        return Task.FromResult(ToolResult.Ok($"已点击 {refr}，当前页面 {url}。"));
    }
}

public sealed class BrowserFillRefTool : BrowserRefToolBase
{
    public BrowserFillRefTool(ToolServices s) : base(s, "browser.fill_ref", "按引用号输入",
        "向快照里的输入框填文字（可 submit=true 回车提交）。快照过期或页面跳转时明确报错。", RiskLevel.Medium) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要浏览器自动化组件。本机未安装浏览器内核，安装版暂不支持该功能。"));
        var snapshotId = r.GetParam<string?>("snapshot_id", null);
        var refr = r.GetParam<string?>("ref", null);
        var value = r.GetParam("text", "") ?? r.GetParam("value", "") ?? "";
        if (string.IsNullOrWhiteSpace(snapshotId) || string.IsNullOrWhiteSpace(refr))
            return Task.FromResult(ToolResult.Fail("缺少 snapshot_id / ref 参数（先 browser.snapshot）。"));
        var resp = agent.Post("browser/fill_ref", new()
        {
            ["snapshot_id"] = snapshotId,
            ["ref"] = refr,
            ["value"] = value,
            ["submit"] = r.GetParam("submit", false),
        }, 30);
        if (resp is null || resp.ContainsKey("error")) return Task.FromResult(AgentFail(resp, "输入"));
        return Task.FromResult(ToolResult.Ok($"已向 {refr} 写入 {value.Length} 个字符{(r.GetParam("submit", false) ? "并回车提交" : "")}。"));
    }
}

public sealed class BrowserScrollTool : BrowserRefToolBase
{
    public BrowserScrollTool(ToolServices s) : base(s, "browser.scroll", "滚动网页",
        "在 AI 浏览器当前页滚动（direction=up/down，amount=格数）。", RiskLevel.Low) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要浏览器自动化组件。本机未安装浏览器内核，安装版暂不支持该功能。"));
        var direction = (r.GetParam("direction", "down") ?? "down").ToLowerInvariant();
        var amount = Math.Clamp(r.GetParam("amount", 5), 1, 30);
        var delta = (direction == "up" ? amount : -amount) * 120;
        var resp = agent.Post("browser/scroll", new() { ["value"] = delta.ToString() }, 20);
        if (resp is null || resp.ContainsKey("error")) return Task.FromResult(AgentFail(resp, "滚动"));
        return Task.FromResult(ToolResult.Ok($"已向{(direction == "up" ? "上" : "下")}滚动 {amount} 格。"));
    }
}

public sealed class BrowserVerifyTool : BrowserRefToolBase
{
    public BrowserVerifyTool(ToolServices s) : base(s, "browser.verify", "验证网页状态",
        "验证 AI 浏览器当前页：正文包含文本 / URL 包含 / 元素存在 / 视频正在播放。返回客观校验结果。", RiskLevel.Low) { }

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return Task.FromResult(ToolResult.Fail("需要浏览器自动化组件。本机未安装浏览器内核，安装版暂不支持该功能。"));
        var payload = new Dictionary<string, object?>();
            if (r.GetParam<string?>("text", null) is { } t) payload["text"] = t;
        if (r.GetParam<string?>("url_contains", null) is { } u) payload["url_contains"] = u;
        if (r.GetParam<string?>("selector", null) is { } sel) payload["selector"] = sel;
        if (r.Parameters.TryGetValue("video_playing", out var vp)) payload["video_playing"] = vp is true or "true";
        if (payload.Count == 0) return Task.FromResult(ToolResult.Fail("缺少验证条件（text / url_contains / selector / video_playing）。"));
        var resp = agent.Post("browser/verify", payload, 30);
        if (resp is null || resp.ContainsKey("error")) return Task.FromResult(AgentFail(resp, "验证"));
        var ok = Json.IsTrue(resp.GetValueOrDefault("ok"));
        var details = resp.TryGetValue("checks", out var c) && c is JsonElement ce ? JsonSerializer.Serialize(ce, Json.Compact) : "";
        return Task.FromResult(new ToolResult
        {
            Success = ok,
            Error = ok ? null : "VERIFY_FAILED",
            Message = (ok ? "验证通过：" : "验证未通过：") + details,
            Data = new() { ["error_code"] = ok ? null : "VERIFY_FAILED", ["checks"] = c },
        });
    }
}
