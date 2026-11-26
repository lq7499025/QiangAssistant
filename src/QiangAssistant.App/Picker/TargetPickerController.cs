using System.Diagnostics;
using System.Windows;
using QiangAssistant.App.Services;
using QiangAssistant.App.UI;
using QiangAssistant.Core;
using QiangAssistant.Windows;
using QiangAssistant.Windows.Native;
using static QiangAssistant.Windows.Native.NativeMethods;
using RECT = QiangAssistant.Windows.Native.RECT;

namespace QiangAssistant.App.Picker;

/// <summary>
/// 「叶片」控制器：按住叶片拖动 → 全屏高亮目标 → 松开固定目标并询问「想对它做什么？」。
/// 分层识别：Win32 窗口 → 小秘浏览器 DOM → UIA 控件 → （松开后）本地 OCR。
/// </summary>
public sealed class TargetPickerController
{
    private readonly QiangBallWindow _ball;
    private readonly TargetIdentifier _identifier;
    private readonly TaskExecutor _executor;
    private readonly BallController _ui;
    private readonly ILog _log;

    private PickerOverlayWindow? _overlay;
    private TargetContext? _current;
    private POINT _cursor;
    private long _lastIdentifyMs;
    private bool _active;

    public TargetPickerController(QiangBallWindow ball, TargetIdentifier identifier,
        TaskExecutor executor, BallController ui, ILog log)
    {
        _ball = ball;
        _identifier = identifier;
        _executor = executor;
        _ui = ui;
        _log = log;
    }

    public bool IsActive => _active;

    public void Begin()
    {
        _active = true;
        _current = null;
        _ball.ClosePanel();
        _ball.Dispatcher.Invoke(() =>
        {
            _overlay ??= new PickerOverlayWindow();
            _overlay.CoverVirtualScreen();
            _overlay.Show();
            _overlay.ClearHighlight();
        });
        _log.Info("Target Picker 开始");
    }

    public void OnMove()
    {
        if (!_active) return;
        GetCursorPos(out var pt);
        _cursor = pt;
        var now = Stopwatch.GetTimestamp() / TimeSpan.TicksPerMillisecond;
        if (now - _lastIdentifyMs < 70) return; // 节流
        _lastIdentifyMs = now;

        try
        {
            var ctx = _identifier.Identify(pt.X, pt.Y);
            _current = ctx;
            if (ctx is not null)
                _overlay?.Dispatcher.Invoke(() => _overlay.ShowHighlight(ctx.ScreenRect, ctx.Display()));
            else
                _overlay?.Dispatcher.Invoke(_overlay.ClearHighlight);
        }
        catch (Exception ex)
        {
            _log.Debug($"识别失败: {ex.Message}");
        }
    }

    public void End()
    {
        if (!_active) return;
        _active = false;
        _overlay?.Dispatcher.Invoke(() => _overlay.Hide());

        // 用真实松开位置做最后一次识别（拖动中的识别有节流，快速拖动可能丢失终点采样）
        GetCursorPos(out var finalPt);
        TargetContext? target;
        try { target = _identifier.Identify(finalPt.X, finalPt.Y) ?? _current; }
        catch { target = _current; }
        _log.Info($"Target Picker 结束: {target?.TargetType} {target?.Display()}");

        if (target is null)
        {
            _ui.ShowInfo("没有识别到目标，请再试一次。", 2600);
            return;
        }

        // 用户自己的浏览器（窗口或页面内控件）→ 尝试读地址栏，支持「用 AI 浏览器打开此页」
        if (target.TargetType is TargetType.Window or TargetType.UiElement &&
            target.ProcessName is "chrome" or "msedge" or "chrome_proxy" or "msedge_proxy" &&
            string.IsNullOrEmpty(target.BrowserUrl))
        {
            try { target.BrowserUrl = _identifier.TryReadBrowserUrl(target.Hwnd); } catch { }
            if (target.BrowserUrl is not null)
                _log.Info($"已读取浏览器地址栏: {target.BrowserUrl}");
        }

        if (target.TargetType is TargetType.File or TargetType.Folder &&
            !string.IsNullOrWhiteSpace(target.FilePath))
        {
            List<string> paths = target.FilePaths.Count > 0
                ? [.. target.FilePaths]
                : [target.FilePath!];
            RecentContextStore.Instance.Record(paths, Array.Empty<string>());
            _ui.ShowFileMenu(paths);
            return;
        }

        if (target.TargetType == TargetType.ScreenRegion)
        {
            // L4：OCR 兜底（区域文字识别）
            _ui.ShowInfo("正在识别屏幕（本地 OCR）…", 2000);
            Task.Run(() =>
            {
                try
                {
                    var rect = RegionAround(target.ScreenRect.IsEmpty ? (_cursor.X, _cursor.Y) : (target.ScreenRect.X, target.ScreenRect.Y));
                    var capture = _servicesCapture;
                    if (capture is null || _agentApi is null || !_agentApi.IsAlive())
                    {
                        _ui.ShowInfo("屏幕区域识别需要内置识别组件，它当前未启动——请重启强哥小秘后再试。", 5000);
                        AskForAction(new TargetContext { TargetType = TargetType.ScreenRegion, ScreenRect = new RectI(rect.X, rect.Y, rect.Width, rect.Height), Source = "ocr" });
                        return;
                    }
                    var png = capture.CaptureRegionPng(rect);
                    var items = _agentApi.OcrRegion(png);
                    var text = items is null ? "" : string.Join("\n", items.Select(i => i.Text));
                    var t = new TargetContext
                    {
                        TargetType = TargetType.ScreenRegion,
                        ScreenRect = rect,
                        OcrText = string.IsNullOrWhiteSpace(text) ? null : text,
                        Source = "ocr",
                        Confidence = 0.5,
                    };
                    _ui.ShowInfo(items is null || text.Length == 0 ? "该区域没有识别到文字。" : $"识别到 {items!.Count} 段文字。", 2600);
                    AskForAction(t);
                }
                catch (Exception ex)
                {
                    _log.Error("OCR 兜底失败", ex);
                    _ui.ShowInfo($"屏幕识别失败：{ex.Message}", 4000);
                }
            });
        }
        else
        {
            AskForAction(target);
        }
    }

