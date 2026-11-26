using System.Text.Json;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 通用 UI Automation 工具集：ui.inspect / ui.find / ui.click / ui.type / ui.select /
/// ui.scroll / ui.hotkey / ui.wait / ui.verify。
/// 定位参数：app（应用名）或目标窗口（叶片）；查询条件 name/name_contains/control_type/
/// automation_id/class_name/value_contains。候选不唯一时停止并请求用户选择。
/// </summary>
public static class UiToolHelpers
{
    /// <summary>解析目标窗口：优先目标 hwnd，其次 app 参数 → 运行实例主窗口。</summary>
    public static (long Hwnd, string? Error) ResolveWindow(ToolRequest r, ToolServices services)
    {
        var hwnd = r.Targets.FirstOrDefault(t => t.Hwnd != 0)?.Hwnd ?? 0;
        if (hwnd != 0) return (hwnd, null);
        var (desc, err) = AppToolHelpers.ResolveDescriptor(r, services);
        if (desc is null) return (0, err);
        var match = services.AppResolver?.FindRunning(desc);
        if (match is null || !match.Found)
            return (0, match?.Message ?? $"未找到正在运行的 {desc.DisplayName}。");
        var hwnd2 = AppToolHelpers.PickBestWindow(services, match.Instances);
        return hwnd2 == 0 ? (0, $"{desc.DisplayName} 没有可见窗口。") : (hwnd2, null);
    }

    public static UiElementQuery ParseQuery(ToolRequest r)
    {
        string? S(string k) => r.GetParam<string?>(k, null);
        var q = new UiElementQuery
        {
            Name = S("name"),
            NameContains = S("name_contains") ?? S("text"),
            ControlType = S("control_type"),
            AutomationId = S("automation_id"),
            ClassName = S("class_name"),
            ValueContains = S("value_contains"),
            RequireEnabled = r.GetParam("require_enabled", false),
            MaxResults = Math.Clamp(r.GetParam("max_results", 10), 1, 100),
        };
        return q;
    }

    public static string Describe(UiElementInfo e) =>
        $"[{e.ControlType}]「{(string.IsNullOrEmpty(e.Name) ? "-" : e.Name)}」{(string.IsNullOrEmpty(e.AutomationId) ? "" : $"id={e.AutomationId} ")}bounds={e.Bounds}";
}

public sealed class UiInspectTool : QiangToolBase
{
    public UiInspectTool(ToolServices s) : base(s) { }
    public override string Id => "ui.inspect";
    public override string Name => "读取界面控件";
    public override string Description => "导出应用窗口的控件树（有界），用于了解界面结构。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var q = Services.UiQuery;
        if (q is null) return Task.FromResult(NeedPlatform("UI Automation 服务"));
        var (hwnd, err) = UiToolHelpers.ResolveWindow(r, Services);
        if (err is not null) return Task.FromResult(ToolResult.Fail(err));
        var nodes = q.Inspect(hwnd, Math.Clamp(r.GetParam("max_nodes", 120), 1, 400));
        return Task.FromResult(new ToolResult
        {
            Success = true,
            Message = nodes.Count == 0
                ? "没有读到任何控件（该应用可能自绘界面，只能用视觉/OCR 兜底）。"
                : $"读取到 {nodes.Count} 个控件：\n" + string.Join("\n", nodes.Take(30).Select(UiToolHelpers.Describe)),
            Data = new() { ["hwnd"] = hwnd, ["count"] = nodes.Count, ["nodes"] = nodes },
        });
    }
}

