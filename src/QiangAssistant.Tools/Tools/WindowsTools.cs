using System.Diagnostics;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

public sealed class LaunchAppTool : QiangToolBase
{
    public LaunchAppTool(ToolServices s) : base(s) { }
    public override string Id => "win.launch_app";
    public override string Name => "启动应用";
    public override string Description => "按名称或路径启动 Windows 应用（notepad/calc/mspaint/explorer/chrome…）";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("app", null) is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var app = r.GetParam<string?>("app", null);
        if (string.IsNullOrWhiteSpace(app)) return Task.FromResult(ToolResult.Fail("缺少要启动的应用名。"));

        if (File.Exists(app) || Path.IsPathRooted(app))
        {
            Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
            return Task.FromResult(ToolResult.Ok($"已启动 {app}。"));
        }

        // 1) 中文应用名 → 常见英文名
        var alias = app.ToLowerInvariant() switch
        {
            "网易云音乐" or "网易云" => new[] { "cloudmusic", "netease_cloudmusic", "网易云音乐" },
            "qq音乐" => new[] { "qqmusic" },
            "抖音" => new[] { "douyin", "抖音" },
            "微信" => new[] { "wechat", "weixin", "微信" },
            "哔哩哔哩" or "b站" => new[] { "bilibili" },
            "记事本" or "notepad" => new[] { "notepad", "记事本" },
            "计算器" => new[] { "calc", "计算器" },
            "画图" or "画板" => new[] { "mspaint", "画图" },
            "任务管理器" => new[] { "taskmgr", "任务管理器" },
            "资源管理器" or "文件资源管理器" => new[] { "explorer" },
            "word" or "winword" => new[] { "winword", "wps", "word" },
            "excel" => new[] { "excel", "et", "wps" },
            "ppt" or "powerpoint" => new[] { "powerpnt", "wpp", "wps" },
            _ => new[] { app },
        };

        // 2) 常见安装目录
        var knownDirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"C:\Program Files\Google\Chrome\Application",
            @"C:\Program Files (x86)\Google\Chrome\Application",
            @"C:\Program Files (x86)\Microsoft\Edge\Application",
            @"C:\Program Files\Microsoft Office\root\Office16",
            @"C:\Program Files\Netease\CloudMusic",
            @"C:\Program Files (x86)\Netease\CloudMusic",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Netease", "CloudMusic"),
        };
        foreach (var name in alias)
        {
            var exeName = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
            foreach (var d in knownDirs)
            {
                var p = Path.Combine(d, exeName);
                if (File.Exists(p))
                {
                    Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
                    return Task.FromResult(ToolResult.Ok($"已启动 {app}。"));
                }
            }
        }

        // 3) 开始菜单快捷方式模糊匹配（对中文应用名最通用）
        var lnk = FindStartMenuShortcut(alias);
        if (lnk is not null)
        {
            Process.Start(new ProcessStartInfo(lnk) { UseShellExecute = true });
            return Task.FromResult(ToolResult.Ok($"已通过开始菜单启动 {app}。"));
        }

        // 4) 协议/PATH 兜底
        try
        {
            Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
            return Task.FromResult(ToolResult.Ok($"已启动 {app}。"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ToolResult.Fail($"无法启动 {app}：找不到应用（请确认应用已安装，或在指令里写更常见的名称）。"));
        }
    }

    /// <summary>
    /// 在开始菜单（系统+用户）里按关键词模糊查找 .lnk。
    /// 必须排除「卸载/帮助/官网」类快捷方式——否则「打开微信」会启动「卸载微信.lnk」（真实发生过）；
    /// 同名候选按 精确匹配 &gt; 前缀匹配 &gt; 包含、名字更短者胜（主程序快捷方式名最短）。
    /// </summary>
    private static string? FindStartMenuShortcut(IEnumerable<string> keywords)
    {
        var dirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        };
        var junk = new System.Text.RegularExpressions.Regex(
            @"卸载|uninstall|unins|帮助|help|修复|repair|官网|主页|意见反馈|常见问题|readme|访问网站",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (var kw in keywords)
        {
            if (string.IsNullOrWhiteSpace(kw)) continue;
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var hit = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories)
                        .Where(f =>
                        {
                            var name = Path.GetFileNameWithoutExtension(f);
                            return name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                                && !junk.IsMatch(name);
                        })
                        .OrderBy(f =>
                        {
                            var name = Path.GetFileNameWithoutExtension(f);
                            return name.Equals(kw, StringComparison.OrdinalIgnoreCase) ? 0
                                : name.StartsWith(kw, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
                        })
                        .ThenBy(f => Path.GetFileNameWithoutExtension(f).Length)
                        .FirstOrDefault();
                    if (hit is not null) return hit;
                }
                catch { }
            }
        }
        return null;
    }
}

