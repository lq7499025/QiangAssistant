using QiangAssistant.Core;
using QiangAssistant.Windows.Native;
using QiangAssistant.Windows.Shell;

namespace QiangAssistant.Windows;

/// <summary>
/// Target Picker 分层识别：
/// L1 Win32 窗口 → L3 浏览器 DOM（仅小秘自己的 Chromium）→ L2 UIA 控件 → 桌面(交给 L4 OCR)。
/// </summary>
public sealed class TargetIdentifier
{
    private readonly UiAutomationService _uia;
    private readonly ILocalShellTargetResolver _shell;
    private readonly IntPtr _selfHwnd;
    private readonly ILog _log;

    /// <summary>由 App 注入：向 Python Agent 查询浏览器 DOM 命中（同步短超时）。返回 null 表示无命中。</summary>
    public Func<int, int, long, TargetContext?>? BrowserHook { get; set; }

    /// <summary>小秘浏览器 Chromium 的进程名（命中时 DOM 优先于 UIA）。</summary>
    public string? BrowserProcessName { get; set; }

    public TargetIdentifier(UiAutomationService uia, ILocalShellTargetResolver shell, IntPtr selfHwnd, ILog log)
    {
        _uia = uia;
        _shell = shell;
        _selfHwnd = selfHwnd;
        _log = log;
    }

    /// <summary>读取目标窗口（用户自己的浏览器）地址栏 URL。</summary>
    public string? TryReadBrowserUrl(long hwnd) => _uia.TryReadBrowserUrl(hwnd);

    public TargetContext? Identify(int physX, int physY)
    {
        // L1：窗口层
        var win = WindowFinder.WindowFromPointContext(physX, physY, _selfHwnd);
        if (win is null) return null;
        if (_shell.Resolve(physX, physY, win) is { } shellTarget) return shellTarget;
        if (win.TargetType == TargetType.ScreenRegion) return win; // 桌面 → OCR 路径

        // L3：小秘自己的浏览器（Playwright Chromium，按安装路径精确判定，避免误伤用户自己的 Chrome）→ DOM 优先
        if ((win.ProcessPath?.Contains("ms-playwright", StringComparison.OrdinalIgnoreCase) == true
             || (BrowserProcessName is { } bp && string.Equals(win.ProcessName, bp, StringComparison.OrdinalIgnoreCase)))
            && BrowserHook is not null)
        {
            try
            {
                if (BrowserHook(physX, physY, win.Hwnd) is { } dom)
                {
                    dom.Hwnd = win.Hwnd;
                    dom.ProcessName = win.ProcessName;
                    dom.ProcessPath = win.ProcessPath;
                    dom.WindowTitle = dom.BrowserTitle ?? win.WindowTitle;
                    return dom;
                }
            }
            catch (Exception ex)
            {
                _log.Debug($"浏览器 DOM 查询失败: {ex.Message}");
            }
        }

        // L2：UIA 控件
        if (_uia.ElementFromPoint(physX, physY) is { } uia)
        {
            if (uia.TargetType == TargetType.Window)
            {
                uia.Hwnd = win.Hwnd;
                uia.ProcessName = win.ProcessName;
                uia.ProcessPath = win.ProcessPath;
                uia.WindowTitle = win.WindowTitle;
                return win.ScreenRect.IsEmpty ? uia : win; // 没有更细的控件 → 窗口级
            }
            uia.Hwnd = win.Hwnd;
            uia.ProcessName = win.ProcessName;
            uia.ProcessPath = win.ProcessPath;
            uia.WindowTitle = win.WindowTitle;
            return uia;
        }

        return win;
    }
}
