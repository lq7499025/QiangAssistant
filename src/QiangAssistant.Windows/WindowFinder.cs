using System.IO;
using System.Text;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;

namespace QiangAssistant.Windows;

/// <summary>Level 1：Win32 WindowFromPoint 层识别。</summary>
public static class WindowFinder
{
    /// <summary>根据物理坐标取根窗口信息。命中桌面时返回 ScreenRegion；命中自己的窗口返回 null。</summary>
    public static TargetContext? WindowFromPointContext(int x, int y, IntPtr selfHwnd)
    {
        var pt = new POINT { X = x, Y = y };
        var hwnd = NativeMethods.WindowFromPoint(pt);
        if (hwnd == IntPtr.Zero) return null;
        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = hwnd;
        if (selfHwnd != IntPtr.Zero && (root == selfHwnd || hwnd == selfHwnd)) return null;
        return ContextOf(root);
    }

    /// <summary>
    /// 按 Z 序自上而下找「盖住这个点的那个窗口」，跳过指定进程（拾取时小秘自己的全屏覆盖层
    /// 正压在最上面，WindowFromPoint 只会量到覆盖层自己）。返回的矩形就是那块窗口在屏幕上的真实范围。
    /// </summary>
    public static TargetContext? TopmostWindowAtPoint(int x, int y, IntPtr skipHwnd, int skipPid)
    {
        TargetContext? hit = null;
        NativeMethods.EnumWindows((h, _) =>
        {
            if (hit is not null) return false;
            if (h == skipHwnd || !NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h)) return true;
            if (skipPid != 0 && NativeMethods.GetWindowThreadProcessId(h, out var pid) != 0 && pid == skipPid) return true;
            var root = NativeMethods.GetAncestor(h, NativeMethods.GA_ROOT);
            if (root == IntPtr.Zero) root = h;
            if (root == skipHwnd || !NativeMethods.TryGetExtendedFrameBounds(root, out var r)) return true;
            if (x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom) return true;
            hit = ContextOf(root);
            return hit is null;
        }, IntPtr.Zero);
        return hit;
    }

    /// <summary>
    /// 桌面上当前可见的窗口矩形，按 Z 序自上而下。拾取层拿它把每个窗口的边界描出来：
    /// 只高亮鼠标底下那一个，用户看不见"有哪些可选"，会以为屏幕坏了。
    /// 壳层（桌面、任务栏、通知区）和比图标还小的边条不算候选。
    /// </summary>
    public static List<RectI> ListVisibleWindows(IntPtr skipHwnd, int skipPid)
    {
        var list = new List<RectI>();
        var cls = new StringBuilder(256);
        NativeMethods.EnumWindows((h, _) =>
        {
            if (list.Count >= 40) return false;
            // 最小化的窗口仍带着 WS_VISIBLE，而它的 DWM 矩形是收起前的旧位置——描出来就是一块屏幕上根本没有的框。
            if (h == skipHwnd || !NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h)) return true;
            if (skipPid != 0 && NativeMethods.GetWindowThreadProcessId(h, out var pid) != 0 && pid == skipPid) return true;
            var root = NativeMethods.GetAncestor(h, NativeMethods.GA_ROOT);
            if (root == IntPtr.Zero) root = h;
            if (root == skipHwnd || !NativeMethods.TryGetExtendedFrameBounds(root, out var r)) return true;
            cls.Length = 0;
            _ = NativeMethods.GetClassName(root, cls, 256);
            if (ShellClasses.Contains(cls.ToString())) return true;
            var w = r.Right - r.Left;
            var ht = r.Bottom - r.Top;
            if (w < 60 || ht < 40) return true;
            list.Add(new RectI(r.Left, r.Top, w, ht));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static readonly HashSet<string> ShellClasses =
    [
        "Progman", "WorkerW", "SHELLDLL_DefView", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "XamlExplorerHostIslandWindow", "NotifyIconOverflowWindow", "Windows.UI.Core.CoreWindow",
    ];

    /// <summary>把一个根窗口翻译成 TargetContext。桌面/任务栏这类壳层按整屏处理。</summary>
    private static TargetContext? ContextOf(IntPtr root)
    {
        var sbClass = new StringBuilder(256);
        _ = NativeMethods.GetClassName(root, sbClass, 256);
        var className = sbClass.ToString();

        var ctx = new TargetContext { Hwnd = root.ToInt64(), Source = "win32" };

        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd")
        {
            ctx.TargetType = TargetType.ScreenRegion;
            ctx.ScreenRect = DpiHelper.GetVirtualScreenRect();
            ctx.Confidence = 0.3;
            return ctx;
        }

        _ = NativeMethods.GetWindowThreadProcessId(root, out var pid);
        ctx.ProcessPath = NativeMethods.QueryProcessPath(pid);
        ctx.ProcessName = string.IsNullOrEmpty(ctx.ProcessPath) ? null : Path.GetFileNameWithoutExtension(ctx.ProcessPath);

        var title = new StringBuilder(512);
        _ = NativeMethods.GetWindowText(root, title, 512);
        ctx.WindowTitle = title.ToString();

        if (NativeMethods.TryGetExtendedFrameBounds(root, out var rect) && rect.Right > rect.Left)
            ctx.ScreenRect = new RectI(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

        ctx.TargetType = TargetType.Window;
        return ctx;
    }
}