public sealed class UiFindTool : QiangToolBase
{
    public UiFindTool(ToolServices s) : base(s) { }
    public override string Id => "ui.find";
    public override string Name => "查找控件";
    public override string Description => "按名称/类型/AutomationId/类名查找窗口内控件，返回全部候选。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var q = Services.UiQuery;
        if (q is null) return Task.FromResult(NeedPlatform("UI Automation 服务"));
        var (hwnd, err) = UiToolHelpers.ResolveWindow(r, Services);
        if (err is not null) return Task.FromResult(ToolResult.Fail(err));
        var query = UiToolHelpers.ParseQuery(r);
        var hits = q.FindElements(hwnd, query);
        return Task.FromResult(new ToolResult
        {
            Success = hits.Count > 0,
            Message = hits.Count == 0
                ? "没有找到匹配的控件。"
                : $"找到 {hits.Count} 个控件：\n" + string.Join("\n", hits.Take(10).Select(UiToolHelpers.Describe)),
            Error = hits.Count == 0 ? "ELEMENT_NOT_FOUND：没有找到匹配的控件。" : null,
            Data = new() { ["hwnd"] = hwnd, ["candidates"] = hits },
        });
    }
}

/// <summary>ui.click / ui.type / ui.select 共用骨架：查找 → 唯一性 → 执行 →（可选）验证。</summary>
public abstract class UiActionToolBase : QiangToolBase
{
    protected UiActionToolBase(ToolServices s, string id, string name, string description, RiskLevel risk) : base(s)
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

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var q = Services.UiQuery;
        if (q is null) return Task.FromResult(NeedPlatform("UI Automation 服务"));
        var (hwnd, err) = UiToolHelpers.ResolveWindow(r, Services);
        if (err is not null) return Task.FromResult(ToolResult.Fail(err));

        var query = UiToolHelpers.ParseQuery(r);
        var hits = q.FindElements(hwnd, query);
        if (hits.Count == 0)
            return Task.FromResult(UiFail("ELEMENT_NOT_FOUND", "没有找到匹配的控件（可先 ui.inspect 了解界面结构）。"));

        var index = r.GetParam("index", 0);
        if (hits.Count > 1 && !r.Parameters.ContainsKey("index"))
            return Task.FromResult(UiFail("AMBIGUOUS",
                $"找到 {hits.Count} 个匹配控件，不唯一。请补充 index 或更精确的名称/ID：\n"
                + string.Join("\n", hits.Take(10).Select((h, i) => $"{i}: {UiToolHelpers.Describe(h)}"))));

        var target = hits[Math.Clamp(index, 0, hits.Count - 1)];
        Services.WindowManager?.Activate(hwnd); // 写入/点击前确保前台，防止打进别的窗口
        Thread.Sleep(250);

        ToolResult result;
        switch (Id)
        {
            case "ui.click":
                result = q.ClickUiElement(hwnd, target)
                    ? ToolResult.Ok($"已点击 {UiToolHelpers.Describe(target)}。", [], new() { ["clicked"] = target })
                    : UiFail("CLICK_FAILED", "点击失败（控件不可用或已失效）。");
                break;
            case "ui.type":
                var text = r.GetParam("text", "") ?? "";
                if (text.Length == 0) return Task.FromResult(UiFail("MISSING_TEXT", "缺少 text 参数。"));
                result = q.TypeInto(hwnd, target, text)
                    ? ToolResult.Ok($"已向 {UiToolHelpers.Describe(target)} 写入 {text.Length} 个字符。")
                    : UiFail("TYPE_FAILED", "输入失败（控件可能只读）。");
                break;
            case "ui.select":
                var item = r.GetParam<string?>("item", null);
                result = q.SelectUiItem(hwnd, target, item)
                    ? ToolResult.Ok($"已选择 {UiToolHelpers.Describe(target)}{(item is null ? "" : $" 的「{item}」")}。")
                    : UiFail("SELECT_FAILED", "选择失败（控件不支持选择或条目不存在）。");
                break;
            default:
                return Task.FromResult(UiFail("UNKNOWN_ACTION", "未知动作。"));
        }

