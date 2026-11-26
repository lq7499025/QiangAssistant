using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;
using static QiangAssistant.Windows.Native.NativeMethods;

namespace QiangAssistant.Windows;

/// <summary>
/// 录屏期间把桌面本身收拾干净：藏掉桌面图标和任务栏，停止后原样放回。
///
/// 只还原「自己亲手藏起来的那几个句柄」，不做"结束时把所有 Shell_TrayWnd 都 ShowWindow 一遍"——
/// 后者会把用户本来就自己藏掉的东西弹出来。
///
/// 进程在录制中途崩掉时没人来还原，桌面就一直缺一条任务栏，用户会以为是小秘的错。
/// 所以藏之前先写一个 marker 文件，还原后删掉；下次启动看到 marker 还在，就按类名补一次恢复。
/// </summary>
public sealed class RecordingChromeService : IRecordingChrome
{
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    private static readonly string[] TaskbarClasses = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow"];
    private static readonly string[] DesktopParentClasses = ["Progman", "WorkerW"];
    private const string DefViewClass = "SHELLDLL_DefView";
    private const string IconListClass = "SysListView32";

    private readonly ILog _log;
    private readonly List<IntPtr> _hidden = [];
    private readonly object _gate = new();

    public RecordingChromeService(ILog log) => _log = log;

    private static string MarkerFile => Path.Combine(Paths.AppDataDir, "rec-chrome-hidden.marker");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowTitle);

    public void Apply(bool hideDesktopIcons, bool hideTaskbar)
    {
        lock (_gate)
        {
            if (_hidden.Count > 0) return;   // 已经在录了，别把"已隐藏"当成"我们藏的"再藏一层
            if (hideDesktopIcons) HideDesktopIcons();
            if (hideTaskbar) HideTaskbar();
            if (_hidden.Count == 0) return;  // 一个都没藏成（用户本来就关着）：不留 marker，免得下次启动白补一遍
            _log.Info($"录屏期间隐藏了 {_hidden.Count} 个桌面元素");
            try
            {
                Directory.CreateDirectory(Paths.AppDataDir);
                File.WriteAllText(MarkerFile, DateTime.Now.ToString("O"));
            }
            catch (Exception ex) { _log.Debug($"写录屏桌面 marker 失败: {ex.Message}"); }
        }
    }

    public void Restore()
    {
        lock (_gate)
        {
            if (_hidden.Count == 0) return;
            foreach (var h in _hidden) ShowWindow(h, SW_SHOW);
            _log.Info($"已恢复 {_hidden.Count} 个桌面元素");
            _hidden.Clear();
            TryDeleteMarker();
        }
    }

    public void HealFromPreviousRun()
    {
        try
        {
            if (!File.Exists(MarkerFile)) return;
            File.Delete(MarkerFile);
            var n = 0;
            foreach (var h in Enumerate(TaskbarClasses)) { ShowWindow(h, SW_SHOW); n++; }
            foreach (var h in IconLists()) { ShowWindow(h, SW_SHOW); n++; }
            _log.Info($"上次录屏没能收尾，已补恢复 {n} 个桌面元素");
        }
        catch (Exception ex) { _log.Warn($"恢复桌面元素失败: {ex.Message}"); }
    }

    /// <summary>
    /// 只藏图标列表本身。藏 SHELLDLL_DefView 会连壁纸一起黑掉（它是画壁纸的那层），
    /// 而 SysListView32 只画图标 —— 实测 Win11 24H2 上藏它之后桌面只剩壁纸，恢复后图标原样回来。
    /// </summary>
    private void HideDesktopIcons()
    {
        var n = 0;
        foreach (var h in IconLists()) { Hide(h); n++; }
        if (n == 0) _log.Warn("没找到桌面图标列表（SysListView32），这一项跳过");
    }

    private void HideTaskbar()
    {
        foreach (var h in Enumerate(TaskbarClasses)) Hide(h);
    }

    private void Hide(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindowVisible(h)) return;
        ShowWindow(h, SW_HIDE);
        _hidden.Add(h);
    }

    /// <summary>桌面图标视图：Win11 下它可能挂在 Progman 也可能挂在某个 WorkerW 上，两边都找。</summary>
    private static IEnumerable<IntPtr> DefViews()
    {
        var seen = new HashSet<IntPtr>();
        foreach (var parent in Enumerate(DesktopParentClasses))
        {
            for (var child = FindWindowEx(parent, IntPtr.Zero, DefViewClass, null);
                 child != IntPtr.Zero;
                 child = FindWindowEx(parent, child, DefViewClass, null))
                if (seen.Add(child)) yield return child;
        }
    }

    /// <summary>图标列表：SHELLDLL_DefView 下面那个只画图标的 SysListView32。</summary>
    private static IEnumerable<IntPtr> IconLists()
    {
        var seen = new HashSet<IntPtr>();
        foreach (var view in DefViews())
        {
            for (var child = FindWindowEx(view, IntPtr.Zero, IconListClass, null);
                 child != IntPtr.Zero;
                 child = FindWindowEx(view, child, IconListClass, null))
                if (seen.Add(child)) yield return child;
        }
    }

    private static IEnumerable<IntPtr> Enumerate(string[] classes)
    {
        var found = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            if (Array.IndexOf(classes, sb.ToString()) >= 0) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private void TryDeleteMarker()
    {
        try { if (File.Exists(MarkerFile)) File.Delete(MarkerFile); } catch { }
    }
}