public sealed class FocusWindowTool : QiangToolBase
{
    public FocusWindowTool(ToolServices s) : base(s) { }
    public override string Id => "win.focus_window";
    public override string Name => "聚焦窗口";
    public override string Description => "把目标窗口切换到前台。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.Targets.Any(t => t.Hwnd != 0);

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var uia = Services.UiAutomation;
        if (uia is null) return Task.FromResult(NeedPlatform("UIA/Win32 服务"));
        var hwnd = r.Targets.FirstOrDefault(t => t.Hwnd != 0)!.Hwnd;
        return Task.FromResult(uia.FocusWindow(hwnd)
            ? ToolResult.Ok("已将窗口切换到前台。")
            : ToolResult.Fail("切换窗口失败（窗口可能已关闭）。"));
    }
}

public sealed class ClickUiElementTool : QiangToolBase
{
    public ClickUiElementTool(ToolServices s) : base(s) { }
    public override string Id => "win.click_element";
    public override string Name => "点击控件";
    public override string Description => "优先 UIA InvokePattern 点击控件，否则点击其中心点。";
    public override RiskLevel Risk => RiskLevel.Medium;
    public override bool CanExecute(ToolRequest r) => r.Targets.Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var uia = Services.UiAutomation;
        if (uia is null) return Task.FromResult(NeedPlatform("UIA 服务"));
        var target = r.Targets[0];
        return Task.FromResult(uia.ClickElement(target)
            ? ToolResult.Ok("已点击目标控件。")
            : ToolResult.Fail("点击失败：控件不可用或已失效。"));
    }
}

public sealed class InputTextTool : QiangToolBase
{
    public InputTextTool(ToolServices s) : base(s) { }
    public override string Id => "win.input_text";
    public override string Name => "输入文字";
    public override string Description => "优先 UIA ValuePattern 写入文本，否则聚焦后模拟键盘输入。";
    public override RiskLevel Risk => RiskLevel.Medium;
    public override bool CanExecute(ToolRequest r) => r.Targets.Count > 0 && r.GetParam<string?>("text", null) is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var uia = Services.UiAutomation;
        if (uia is null) return Task.FromResult(NeedPlatform("UIA 服务"));
        var text = r.GetParam("text", "") ?? "";
        var target = r.Targets[0];
        return Task.FromResult(uia.InputText(target, text)
            ? ToolResult.Ok($"已输入 {text.Length} 个字符。")
            : ToolResult.Fail("输入失败：找不到可写的文本控件。"));
    }
}

public sealed class SendHotkeyTool : QiangToolBase
{
    public SendHotkeyTool(ToolServices s) : base(s) { }
    public override string Id => "win.send_hotkey";
    public override string Name => "发送快捷键";
    public override string Description => "向当前前台窗口发送组合键（如 ctrl+shift+t、win+h）。";
    public override RiskLevel Risk => RiskLevel.Medium;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("combo", null) is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var input = Services.Input;
        if (input is null) return Task.FromResult(NeedPlatform("输入服务"));
        var combo = r.GetParam("combo", "")!;
        try { input.SendHotkey(combo); return Task.FromResult(ToolResult.Ok($"已发送 {combo}。")); }
        catch (Exception ex) { return Task.FromResult(ToolResult.Fail($"快捷键发送失败：{ex.Message}")); }
    }
}