        // 操作后验证：verify_value_contains 参数存在时读回控件值核对
        if (result.Success && r.GetParam<string?>("verify_value_contains", null) is { Length: > 0 } expect)
        {
            Thread.Sleep(200);
            var value = q.GetUiValue(hwnd, target) ?? "";
            if (!value.Contains(expect, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(UiFail("VERIFY_FAILED",
                    $"操作已执行，但控件值校验未通过：期望包含「{expect}」，实际「{(value.Length > 80 ? value[..80] + "…" : value)}」。"));
        }
        return Task.FromResult(result);
    }

    private static ToolResult UiFail(string code, string message) => new()
    {
        Success = false,
        Error = $"{code}: {message}",
        Message = message,
        Data = new() { ["error_code"] = code },
    };
}

public sealed class UiClickTool(ToolServices s) : UiActionToolBase(s, "ui.click", "点击控件", "按条件查找控件并点击（Invoke 优先，回退坐标）。候选不唯一时停止。", RiskLevel.Medium) { }
public sealed class UiTypeTool(ToolServices s) : UiActionToolBase(s, "ui.type", "输入文字", "按条件查找输入控件并写入文字（ValuePattern 优先）。写入前会激活目标窗口。", RiskLevel.Medium) { }
public sealed class UiSelectTool(ToolServices s) : UiActionToolBase(s, "ui.select", "选择条目", "在组合框/列表中选择条目（item 参数）。候选不唯一时停止。", RiskLevel.Medium) { }

public sealed class UiScrollTool : QiangToolBase
{
    public UiScrollTool(ToolServices s) : base(s) { }
    public override string Id => "ui.scroll";
    public override string Name => "滚动界面";
    public override string Description => "在应用窗口（或指定控件）位置滚动。direction=up/down，amount=格数。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var input = Services.Input;
        if (input is null) return Task.FromResult(NeedPlatform("输入服务"));
        var (hwnd, err) = UiToolHelpers.ResolveWindow(r, Services);
        if (err is not null) return Task.FromResult(ToolResult.Fail(err));
        var rect = Services.Capture?.GetWindowRect(hwnd) ?? default;
        if (rect.IsEmpty) return Task.FromResult(ToolResult.Fail("无法获取窗口位置。"));
        var direction = (r.GetParam("direction", "down") ?? "down").ToLowerInvariant();
        var amount = Math.Clamp(r.GetParam("amount", 5), 1, 20);
        input.Scroll(rect.X + rect.Width / 2, rect.Y + rect.Height / 2, direction == "up" ? amount * 120 : -amount * 120);
        return Task.FromResult(ToolResult.Ok($"已向下滚动 {amount} 格。".Replace("向下", direction == "up" ? "向上" : "向下")));
    }
}

public sealed class UiHotkeyTool : QiangToolBase
{
    public UiHotkeyTool(ToolServices s) : base(s) { }
    public override string Id => "ui.hotkey";
    public override string Name => "发送快捷键";
    public override string Description => "向指定应用窗口发送组合键（先激活窗口）。combo 如 ctrl+f / enter。";
    public override RiskLevel Risk => RiskLevel.Medium;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var input = Services.Input;
        if (input is null) return Task.FromResult(NeedPlatform("输入服务"));
        var combo = r.GetParam<string?>("combo", null) ?? r.GetParam<string?>("key", null);
        if (string.IsNullOrWhiteSpace(combo)) return Task.FromResult(ToolResult.Fail("缺少 combo 参数（如 ctrl+f）。"));
        var (hwnd, err) = UiToolHelpers.ResolveWindow(r, Services);
        if (err is not null) return Task.FromResult(ToolResult.Fail(err));
        Services.WindowManager?.Activate(hwnd);
        Thread.Sleep(250);
        try
        {
            input.SendHotkey(combo!);
            return Task.FromResult(ToolResult.Ok($"已向目标窗口发送 {combo}。"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ToolResult.Fail($"快捷键发送失败：{ex.Message}"));
        }
    }
}

