using System.Text;
using System.Text.RegularExpressions;

namespace QiangAssistant.Core;

public sealed partial class FileLogger : ILog
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly List<string> _secrets = new();
    private readonly bool _debug;

    public FileLogger(bool debug = false)
    {
        _debug = debug;
        Directory.CreateDirectory(Paths.LogsDir);
        if (!debug)
        {
            try
            {
                foreach (var f in Directory.GetFiles(Paths.LogsDir, "app-*.log"))
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-7))
                        File.Delete(f);
            }
            catch { /* 清理失败忽略 */ }
        }
    }

    /// <summary>注册敏感值（API Key 等），日志中出现时自动打码。</summary>
    public void RegisterSecret(string? secret)
    {
        if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 8) _secrets.Add(secret);
    }

    public void Debug(string msg) { if (_debug) Write("DEBUG", msg); }
    public void Info(string msg) => Write("INFO", msg);
    public void Warn(string msg) => Write("WARN", msg);
    public void Error(string msg, Exception? ex = null) =>
        Write("ERROR", ex is null ? msg : $"{msg}\n{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    private void Write(string level, string msg)
    {
        try
        {
            msg = Redact(msg);
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";
            var file = Path.Combine(Paths.LogsDir, $"app-{DateTime.Now:yyyyMMdd}.log");
            Gate.Wait();
            try { File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(false)); }
            finally { Gate.Release(); }
            if (_debug) Console.WriteLine(line);
        }
        catch { /* 日志失败不影响主流程 */ }
    }

    public string Redact(string msg)
    {
        foreach (var s in _secrets)
            if (msg.Contains(s, StringComparison.Ordinal))
                msg = msg.Replace(s, "***", StringComparison.Ordinal);
        msg = AuthHeader().Replace(msg, "Authorization: ***");
        msg = BearerToken().Replace(msg, "Bearer ***");
        return msg;
    }

    [GeneratedRegex(@"Authorization\s*:\s*[^\r\n,""]+", RegexOptions.IgnoreCase)]
    private static partial Regex AuthHeader();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-_.~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerToken();
}
