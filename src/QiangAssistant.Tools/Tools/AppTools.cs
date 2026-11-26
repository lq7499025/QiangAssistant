using System.IO;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 应用管理工具集：app.list / app.find / app.launch / app.activate / app.focus / app.window_state / app.close。
/// 识别综合 进程名+窗口标题+类名（ApplicationResolver）；失败返回结构化错误与候选，不允许盲目继续。
/// </summary>
public static class AppToolHelpers
{
    /// <summary>从请求解析应用描述：优先 app 参数，其次目标窗口的进程名。</summary>
    public static (ApplicationDescriptor? Descriptor, string? Error) ResolveDescriptor(ToolRequest r, ToolServices services)
    {
        var name = r.GetParam<string?>("app", null) ?? r.GetParam<string?>("application", null);
        if (!string.IsNullOrWhiteSpace(name))
        {
            var desc = services.AppResolver?.FindDescriptor(name);
            return desc is null
                ? (null, $"未知的应用「{name}」。可用应用：{string.Join("、", (services.AppResolver?.ListDescriptors() ?? []).Select(d => d.DisplayName))}。")
                : (desc, null);
        }
        var hwnd = r.Targets.FirstOrDefault(t => t.Hwnd != 0)?.Hwnd ?? 0;
        if (hwnd != 0)
        {
            var proc = services.WindowManager?.GetWindow(hwnd)?.ProcessName;
            var desc = proc is null ? null : services.AppResolver?.FindDescriptor(proc);
            return desc is null ? (null, "无法从目标窗口识别应用，请用 app 参数指定（如 app=\"微信\"）。") : (desc, null);
        }
        return (null, "缺少 app 参数（如 app=\"微信\"），或拖叶片选中应用窗口。");
    }

    /// <summary>
    /// 多窗口时挑最好的：按**可见面积**优先（主窗口大，残留登录窗/离屏最小化窗口小或为零——
    /// 真实事故：最小化窗口的 GetWindowRect 是 -32000 离屏坐标，OCR 对着桌面读了一堆无关文字）。
    /// </summary>
    public static long PickBestWindow(ToolServices services, IReadOnlyList<AppInstance> instances)
    {
        var wm = services.WindowManager;
        long Best() => instances.Where(w => w.Hwnd != 0)
            .Select(w =>
            {
                var b = wm?.GetBounds(w.Hwnd) ?? default;
                var area = (long)b.Width * b.Height;
                var sane = area > 50_000 && b.X > -20000; // 离屏最小化窗口面积虽大但坐标离谱
                return (w.Hwnd, area: sane ? area : 0, b);
            })
            .OrderByDescending(x => x.area)
            .Select(x => x.Hwnd)
            .FirstOrDefault();
        return Best();
    }

    /// <summary>等应用窗口出现（启动后轮询）。返回主窗口实例或 null。</summary>
    public static async Task<AppInstance?> WaitForWindow(ToolServices services, ApplicationDescriptor desc, int timeoutMs, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            var match = services.AppResolver?.FindRunning(desc);
            var inst = match?.Instances.FirstOrDefault(w => w.Hwnd != 0);
            if (inst is not null) return inst;
            await Task.Delay(400, ct);
        }
        return null;
    }

    public static ToolResult StructuredFail(string errorCode, string message, List<AppInstance>? candidates = null) =>
        new()
        {
            Success = false,
            Error = message,
            Message = message,
            Data = candidates is { Count: > 0 }
                ? new() { ["error_code"] = errorCode, ["candidates"] = candidates.Select(c => new Dictionary<string, object?>
                    {
                        ["app_id"] = c.AppId, ["process"] = c.ProcessName, ["pid"] = c.ProcessId,
                        ["hwnd"] = c.Hwnd, ["title"] = c.WindowTitle,
                    }).ToList() }
                : new() { ["error_code"] = errorCode, ["candidates"] = new List<object>() },
        };
}

