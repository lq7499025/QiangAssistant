namespace QiangAssistant.Core;

/// <summary>一个可识别、可启动、可管理的本地应用的描述。</summary>
public sealed class ApplicationDescriptor
{
    /// <summary>稳定 Id，如 wechat / netease_music / wps / explorer。</summary>
    public required string AppId { get; init; }
    public required string DisplayName { get; init; }
    /// <summary>中文/口语别名（「微信」「网易云」）。</summary>
    public string[] Aliases { get; init; } = [];
    /// <summary>进程名（不带 .exe，小写比较）。</summary>
    public string[] ProcessNames { get; init; } = [];
    /// <summary>窗口标题关键字（大小写不敏感）。</summary>
    public string[] WindowTitleKeywords { get; init; } = [];
    /// <summary>主窗口 Win32 类名。</summary>
    public string[] ClassNames { get; init; } = [];
    /// <summary>常见可执行文件名（安装探测/启动兜底）。</summary>
    public string[] ExecutableNames { get; init; } = [];
    /// <summary>开始菜单快捷方式匹配关键词（已由启动器过滤卸载/帮助项）。</summary>
    public string[] StartMenuKeywords { get; init; } = [];
    /// <summary>常见安装目录（可执行文件探测用）。</summary>
    public string[] KnownDirs { get; init; } = [];
    public string Category { get; init; } = "app";

    public bool MatchesProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        var p = processName.ToLowerInvariant() is { } n ? n.EndsWith(".exe") ? n[..^4] : n : "";
        return ProcessNames.Contains(p, StringComparer.OrdinalIgnoreCase);
    }

    public bool MatchesTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) &&
        WindowTitleKeywords.Any(k => title.Contains(k, StringComparison.OrdinalIgnoreCase));
}

/// <summary>一个正在运行的应用窗口实例。</summary>
public sealed record AppInstance(
    string AppId,
    int ProcessId,
    long Hwnd,
    string ProcessName,
    string WindowTitle,
    string ClassName);

/// <summary>应用解析的结构化结果：失败时必须带 ErrorCode 与候选，不允许盲目继续。</summary>
public sealed class AppMatchResult
{
    public bool Found => Instances.Count > 0;
    public List<AppInstance> Instances { get; init; } = [];
    /// <summary>APP_NOT_FOUND / APP_AMBIGUOUS / APP_NOT_INSTALLED / LAUNCH_FAILED / WINDOW_NOT_FOUND。</summary>
    public string? ErrorCode { get; init; }
    public string Message { get; init; } = "";

    public static AppMatchResult Ok(List<AppInstance> instances) => new() { Instances = instances };
    public static AppMatchResult Fail(string code, string message) => new() { ErrorCode = code, Message = message };
}