public sealed class UiWaitTool : QiangToolBase
{
    public UiWaitTool(ToolServices s) : base(s) { }
    public override string Id => "ui.wait";
    public override string Name => "等待控件出现";
    public override string Description => "轮询等待匹配控件出现（默认最多 10 秒），配合动态界面使用。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var q = Services.UiQuery;
        if (q is null) return NeedPlatform("UI Automation 服务");
        var (hwnd, err) = UiToolHelpers.ResolveWindow(r, Services);
        if (err is not null) return ToolResult.Fail(err);
        var query = UiToolHelpers.ParseQuery(r);
        var timeoutMs = Math.Clamp(r.GetParam("timeout_ms", 10000), 500, 60000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            var hits = q.FindElements(hwnd, query);
            if (hits.Count > 0)
                return ToolResult.Ok($"控件已出现（等待 {sw.ElapsedMilliseconds}ms）：{UiToolHelpers.Describe(hits[0])}。", [], new() { ["candidates"] = hits });
            await Task.Delay(400, ct);
        }
        return new ToolResult
        {
            Success = false,
            Error = "WAIT_TIMEOUT",
            Message = $"等待 {timeoutMs}ms 后控件仍未出现。",
            Data = new() { ["error_code"] = "WAIT_TIMEOUT", ["can_retry"] = true },
        };
    }
}

public sealed class UiVerifyTool : QiangToolBase
{
    public UiVerifyTool(ToolServices s) : base(s) { }
    public override string Id => "ui.verify";
    public override string Name => "验证界面状态";
    public override string Description => "验证控件存在/值包含期望文本，或窗口标题包含期望文本。返回客观校验结果。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var q = Services.UiQuery;
        if (q is null) return Task.FromResult(NeedPlatform("UI Automation 服务"));
        var expected = r.GetParam<string?>("expected", null);
        var type = (r.GetParam("type", "ui_exists") ?? "ui_exists").ToLowerInvariant();

        if (type is "window_title_contains")
        {
            if (expected is null) return Task.FromResult(ToolResult.Fail("缺少 expected 参数。"));
            var (hwnd1, err1) = UiToolHelpers.ResolveWindow(r, Services);
            if (err1 is not null) return Task.FromResult(new ToolResult { Success = false, Error = "VERIFY_FAILED", Message = err1 });
            var title = Services.WindowManager?.GetWindow(hwnd1)?.WindowTitle ?? "";
            return Task.FromResult(title.Contains(expected, StringComparison.OrdinalIgnoreCase)
                ? ToolResult.Ok($"验证通过：窗口标题「{title}」包含「{expected}」。")
                : new ToolResult { Success = false, Error = "VERIFY_FAILED", Message = $"验证未通过：窗口标题「{title}」不包含「{expected}」。", Data = new() { ["error_code"] = "VERIFY_FAILED" } });
        }

        var (hwnd, err) = UiToolHelpers.ResolveWindow(r, Services);
        if (err is not null) return Task.FromResult(new ToolResult { Success = false, Error = "VERIFY_FAILED", Message = err });
        var query = UiToolHelpers.ParseQuery(r);
        var hits = q.FindElements(hwnd, query);
        if (hits.Count == 0)
            return Task.FromResult(new ToolResult { Success = false, Error = "VERIFY_FAILED", Message = "验证未通过：控件不存在。", Data = new() { ["error_code"] = "VERIFY_FAILED" } });
        if (type == "ui_value_contains")
        {
            if (expected is null) return Task.FromResult(ToolResult.Fail("缺少 expected 参数。"));
            var value = q.GetUiValue(hwnd, hits[0]) ?? "";
            return Task.FromResult(value.Contains(expected, StringComparison.OrdinalIgnoreCase)
                ? ToolResult.Ok($"验证通过：控件值包含「{expected}」。")
                : new ToolResult { Success = false, Error = "VERIFY_FAILED", Message = $"验证未通过：控件值「{(value.Length > 60 ? value[..60] + "…" : value)}」不包含「{expected}」。", Data = new() { ["error_code"] = "VERIFY_FAILED" } });
        }
        return Task.FromResult(ToolResult.Ok($"验证通过：控件存在（{UiToolHelpers.Describe(hits[0])}）。"));
    }
}