public sealed class AppListTool : QiangToolBase
{
    public AppListTool(ToolServices s) : base(s) { }
    public override string Id => "app.list";
    public override string Name => "列出应用";
    public override string Description => "列出内置应用目录及各自的安装/运行状态。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var resolver = Services.AppResolver;
        if (resolver is null) return Task.FromResult(NeedPlatform("应用管理服务"));
        var rows = resolver.ListDescriptors().Select(d => new Dictionary<string, object?>
        {
            ["app_id"] = d.AppId,
            ["name"] = d.DisplayName,
            ["installed"] = resolver.IsInstalled(d),
            ["running"] = resolver.FindRunning(d).Found,
        }).ToList();
        var running = rows.Count(x => x.TryGetValue("running", out var v) && v is true);
        return Task.FromResult(new ToolResult
        {
            Success = true,
            Message = $"共 {rows.Count} 个应用，{running} 个正在运行。可用别名：微信/网易云/WPS/资源管理器/chrome/edge/记事本 等。",
            Data = new() { ["apps"] = rows },
        });
    }
}

public sealed class AppFindTool : QiangToolBase
{
    public AppFindTool(ToolServices s) : base(s) { }
    public override string Id => "app.find";
    public override string Name => "查找应用窗口";
    public override string Description => "按应用名查找正在运行的窗口，返回句柄/标题/进程。找不到时给出结构化错误。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (Services.AppResolver is null) return Task.FromResult(NeedPlatform("应用管理服务"));
        var (desc, err) = AppToolHelpers.ResolveDescriptor(r, Services);
        if (desc is null) return Task.FromResult(ToolResult.Fail(err ?? "缺少应用名。"));
        var match = Services.AppResolver.FindRunning(desc);
        return Task.FromResult(match.Found
            ? new ToolResult
            {
                Success = true,
                Message = $"找到 {match.Instances.Count} 个 {desc.DisplayName} 窗口："
                        + string.Join("；", match.Instances.Select(i => $"「{(string.IsNullOrEmpty(i.WindowTitle) ? i.ProcessName : i.WindowTitle)}」(hwnd={i.Hwnd})")),
                Data = new() { ["instances"] = match.Instances.Select(i => new Dictionary<string, object?>
                    { ["hwnd"] = i.Hwnd, ["title"] = i.WindowTitle, ["process"] = i.ProcessName, ["pid"] = i.ProcessId }).ToList() },
            }
            : AppToolHelpers.StructuredFail(match.ErrorCode ?? "APP_NOT_FOUND", match.Message));
    }
}

public sealed class AppLaunchTool : QiangToolBase
{
    public AppLaunchTool(ToolServices s) : base(s) { }
    public override string Id => "app.launch";
    public override string Name => "启动应用";
    public override string Description => "按应用目录启动应用并等待主窗口出现；已运行则激活，不重复启动。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (Services.AppResolver is null) return NeedPlatform("应用管理服务");
        var (desc, err) = AppToolHelpers.ResolveDescriptor(r, Services);
        if (desc is null) return ToolResult.Fail(err ?? "缺少应用名。");

