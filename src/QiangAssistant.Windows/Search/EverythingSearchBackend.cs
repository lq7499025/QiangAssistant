using System.Diagnostics;
using System.IO;
using System.Text;
using QiangAssistant.Core;

namespace QiangAssistant.Windows.Search;

/// <summary>
/// voidtools Everything 命令行（es.exe）搜索后端。
/// 可选依赖：es.exe 不存在或 Everything 服务未运行时 IsAvailable=false，由上层自动回退。
/// 只用 ArgumentList 传参，禁止拼接 shell 字符串。
/// </summary>
public sealed class EverythingSearchBackend : ISearchBackend
{
    public string Name => "everything";
    private readonly AppSettings _settings;
    private readonly ILog _log;
    private bool? _available;

    public EverythingSearchBackend(AppSettings settings, ILog log)
    {
        _settings = settings;
        _log = log;
    }

    /// <summary>探测 es.exe：显式配置 &gt; PATH &gt; 常见安装位置。缓存探测结果。</summary>
    public string? FindEs()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_settings.EverythingPath)) candidates.Add(_settings.EverythingPath);
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        candidates.AddRange(pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d.Trim(), "es.exe")));
        candidates.AddRange(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything", "es.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Everything", "es.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Everything", "es.exe"),
        });
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>可用 = 找得到 es.exe 且未被显式禁用。"C:\disabled" 为禁用哨兵（测试/强制回退用）。</summary>
    public bool IsAvailable() => (_available ??= FindEs() is not null) && _settings.EverythingPath != @"C:\disabled";

    public FileSearchResult Search(FileSearchRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var result = new FileSearchResult { Backend = Name, Query = request.Query };
        var es = FindEs();
        if (es is null)
        {
            result.Warnings.Add("未找到 es.exe（Everything 命令行工具）。");
            return result;
        }

        var psi = new ProcessStartInfo
        {
            FileName = es,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        // 参数全部走 ArgumentList（无 shell 注入面）
        psi.ArgumentList.Add("-n");
        psi.ArgumentList.Add(Math.Clamp(request.Limit * 3, 10, 300).ToString());
        if (!string.IsNullOrWhiteSpace(request.Root))
        {
            psi.ArgumentList.Add("-path");
            psi.ArgumentList.Add(request.Root);
        }
        if (!string.IsNullOrWhiteSpace(request.Pattern))
            psi.ArgumentList.Add(request.Pattern);
        foreach (var term in SplitTerms(request.Query))
            psi.ArgumentList.Add(term);
        if (request.IncludeDirectories && !request.IncludeFiles)
            psi.ArgumentList.Add("/folder"); // es 语法：仅文件夹
        if (!request.IncludeDirectories && request.IncludeFiles)
            psi.ArgumentList.Add("/file");

        try
        {
            using var p = Process.Start(psi)!;
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            if (!p.WaitForExit(Math.Clamp(request.Limit * 1000 + 4000, 5000, 20000)))
            {
                try { p.Kill(true); } catch { }
                result.Warnings.Add("Everything 搜索超时，已中止。");
            }
            var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : "";
            var err = errTask.IsCompletedSuccessfully ? errTask.Result : "";
            if (!p.HasExited || p.ExitCode != 0)
            {
                var reason = err.Length > 0 ? err.Split('\n')[0].Trim() : $"退出码 {p.ExitCode}";
                result.Warnings.Add($"Everything 查询未成功（{reason}）。请确认 Everything 正在运行。");
                _log.Warn($"es.exe 查询失败: {reason}");
            }
            foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (line.Length < 2 || !Path.IsPathRooted(line)) continue;
                var isDir = Directory.Exists(line);
                if (isDir && !request.IncludeDirectories) continue;
                if (!isDir && !request.IncludeFiles) continue;
                var name = Path.GetFileName(line.TrimEnd('\\'));
                if (name.Length == 0) continue;
                var score = Score(name, request.Query);
                if (score <= 0) continue;
                result.Hits.Add(new FileSearchHit(line, isDir, name, score));
                if (result.Hits.Count >= request.Limit) break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            result.Warnings.Add($"Everything 搜索失败：{ex.Message}");
            _log.Warn($"es.exe 异常: {ex.Message}");
        }
        result.DurationMs = sw.Elapsed.TotalMilliseconds;
        return result;
    }

    internal static double Score(string name, string query)
    {
        var terms = SplitTerms(query);
        if (terms.Count == 0) return 0.5;
        double score = 0;
        var lower = name.ToLowerInvariant();
        foreach (var t in terms)
        {
            var lt = t.ToLowerInvariant();
            if (lower.Equals(lt, StringComparison.OrdinalIgnoreCase)) score += 1.0;
            else if (lower.StartsWith(lt)) score += 0.7;
            else if (lower.Contains(lt)) score += 0.5;
            else return 0; // 全词命中才算（es 本身已过滤，这里兜底）
        }
        return score;
    }

    internal static List<string> SplitTerms(string query) =>
        (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