public sealed class ScreenshotTool : QiangToolBase
{
    public ScreenshotTool(ToolServices s) : base(s) { }
    public override string Id => "win.screenshot";
    public override string Name => "屏幕截图";
    public override string Description => "截取全屏/窗口/区域并保存 PNG。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => true;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var cap = Services.Capture;
        if (cap is null) return Task.FromResult(NeedPlatform("屏幕截图服务"));
        var target = r.Targets.Count > 0 ? r.Targets[0] : null;
        byte[] png;
        if (target?.Hwnd is > 0)
            png = cap.CaptureWindowPng(target.Hwnd);
        else if (target?.ScreenRect.IsEmpty == false)
            png = cap.CaptureRegionPng(target.ScreenRect);
        else
            png = cap.CaptureRegionPng(cap.GetVirtualScreenRect());
        Paths.CleanOldShots();
        var path = Path.Combine(Paths.ShotsDir, $"截图_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        File.WriteAllBytes(path, png);
        return Task.FromResult(ToolResult.Ok("截图完成。", [path]));
    }
}

public sealed class StartScreenRecordingTool : QiangToolBase
{
    public StartScreenRecordingTool(ToolServices s) : base(s) { }
    public override string Id => "win.start_recording";
    public override string Name => "开始录屏";
    public override string Description => "用 FFmpeg 录屏，保存到 视频/QiangAssistant。不带参数时录整个屏幕。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var rec = Services.Recorder;
        if (rec is null) return Task.FromResult(NeedPlatform("录屏服务"));
        try
        {
            // 参数从「开始录屏」向导来（取景方式/麦克风/隐藏桌面）。一个都不带 = 老行为：录整屏、不收声。
            var screen = Services.Capture?.GetVirtualScreenRect() ?? default;
            var options = RecordOptions.FromParameters(r.Parameters, screen);
            var file = rec.Start(options);
            var tail = options.Microphone ? "，同时收麦克风" : "";
            return Task.FromResult(ToolResult.Ok($"开始录屏（{Describe(options.Mode)}）。结束时右键小球选「停止录屏」，小球上的红点只是指示{tail}。", [file]));
        }
        catch (InvalidOperationException ex) { return Task.FromResult(ToolResult.Fail(ex.Message)); }
        catch (Exception ex) { return Task.FromResult(ToolResult.Fail($"启动录屏失败：{ex.Message}")); }
    }

    private static string Describe(RecordMode mode) => mode switch
    {
        RecordMode.Window => "窗口",
        RecordMode.Region => "自选区域",
        _ => "全屏",
    };
}

public sealed class StopScreenRecordingTool : QiangToolBase
{
    public StopScreenRecordingTool(ToolServices s) : base(s) { }
    public override string Id => "win.stop_recording";
    public override string Name => "停止录屏";
    public override string Description => "停止录屏并生成 MP4；开启动态缩放时另存一份放大点击/打字/框选处的 _缩放.mp4。窗口取景时改为另存一份 _成片.mp4：先把窗口贴进背景边框，再在这张画布上放大运镜，镜头推到边角有余量可走。";
    public override RiskLevel Risk => RiskLevel.Low;
    /// <summary>缩放版是整段重压，长录屏按分钟计，120 秒看门狗会误杀。</summary>
    public override int TimeoutSeconds => 900;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var rec = Services.Recorder;
        if (rec is null) return NeedPlatform("录屏服务");
        try
        {
            var file = rec.Stop();
            var outputs = new List<string> { file };
            string notes;
            if (rec.ZoomPending)
                progress?.Report(new ToolProgress { Percent = 3, Message = "正在生成动态缩放版…" });
            var zoom = rec.ZoomPending ? await rec.BuildZoomAsync(progress, ct) : null;
            // 窗口取景时边框是缩放那一步顺手贴的（先贴才有镜头余量），这里只会拿到同一个路径；
            // 没有可放大的动作时它才单独合成一遍。
            var framed = await rec.BuildFramedAsync(progress, ct);
            foreach (var f in new[] { zoom, framed })
                if (f is not null && !outputs.Contains(f)) outputs.Add(f);
            notes = framed is not null && framed == zoom
                ? "放大的那一份已经把窗口贴在背景边框里，镜头推到边角时多出来的是背景，不是把内容挤出画面。"
                : framed is not null
                    ? "另有一份把窗口贴在背景上、带圆角边框的成片。"
                    : zoom is not null
                        ? "缩放版放大了点击、打字和框选的地方，转场带一点动态模糊。"
                        : "";
            return ToolResult.Ok("录屏已保存。" + notes, outputs);
        }
        catch (InvalidOperationException ex) { return ToolResult.Fail(ex.Message); }
        catch (Exception ex) { return ToolResult.Fail($"停止录屏失败：{ex.Message}"); }
    }
}