/// <summary>
/// 内置应用目录：应用识别不只依赖进程名，综合进程名 + 窗口标题 + 类名 + 别名。
/// </summary>
public static class AppCatalog
{
    private static readonly List<ApplicationDescriptor> Defaults =
    [
        new()
        {
            AppId = "wechat", DisplayName = "微信", Aliases = ["微信", "weixin", "wechat"],
            ProcessNames = ["wechat", "weixin", "wechatapp", "wechatappex"],
            WindowTitleKeywords = ["微信", "WeChat"],
            ClassNames = ["WeUIClass", "ChatViewer", "mmui::MainWindow", "Qt51514QWindowIcon"],
            ExecutableNames = ["WeChat.exe", "Weixin.exe"],
            StartMenuKeywords = ["微信", "WeChat"],
            KnownDirs = [@"C:\Program Files\Tencent\Weixin", @"C:\Program Files\Tencent\WeChat", @"C:\Program Files (x86)\Tencent\WeChat"],
            Category = "messaging",
        },
        new()
        {
            AppId = "netease_music", DisplayName = "网易云音乐", Aliases = ["网易云", "网易云音乐", "netease"],
            ProcessNames = ["cloudmusic"],
            WindowTitleKeywords = ["网易云音乐"],
            ExecutableNames = ["cloudmusic.exe"],
            StartMenuKeywords = ["网易云音乐"],
            KnownDirs = [@"C:\Program Files\Netease\CloudMusic", @"C:\Program Files (x86)\Netease\CloudMusic"],
            Category = "media",
        },
        new()
        {
            AppId = "qq_music", DisplayName = "QQ音乐", Aliases = ["qq音乐", "QQ音乐"],
            ProcessNames = ["qqmusic"],
            WindowTitleKeywords = ["QQ音乐"],
            ExecutableNames = ["QQMusic.exe"],
            StartMenuKeywords = ["QQ音乐"],
            Category = "media",
        },
        new()
        {
            AppId = "wps", DisplayName = "WPS 文字", Aliases = ["wps", "wps文字", "wps office"],
            ProcessNames = ["wps"],
            WindowTitleKeywords = ["WPS", "文档"],
            ClassNames = ["_WpsClass", "Qt5152QWindowIcon", "Qt671QWindowIcon"],
            ExecutableNames = ["wps.exe", "wpsoffice.exe"],
            StartMenuKeywords = ["WPS"],
            Category = "office",
        },
        new()
        {
            AppId = "msword", DisplayName = "Microsoft Word", Aliases = ["word"],
            ProcessNames = ["winword"],
            WindowTitleKeywords = ["Microsoft Word", "Word"],
            ClassNames = ["OpusApp"],
            ExecutableNames = ["winword.exe"],
            StartMenuKeywords = ["Word"],
            KnownDirs = [@"C:\Program Files\Microsoft Office\root\Office16"],
            Category = "office",
        },
        new()
        {
            AppId = "explorer", DisplayName = "文件资源管理器", Aliases = ["资源管理器", "文件资源管理器", "explorer", "文件管理器"],
            ProcessNames = ["explorer"],
            WindowTitleKeywords = [],
            ClassNames = ["CabinetWClass"],
            ExecutableNames = ["explorer.exe"],
            Category = "system",
        },
        new()
        {
            AppId = "chrome", DisplayName = "Chrome 浏览器", Aliases = ["chrome", "谷歌浏览器"],
            ProcessNames = ["chrome"],
            WindowTitleKeywords = ["Chrome", "Google"],
            ClassNames = ["Chrome_WidgetWin_1"],
            ExecutableNames = ["chrome.exe"],
            KnownDirs = [@"C:\Program Files\Google\Chrome\Application", @"C:\Program Files (x86)\Google\Chrome\Application"],
            Category = "browser",
        },
        new()
        {
            AppId = "msedge", DisplayName = "Edge 浏览器", Aliases = ["edge", "浏览器"],
            ProcessNames = ["msedge"],
            WindowTitleKeywords = ["Edge", "Microsoft"],
            ClassNames = ["Chrome_WidgetWin_1"],
            ExecutableNames = ["msedge.exe"],
            KnownDirs = [@"C:\Program Files (x86)\Microsoft\Edge\Application"],
            Category = "browser",
        },
        new()
        {
            AppId = "notepad", DisplayName = "记事本", Aliases = ["记事本", "notepad"],
            ProcessNames = ["notepad"],
            WindowTitleKeywords = ["记事本", "Notepad"],
            ClassNames = ["Notepad", "NotepadMainWindow"],
            ExecutableNames = ["notepad.exe"],
            Category = "system",
        },
        new()
        {
            AppId = "calc", DisplayName = "计算器", Aliases = ["计算器", "calc"],
            ProcessNames = ["applicationframehost", "calc"],
            WindowTitleKeywords = ["计算器", "Calculator"],
            ExecutableNames = ["calc.exe"],
            Category = "system",
        },
        new()
        {
            AppId = "mspaint", DisplayName = "画图", Aliases = ["画图", "画板", "mspaint"],
            ProcessNames = ["mspaint"],
            WindowTitleKeywords = ["画图", "Paint"],
            ExecutableNames = ["mspaint.exe"],
            Category = "system",
        },
        new()
        {
            AppId = "taskmgr", DisplayName = "任务管理器", Aliases = ["任务管理器", "taskmgr"],
            ProcessNames = ["taskmgr"],
            WindowTitleKeywords = ["任务管理器", "Task Manager"],
            ExecutableNames = ["taskmgr.exe"],
            Category = "system",
        },
    ];

    public static IReadOnlyList<ApplicationDescriptor> Default => Defaults;

    public static ApplicationDescriptor? Find(string nameOrAliasOrId)
    {
        var key = (nameOrAliasOrId ?? "").Trim().ToLowerInvariant();
        if (key.Length == 0) return null;
        return Defaults.FirstOrDefault(d => d.AppId == key)
            ?? Defaults.FirstOrDefault(d => d.Aliases.Any(a => a.Equals(key, StringComparison.OrdinalIgnoreCase)))
            ?? Defaults.FirstOrDefault(d => d.DisplayName.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? Defaults.FirstOrDefault(d => d.Aliases.Any(a => a.Contains(key, StringComparison.OrdinalIgnoreCase)) && key.Length >= 2)
            ?? Defaults.FirstOrDefault(d => d.MatchesProcess(key));
    }
}
