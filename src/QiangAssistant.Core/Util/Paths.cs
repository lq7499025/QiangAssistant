namespace QiangAssistant.Core;

/// <summary>集中管理所有运行时路径。日志/设置/临时文件不进源码目录。</summary>
public static class Paths
{
    public static string AppDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QiangAssistant");
    public static string LocalDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QiangAssistant");
    public static string LogsDir => Path.Combine(LocalDataDir, "logs");
    public static string ShotsDir => Path.Combine(LocalDataDir, "shots");
    public static string TempDir => Path.Combine(Path.GetTempPath(), "QiangAssistant");
    public static string ChromiumProfileDir => Path.Combine(LocalDataDir, "chromium-profile");

    public static string SettingsFile => Path.Combine(AppDataDir, "settings.json");
    public static string HistoryFile => Path.Combine(AppDataDir, "history.jsonl");
    public static string UsageFile => Path.Combine(AppDataDir, "usage.json");
    public static string SecretsFile => Path.Combine(AppDataDir, "secrets.bin");
    public static string BallPosFile => Path.Combine(AppDataDir, "ball.pos.json");

    public static string DownloadsDir
    {
        get
        {
            var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "QiangAssistant");
            Directory.CreateDirectory(dl);
            return dl;
        }
    }

    /// <summary>「设置 → 诊断」生成的那份报错文档落在这，用户直接从资源管理器里拖走发人。</summary>
    public static string DiagnosticsDir
    {
        get
        {
            var d = Path.Combine(LocalDataDir, "diagnostics");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static string RecordingsDir
    {
        get
        {
            var v = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos", "QiangAssistant");
            Directory.CreateDirectory(v);
            return v;
        }
    }

    public static void EnsureAll()
    {
        Directory.CreateDirectory(AppDataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(ShotsDir);
        Directory.CreateDirectory(TempDir);
    }

    /// <summary>定位源码根目录（含 agent/ 与 tests/），从 exe 目录向上查找。</summary>
    public static string? FindProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "agent", "server.py")))
                return dir.FullName;
        }
        return null;
    }

    public static string CleanOldShots(int keepHours = 24)
    {
        try
        {
            if (!Directory.Exists(ShotsDir)) return ShotsDir;
            foreach (var f in Directory.GetFiles(ShotsDir))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddHours(-keepHours))
                    File.Delete(f);
        }
        catch { /* 忽略清理失败 */ }
        return ShotsDir;
    }
}