    private static QiangAssistant.Core.RectI RegionAround((int X, int Y) p)
    {
        const int w = 560, h = 340;
        return new QiangAssistant.Core.RectI(p.X - w / 2, p.Y - h / 2, w, h);
    }

    private void AskForAction(TargetContext target)
    {
        _ball.Dispatcher.BeginInvoke(() => _ball.OpenCommandPanel(target));
    }

    // ---- 依赖延迟注入（App 组合根设置） ----
    private IScreenCapture? _servicesCapture;
    private IAgentApi? _agentApi;
    public void SetDependencies(IScreenCapture capture, IAgentApi agent)
    {
        _servicesCapture = capture;
        _agentApi = agent;
    }

    /// <summary>浏览器 DOM 命中钩子（供 TargetIdentifier L3 调用，同步短超时）。
    /// 坐标标定：用 Chromium 的 Chrome_RenderWidgetHostHWND 渲染子窗口物理矩形，
    /// 与页面 innerWidth 的比值现场推算缩放，不依赖任何 DPI 假设。</summary>
    public TargetContext? QueryBrowserElement(int physX, int physY, long browserHwnd)
    {
        var agent = _agentApi;
        if (agent is null || !agent.IsAlive()) return null;
        try
        {
            var render = FindRenderRect(browserHwnd);
            if (render.IsEmpty) return null;

            // 先要窗口几何（innerWidth），算出 物理/CSS 比例
            var geoResp = agent.Post("browser/viewport_info", new(), 3);
            if (geoResp is null || geoResp.TryGetValue("iw", out var iwObj) is false) return null;
            if (!double.TryParse(iwObj?.ToString(), out var iw) || iw < 100) return null;
            var dpr = render.Width / iw;

            var vx = (physX - render.X) / dpr;
            var vy = (physY - render.Y) / dpr;

            var resp = agent.Post("browser/element_at_point", new() { ["x"] = vx, ["y"] = vy }, 3);
            if (resp is null || resp.TryGetValue("hit", out var hit) && hit is false)
                return null;

            var ctx = new TargetContext
            {
                TargetType = TargetType.BrowserElement,
                Source = "dom",
                Confidence = 0.95,
                DomTag = GetStr(resp, "tag"),
                DomText = GetStr(resp, "text"),
                BrowserUrl = GetStr(resp, "url"),
                BrowserTitle = GetStr(resp, "title"),
                ImageUrl = GetStr(resp, "imageSrc"),
                VideoUrl = GetStr(resp, "videoSrc"),
            };
            var selector = GetStr(resp, "selector");
            if (selector is not null) ctx.DomAttributes["selector"] = selector;
            var href = GetStr(resp, "href");
            if (href is not null) ctx.DomAttributes["href"] = href;
            // viewportRect(CSS) → 物理屏幕矩形
            if (resp is not null && resp.TryGetValue("viewportRect", out var r) && r is System.Text.Json.JsonElement re && re.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var v = re.EnumerateArray().Select(e2 => (int)(e2.TryGetDouble(out var d) ? d : 0)).ToArray();
                if (v.Length == 4)
                    ctx.ScreenRect = new RectI(
                        (int)(render.X + v[0] * dpr), (int)(render.Y + v[1] * dpr),
                        (int)(v[2] * dpr), (int)(v[3] * dpr));
            }
            return ctx;
        }
        catch (Exception ex)
        {
            _log.Debug($"DOM element_at_point 失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>找 Chromium 顶层窗口下面积最大的渲染子窗口（Chrome_RenderWidgetHostHWND），物理矩形。</summary>
    private static RectI FindRenderRect(long hwnd)
    {
        if (hwnd == 0) return default;
        RectI best = default;
        IntPtr bestHwnd = IntPtr.Zero;
        _ = EnumChildWindows(new IntPtr(hwnd), (child, _) =>
        {
            var sb = new System.Text.StringBuilder(128);
            _ = GetClassName(child, sb, 128);
            if (sb.ToString() != "Chrome_RenderWidgetHostHWND") return true;
            if (TryGetExtendedFrameBounds(child, out var r) && r.Right - r.Left > 0)
            {
                var rect = new RectI(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                if (rect.Width * rect.Height > best.Width * best.Height) { best = rect; bestHwnd = child; }
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static string? GetStr(Dictionary<string, object?>? dict, string key) =>
        dict is not null && dict.TryGetValue(key, out var v) && v is not null ? v.ToString() : null;
}
