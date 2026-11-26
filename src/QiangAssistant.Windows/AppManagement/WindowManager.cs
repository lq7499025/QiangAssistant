using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;
using static QiangAssistant.Windows.Native.NativeMethods;

namespace QiangAssistant.Windows.AppManagement;

/// <summary>
/// 顶层窗口枚举/激活/状态/优雅关闭。激活用 AttachThreadInput 绕过前台锁
/// （与 VoiceController/VisionAgentTool 同方案，小秘通常不是前台进程）。
/// </summary>
public sealed class WindowManager : IWindowManager
{
    private readonly ILog _log;

    public WindowManager(ILog log) => _log = log;

    public IReadOnlyList<AppInstance> ListWindows(string? processNameFilter = null, bool includeHidden = false)
    {
        var list = new List<AppInstance>();
        var filter = processNameFilter?.ToLowerInvariant() is { Length: > 0 } f
            ? f.EndsWith(".exe") ? f[..^4] : f
            : null;
        EnumWindows((hWnd, lParam) =>
        {
            try
            {
                // includeHidden=false：只列可见窗口；true：包含缩进托盘的隐藏主窗口（应用管理需要，如微信）
                if (includeHidden ? !IsWindow(hWnd) : !IsWindowVisible(hWnd)) return true;
                if (!HasTitleBar(hWnd, includeHidden)) return true;

                _ = GetWindowThreadProcessId(hWnd, out var pid);
                var path = QueryProcessPath(pid);
                var procName = string.IsNullOrEmpty(path) ? "" : Path.GetFileNameWithoutExtension(path);
                if (filter is not null && !procName.Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;

                var title = new StringBuilder(512);
                _ = GetWindowText(hWnd, title, 512);
                var cls = new StringBuilder(256);
                _ = GetClassName(hWnd, cls, 256);
                list.Add(new AppInstance("", (int)pid, hWnd.ToInt64(), procName,
                    title.ToString(), cls.ToString()));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>枚举某进程全部可见顶层窗口（不做标题栏样式过滤——搜索弹窗等 Qt 工具窗需要）。</summary>
    public IReadOnlyList<AppInstance> ListProcessWindows(string processName)
    {
        var list = new List<AppInstance>();
        var filter = processName.ToLowerInvariant() is { Length: > 0 } f
            ? f.EndsWith(".exe") ? f[..^4] : f
            : null;
        EnumWindows((hWnd, lParam) =>
        {
            try
            {
                if (!IsWindowVisible(hWnd)) return true;
                _ = GetWindowThreadProcessId(hWnd, out var pid);
                var path = QueryProcessPath(pid);
                var procName = string.IsNullOrEmpty(path) ? "" : Path.GetFileNameWithoutExtension(path);
                if (filter is not null && !procName.Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;
                var title = new StringBuilder(512);
                _ = GetWindowText(hWnd, title, 512);
                var cls = new StringBuilder(256);
                _ = GetClassName(hWnd, cls, 256);
                list.Add(new AppInstance("", (int)pid, hWnd.ToInt64(), procName,
                    title.ToString(), cls.ToString()));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>只算「真窗口」：有标题栏样式（任务栏可见级别）。includeHidden 时不要求 WS_VISIBLE（托盘窗口）。</summary>
    private static bool HasTitleBar(IntPtr hwnd, bool includeHidden = false)
    {
        var style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        return (includeHidden || (style & WS_VISIBLE) != 0) && (style & WS_CAPTION) != 0;
    }

    public AppInstance? GetWindow(long hwnd)
    {
        var h = new IntPtr(hwnd);
        if (hwnd == 0 || !IsWindow(h)) return null;
        _ = GetWindowThreadProcessId(h, out var pid);
        var path = QueryProcessPath(pid);
        var title = new StringBuilder(512);
        _ = GetWindowText(h, title, 512);
        var cls = new StringBuilder(256);
        _ = GetClassName(h, cls, 256);
        return new AppInstance("", (int)pid, hwnd,
            string.IsNullOrEmpty(path) ? "" : Path.GetFileNameWithoutExtension(path),
            title.ToString(), cls.ToString());
    }

    public RectI GetBounds(long hwnd)
    {
        var h = new IntPtr(hwnd);
        if (hwnd == 0 || !IsWindow(h)) return default;
        if (NativeMethods.TryGetExtendedFrameBounds(h, out var r) && r.Right > r.Left)
            return new RectI(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        if (NativeMethods.GetWindowRect(h, out var r2) && r2.Right > r2.Left)
            return new RectI(r2.Left, r2.Top, r2.Right - r2.Left, r2.Bottom - r2.Top);
        return default;
    }

    public bool Activate(long hwnd)
    {
        try
        {
            var h = new IntPtr(hwnd);
            if (!IsWindow(h)) return false;
            var fore = GetForegroundWindow();
            if (fore == h) return true;
            if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
            // ① AttachThreadInput 绕前台锁
            var cur = GetCurrentThreadId();
            _ = AttachThreadInput(GetWindowThreadProcessId(fore, out _), cur, true);
            _ = ShowWindow(h, SW_SHOW);
            var ok = SetForegroundWindow(h);
            _ = SetActiveWindow(h);
            _ = AttachThreadInput(GetWindowThreadProcessId(GetForegroundWindow(), out _), cur, false);
            if (ok || GetForegroundWindow() == h) return true;

            // ② TOPMOST 切换（控制台/后台进程的 AttachThreadInput 不总有效——真实踩坑）
            _ = SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            Thread.Sleep(60);
            _ = SetForegroundWindow(h);
            _ = SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            if (GetForegroundWindow() == h) return true;

            // ③ SwitchToThisWindow
            Thread.Sleep(60);
            SwitchToThisWindow(h, true);
            return GetForegroundWindow() == h;
        }
        catch (Exception ex)
        {
            _log.Warn($"Activate({hwnd}) 失败: {ex.Message}");
            return false;
        }
    }

    public bool Close(long hwnd)
    {
        try
        {
            var h = new IntPtr(hwnd);
            if (!IsWindow(h)) return false;
            if (IsHungAppWindow(h)) return false; // 未响应窗口不硬关（可能丢数据），返回 false 由上层提示
            return PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            _log.Warn($"Close({hwnd}) 失败: {ex.Message}");
            return false;
        }
    }

    public string GetState(long hwnd)
    {
        var h = new IntPtr(hwnd);
        if (hwnd == 0 || !IsWindow(h)) return "closed";
        if (!IsWindowVisible(h)) return "hidden";
        if (IsIconic(h)) return "minimized";
        if (IsZoomed(h)) return "maximized";
        return "normal";
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr hWnd);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);
    private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;
    private const int SW_SHOW = 5;
}