        // 已运行且有窗口 → 激活并直接成功（幂等）
        var running = Services.AppResolver.FindRunning(desc);
        if (running.Found)
        {
            var inst0 = running.Instances.FirstOrDefault(w => w.Hwnd != 0);
            if (inst0 is not null)
            {
                Services.WindowManager?.Activate(inst0.Hwnd);
                return new ToolResult
                {
                    Success = true,
                    Message = $"{desc.DisplayName} 已在运行，已切换到前台（窗口「{inst0.WindowTitle}」）。",
                    Data = new() { ["hwnd"] = inst0.Hwnd, ["already_running"] = true },
                };
            }
            // 进程在跑但主窗口不可见（托盘/无边框）→ 拉起 exe 让应用自己带出窗口
            progress?.Report(new ToolProgress { Message = $"{desc.DisplayName} 在托盘/后台，尝试唤出窗口…" });
            Services.AppResolver.Launch(desc);
            var surfaced = await AppToolHelpers.WaitForWindow(Services, desc, 6000, ct);
            if (surfaced is not null)
            {
                Services.WindowManager?.Activate(surfaced.Hwnd);
                return new ToolResult
                {
                    Success = true,
                    Message = $"{desc.DisplayName} 原本在后台运行，已唤出窗口「{surfaced.WindowTitle}」。",
                    Data = new() { ["hwnd"] = surfaced.Hwnd },
                };
            }
            return AppToolHelpers.StructuredFail("WINDOW_NOT_FOUND",
                $"{desc.DisplayName} 进程在运行，但 6 秒内没有出现可见窗口（可能仍在托盘）。可在系统托盘手动查看。");
        }

        if (!Services.AppResolver.Launch(desc))
            return AppToolHelpers.StructuredFail("APP_NOT_INSTALLED", $"无法启动 {desc.DisplayName}：未在已知目录与开始菜单找到它。请确认已安装。");

        progress?.Report(new ToolProgress { Message = $"等待 {desc.DisplayName} 主窗口…" });
        var window = await AppToolHelpers.WaitForWindow(Services, desc, 12000, ct);
        if (window is null)
            return AppToolHelpers.StructuredFail("WINDOW_NOT_FOUND", $"{desc.DisplayName} 进程已启动，但 12 秒内未出现主窗口（可能在加载）。可稍后重试 app.find。");
        Services.WindowManager?.Activate(window.Hwnd);
        return new ToolResult
        {
            Success = true,
            Message = $"已启动 {desc.DisplayName}（窗口「{window.WindowTitle}」）。",
            Data = new() { ["hwnd"] = window.Hwnd },
        };
    }
}

public sealed class AppActivateTool : QiangToolBase
{
    private readonly bool _verifyForeground;
    public AppActivateTool(ToolServices s, string id, string name, bool verifyForeground) : base(s)
    {
        _verifyForeground = verifyForeground;
        Id = id;
        Name = name;
    }
    public override string Id { get; }
    public override string Name { get; }
    public override string Description => "把应用窗口切换到前台。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (Services.AppResolver is null || Services.WindowManager is null) return Task.FromResult(NeedPlatform("应用管理服务"));
        var hwnd = r.Targets.FirstOrDefault(t => t.Hwnd != 0)?.Hwnd ?? 0;
        if (hwnd == 0)
        {
            var (desc, err) = AppToolHelpers.ResolveDescriptor(r, Services);
            if (desc is null) return Task.FromResult(ToolResult.Fail(err ?? "缺少应用名。"));
            var match = Services.AppResolver.FindRunning(desc);
            if (!match.Found) return Task.FromResult(AppToolHelpers.StructuredFail(match.ErrorCode ?? "APP_NOT_FOUND", match.Message));
            if (match.Instances.Count > 1)
                return Task.FromResult(AppToolHelpers.StructuredFail("APP_AMBIGUOUS",
                    $"{desc.DisplayName} 有 {match.Instances.Count} 个窗口，请指定具体窗口（可先用 app.find 查看候选）或用叶片选中目标窗口。",
                    match.Instances));
            hwnd = match.Instances[0].Hwnd;
        }
        var wm = Services.WindowManager;
        var ok = wm.Activate(hwnd);
        var title = wm.GetWindow(hwnd)?.WindowTitle ?? "";
        if (!ok) return Task.FromResult(AppToolHelpers.StructuredFail("WINDOW_NOT_FOUND", $"窗口（hwnd={hwnd}）可能已关闭。"));
        if (_verifyForeground)
        {
            var state = wm.GetState(hwnd);
            if (state is "hidden" or "closed")
                return Task.FromResult(AppToolHelpers.StructuredFail("WINDOW_NOT_FOUND", $"窗口（{title}）当前不可见（{state}）。"));
        }
        return Task.FromResult(new ToolResult
        {
            Success = true,
            Message = $"已切换到「{(string.IsNullOrEmpty(title) ? "目标窗口" : title)}」。",
            Data = new() { ["hwnd"] = hwnd, ["state"] = wm.GetState(hwnd) },
        });
    }
}

