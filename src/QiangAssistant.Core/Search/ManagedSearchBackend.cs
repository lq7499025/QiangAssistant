using System.Diagnostics;
using System.IO;
using QiangAssistant.Core;

namespace QiangAssistant.Core;

/// <summary>
/// 托管文件枚举搜索（Everything 不可用时的回退）。纯 BCL 实现，放 Core 便于 Tools 直接兜底。
/// 有界：最多扫描 20 万项 / 20 秒，跳过重解析点（junction 循环）、隐藏与系统目录。
/// </summary>
public sealed class ManagedSearchBackend : ISearchBackend
{
    public string Name => "managed";
    private readonly ILog _log;

    public ManagedSearchBackend(ILog log) => _log = log;

    private const int MaxEntries = 200_000;
    private const int TimeBudgetMs = 20_000;

    public bool IsAvailable() => true;

    public FileSearchResult Search(FileSearchRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var result = new FileSearchResult { Backend = Name, Query = request.Query };
        var root = ResolveRoot(request.Root);
        if (root is null)
        {
            result.Warnings.Add("搜索根目录不存在，或不在允许范围内。");
            return result;
        }

        var terms = SplitTerms(request.Query);
        var pattern = string.IsNullOrWhiteSpace(request.Pattern) ? null : request.Pattern;
        var scanned = 0;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
            RecurseSubdirectories = true,
        };

        try
        {
            foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (scanned++ >= MaxEntries || sw.ElapsedMilliseconds > TimeBudgetMs)
                {
                    result.Warnings.Add($"已达到扫描上限（{scanned} 项 / 20 秒），结果可能不完整；安装 Everything（voidtools）可获得全盘即时搜索。");
                    break;
                }
                var isDir = entry is DirectoryInfo;
                if (isDir && !request.IncludeDirectories) continue;
                if (!isDir && !request.IncludeFiles) continue;

                var name = entry.Name;
                if (pattern is not null &&
                    !System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true))
                    continue;
                if (terms.Count > 0)
                {
                    var score = Score(name, request.Query);
                    if (score <= 0) continue;
                    result.Hits.Add(new FileSearchHit(entry.FullName, isDir, name, score));
                }
                else if (pattern is not null)
                {
                    result.Hits.Add(new FileSearchHit(entry.FullName, isDir, name, 0.5));
                }

                if (result.Hits.Count >= request.Limit) break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.Warn($"托管搜索失败: {ex.Message}");
            result.Warnings.Add($"搜索中断：{ex.Message}");
        }

        result.Hits.Sort((a, b) => b.Score.CompareTo(a.Score));
        result.DurationMs = sw.Elapsed.TotalMilliseconds;
        return result;
    }

    /// <summary>解析并校验根目录：显式 Root 优先；空 = 默认根（用户目录）。不存在返回 null。</summary>
    public static string? ResolveRoot(string? root)
    {
        var candidate = string.IsNullOrWhiteSpace(root)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : root;
        try
        {
            var full = Path.GetFullPath(candidate);
            return Directory.Exists(full) ? full : null;
        }
        catch { return null; }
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
            if (lower.Equals(lt)) score += 1.0;
            else if (lower.StartsWith(lt)) score += 0.7;
            else if (lower.Contains(lt)) score += 0.5;
            else return 0; // 全部词命中才算（前端已过滤，这里兜底）
        }
        return score;
    }

    internal static List<string> SplitTerms(string query) =>
        (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
