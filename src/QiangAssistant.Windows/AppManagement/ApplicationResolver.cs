using System.Diagnostics;
using System.IO;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;

namespace QiangAssistant.Windows.AppManagement;

/// <summary>
/// 应用解析：目录别名 → 运行实例 / 安装探测 / 启动。
/// 识别综合进程名 + 窗口标题 + 类名，不只依赖进程名。
/// 枚举来源可注入（测试用），默认用 WindowManager.ListWindows。
/// </summary>
public sealed class ApplicationResolver : IApplicationResolver
{
    private readonly Func<IReadOnlyList<AppInstance>> _enumerate;
    private readonly ILog _log;

    public ApplicationResolver(ILog log, Func<IReadOnlyList<AppInstance>>? enumerate = null)
    {
        _log = log;
        // includeHidden=true：托盘化应用（如微信 4.x）也要能被 app.find/launch 找到
        _enumerate = enumerate ?? (() => new WindowManager(log).ListWindows(null, includeHidden: true));
    }

    public ApplicationDescriptor? FindDescriptor(string nameOrAliasOrId) => AppCatalog.Find(nameOrAliasOrId);

    public IReadOnlyList<ApplicationDescriptor> ListDescriptors() => AppCatalog.Default;

    public AppMatchResult FindRunning(ApplicationDescriptor descriptor)
    {
        // includeHidden：微信等缩在托盘的主窗口也算「在运行」（app.window_state 会如实报 hidden）
        var all = _enumerate();
        var hits = all.Where(w => Matches(descriptor, w)).ToList();
        if (hits.Count > 0)
        {
            var instances = hits
                .GroupBy(w => w.Hwnd)
                .Select(g => g.First() with { AppId = descriptor.AppId })
                .OrderByDescending(w => w.Hwnd != 0)
                .ToList();
            return AppMatchResult.Ok(instances);
        }

        // 窗口级未命中 → 进程级兜底：无边框自绘主窗口（微信 4.x 等）或最小化到托盘时枚举不到，
        // 但进程确实在运行 → 返回 hwnd=0 的托盘态实例（启动/状态工具会如实处理，不盲目操作窗口）。
        foreach (var pn in descriptor.ProcessNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(pn);
                if (procs.Length > 0)
                    return AppMatchResult.Ok(
                    [
                        new AppInstance(descriptor.AppId, procs[0].Id, 0, pn, "(进程在运行，主窗口不可见/可能缩在托盘)", ""),
                    ]);
            }
            catch { }
        }
        return AppMatchResult.Fail("APP_NOT_FOUND",
            $"未找到正在运行的 {descriptor.DisplayName}（进程/窗口标题/类名均未命中）。");
    }

    /// <summary>
    /// 单窗口是否命中描述。
    /// 1) 进程名命中：类名命中→通过；类名不匹配但窗口标题命中关键字→也通过
    ///    （Qt/自绘应用类名随版本漂移——微信 4.x 实测是 Qt51514QWindowIcon，写死必失效）；
    /// 2) 标题关键字兜底：窗口未被目录里其他应用「认领」时（防 WPS 的「文档」误抢 Chrome 标签页）。
    /// </summary>
    public static bool Matches(ApplicationDescriptor d, AppInstance w)
    {
        if (d.MatchesProcess(w.ProcessName))
        {
            if (d.ClassNames.Length == 0) return true;
            if (d.ClassNames.Any(c => c.Equals(w.ClassName, StringComparison.OrdinalIgnoreCase))) return true;
            if (w.ClassName.Length > 0 && d.MatchesTitle(w.WindowTitle)) return true;
            return false;
        }
        if (!d.MatchesTitle(w.WindowTitle)) return false;
        // 类名已知且不匹配 → 拒绝；类名未知（空）时放行（自绘/无框架窗口可能读不到）
        if (d.ClassNames.Length > 0 && w.ClassName.Length > 0
            && !d.ClassNames.Any(c => c.Equals(w.ClassName, StringComparison.OrdinalIgnoreCase)))
            return false;
        return !ClaimedByOtherApp(d.AppId, w.ProcessName);
    }

    /// <summary>该进程是否被目录中其他（有明确进程名的）应用认领。</summary>
    private static bool ClaimedByOtherApp(string appId, string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        foreach (var other in AppCatalog.Default)
        {
            if (other.AppId == appId || other.ProcessNames.Length == 0) continue;
            if (other.MatchesProcess(processName)) return true;
        }
        return false;
    }

    public bool IsInstalled(ApplicationDescriptor descriptor)
    {
        if (FindExecutable(descriptor) is not null) return true;
        return FindStartMenuShortcut(descriptor) is not null;
    }

    /// <summary>在常见安装目录与 PATH 中探测可执行文件。</summary>
    public string? FindExecutable(ApplicationDescriptor descriptor)
    {
        var dirs = new List<string>(descriptor.KnownDirs)
        {
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        dirs.AddRange(pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim()));
        foreach (var exe in descriptor.ExecutableNames)
            foreach (var dir in dirs)
            {
                try
                {
                    var p = Path.Combine(dir, exe);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
        return null;
    }

    public bool Launch(ApplicationDescriptor descriptor)
    {
        try
        {
            // 1) 已运行且有窗口 → 激活而非重复启动
            var running = FindRunning(descriptor);
            if (running.Found && running.Instances[0].Hwnd != 0)
            {
                ActivateInstance(running.Instances[0]);
                return true;
            }
            if (running.Found && running.Instances[0].Hwnd == 0)
            {
                // 托盘/无边框态：优先从正在运行的进程反查 exe 路径（微信 4.x 装在 Tencent\Weixin
                // 子目录，平铺目录探测找不到——真实冒烟发现），再退回开始菜单 lnk
                var trayPid = (uint)Math.Max(0, running.Instances[0].ProcessId);
                var exePath = NativeMethods.QueryProcessPath(trayPid);
                if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                {
                    Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
                    _log.Info($"托盘态唤出应用: {descriptor.DisplayName} ({exePath})");
                    return true;
                }
                var lnkFallback = FindStartMenuShortcut(descriptor);
                if (lnkFallback is not null)
                {
                    Process.Start(new ProcessStartInfo(lnkFallback) { UseShellExecute = true });
                    return true;
                }
                return false;
            }

            // 2) 已知可执行文件
            var exe = FindExecutable(descriptor);
            if (exe is not null)
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                _log.Info($"启动应用: {descriptor.DisplayName} ({exe})");
                return true;
            }

            // 3) 开始菜单快捷方式
            var lnk = FindStartMenuShortcut(descriptor);
            if (lnk is not null)
            {
                Process.Start(new ProcessStartInfo(lnk) { UseShellExecute = true });
                _log.Info($"通过开始菜单启动应用: {descriptor.DisplayName} ({lnk})");
                return true;
            }

            _log.Warn($"启动应用失败（未找到）: {descriptor.DisplayName}");
            return false;
        }
        catch (Exception ex)
        {
            _log.Warn($"启动应用异常 {descriptor.DisplayName}: {ex.Message}");
            return false;
        }
    }

    public void ActivateInstance(AppInstance instance)
    {
        try { new WindowManager(_log).Activate(instance.Hwnd); } catch { }
    }

    /// <summary>开始菜单查找（复用 LaunchAppTool 的策略：过滤卸载/帮助项，精确 &gt; 前缀 &gt; 包含、名字短者胜）。</summary>
    private string? FindStartMenuShortcut(ApplicationDescriptor descriptor)
    {
        var dirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        };
        var junk = new System.Text.RegularExpressions.Regex(
            @"卸载|uninstall|unins|帮助|help|修复|repair|官网|主页|意见反馈|常见问题|readme|访问网站",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var keywords = descriptor.StartMenuKeywords.Concat(descriptor.Aliases).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
        foreach (var kw in keywords)
        {
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var hit = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories)
                        .Where(f =>
                        {
                            var name = Path.GetFileNameWithoutExtension(f);
                            return name.Contains(kw, StringComparison.OrdinalIgnoreCase) && !junk.IsMatch(name);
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