public sealed class AppWindowStateTool : QiangToolBase
{
    public AppWindowStateTool(ToolServices s) : base(s) { }
    public override string Id => "app.window_state";
    public override string Name => "窗口状态";
    public override string Description => "查询应用窗口状态（normal/minimized/maximized/hidden/closed）。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var wm = Services.WindowManager;
        if (wm is null) return Task.FromResult(NeedPlatform("应用管理服务"));
        var hwnd = r.Targets.FirstOrDefault(t => t.Hwnd != 0)?.Hwnd ?? 0;
        if (hwnd == 0)
        {
            var (desc, err) = AppToolHelpers.ResolveDescriptor(r, Services);
            if (desc is null) return Task.FromResult(ToolResult.Fail(err ?? "缺少应用名。"));
            hwnd = Services.AppResolver?.FindRunning(desc).Instances.FirstOrDefault()?.Hwnd ?? 0;
        }
        if (hwnd == 0) return Task.FromResult(AppToolHelpers.StructuredFail("APP_NOT_FOUND", "未找到该应用的窗口。"));
        var state = wm.GetState(hwnd);
        var win = wm.GetWindow(hwnd);
        return Task.FromResult(new ToolResult
        {
            Success = true,
            Message = $"窗口「{win?.WindowTitle}」状态：{state}。",
            Data = new() { ["hwnd"] = hwnd, ["state"] = state, ["title"] = win?.WindowTitle ?? "" },
        });
    }
}

public sealed class AppCloseTool : QiangToolBase
{
    public AppCloseTool(ToolServices s) : base(s) { }
    public override string Id => "app.close";
    public override string Name => "关闭应用窗口";
    public override string Description => "向应用窗口发送 WM_CLOSE 优雅关闭（可能有未保存内容，会先请求确认）。";
    public override RiskLevel Risk => RiskLevel.Medium; // 可能丢失未保存内容 → 需确认

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var wm = Services.WindowManager;
        if (wm is null) return Task.FromResult(NeedPlatform("应用管理服务"));
        var hwnd = r.Targets.FirstOrDefault(t => t.Hwnd != 0)?.Hwnd ?? 0;
        if (hwnd == 0)
        {
            var (desc, err) = AppToolHelpers.ResolveDescriptor(r, Services);
            if (desc is null) return Task.FromResult(ToolResult.Fail(err ?? "缺少应用名。"));
            var match = Services.AppResolver?.FindRunning(desc!);
            if (match is null || !match.Found)
                return Task.FromResult(AppToolHelpers.StructuredFail(match?.ErrorCode ?? "APP_NOT_FOUND", match?.Message ?? "未找到应用。"));
            hwnd = match.Instances[0].Hwnd;
        }
        var title = wm.GetWindow(hwnd)?.WindowTitle ?? $"hwnd={hwnd}";
        if (!wm.Close(hwnd))
            return Task.FromResult(AppToolHelpers.StructuredFail("CLOSE_FAILED", $"窗口「{title}」未响应关闭请求（可能未响应或需要手动保存）。"));
        Thread.Sleep(800);
        var state = wm.GetState(hwnd);
        return Task.FromResult(state is "closed"
            ? ToolResult.Ok($"已关闭「{title}」。")
            : new ToolResult
            {
                Success = true,
                Message = $"已向「{title}」发送关闭请求，当前状态：{state}（可能有保存确认弹窗，请人工确认）。",
                Data = new() { ["hwnd"] = hwnd, ["state"] = state },
            });
    }
}
