using System.IO;
using System.Text;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>AllowedSearchRoots 校验：配置了白名单时，搜索根必须位于白名单内（防全盘乱扫）。</summary>
public static class SearchScope
{
    public static (string? Root, string? Error) Validate(AppSettings settings, string? requestedRoot)
    {
        var root = ManagedSearchBackend.ResolveRoot(requestedRoot);
        if (root is null)
            return (null, requestedRoot is null ? "默认搜索根（用户目录）不可用。" : $"路径不存在：{requestedRoot}");

        var allowed = settings.AllowedSearchRoots;
        if (allowed is { Count: > 0 })
        {
            var ok = allowed.Any(a =>
            {
                try { return root.StartsWith(Path.GetFullPath(a.TrimEnd('\\', '/')), StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
            if (!ok)
                return (null, $"搜索根 {root} 不在允许范围内（设置 → AllowedSearchRoots）。为保护隐私，不会搜索该位置。");
        }
        return (root, null);
    }

    /// <summary>挑选可用的搜索后端：Everything 优先（若可用），否则托管枚举。</summary>
    public static ISearchBackend PickBackend(ToolServices services) =>
        (services.SearchBackends ?? []).FirstOrDefault(b => b.IsAvailable())
        ?? new ManagedSearchBackend(services.Log);
}

/// <summary>路径校验：存在性 + 类型 + 规范化，不猜测不搜索。</summary>
public sealed class VerifyPathTool : QiangToolBase
{
    public VerifyPathTool(ToolServices s) : base(s) { }
    public override string Id => "file.verify_path";
    public override string Name => "校验路径";
    public override string Description => "验证本地路径是否存在及其类型（文件/文件夹），返回规范化绝对路径，不做任何猜测。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var path = r.GetParam<string?>("path", null) ?? r.FirstFilePath();
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult(ToolResult.Fail("缺少 path 参数或文件目标。"));
        string full;
        try { full = Path.GetFullPath(path.Trim().Trim('"')); }
        catch (Exception ex) { return Task.FromResult(ToolResult.Fail($"路径不合法：{ex.Message}")); }

        if (Directory.Exists(full))
            return Task.FromResult(new ToolResult
            {
                Success = true,
                Message = $"文件夹存在：{full}",
                Data = new() { ["exists"] = true, ["is_directory"] = true, ["path"] = full },
            });
        if (File.Exists(full))
            return Task.FromResult(new ToolResult
            {
                Success = true,
                Message = $"文件存在：{full}",
                Data = new() { ["exists"] = true, ["is_directory"] = false, ["path"] = full },
            });
        return Task.FromResult(new ToolResult
        {
            Success = false,
            Error = "PATH_NOT_FOUND",
            Message = $"路径不存在：{full}",
            Data = new() { ["error_code"] = "PATH_NOT_FOUND", ["exists"] = false, ["path"] = full },
        });
    }
}

/// <summary>文件夹查找：按名称在允许范围内搜文件夹；不唯一时返回候选请求用户选择，不猜。</summary>
public sealed class FindFolderTool : QiangToolBase
{
    public FindFolderTool(ToolServices s) : base(s) { }
    public override string Id => "file.find_folder";
    public override string Name => "查找文件夹";
    public override string Description => "按名称查找文件夹（Everything 优先、托管回退）。多个候选时列出让用户选择，不自动猜。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        // 注意：AgentClient.ParamAliases 会把 LLM 输出的 "name" 归一化为 "app"，
        // 因此这里把 app 也作为名称来源兜底（find_folder/file.search 语境下 app 即搜索名）。
        var name = r.GetParam<string?>("name", null) ?? r.GetParam<string?>("query", null) ?? r.GetParam<string?>("app", null);
        if (string.IsNullOrWhiteSpace(name)) return Task.FromResult(ToolResult.Fail("缺少文件夹名称（name 参数）。"));
        var root = r.GetParam<string?>("root", null);
        var (validRoot, scopeErr) = SearchScope.Validate(Services.Settings, root);
        if (validRoot is null) return Task.FromResult(ToolResult.Fail(scopeErr ?? "搜索范围不可用。"));

        var backend = SearchScope.PickBackend(Services);
        var result = backend.Search(new FileSearchRequest
        {
            Query = name!,
            Root = validRoot,
            IncludeFiles = false,
            IncludeDirectories = true,
            Limit = 20,
        }, ct);

        if (result.Hits.Count == 0)
            return Task.FromResult(new ToolResult
            {
                Success = false,
                Error = "PATH_NOT_FOUND",
                Message = $"在 {validRoot} 下没有找到名称含「{name}」的文件夹（后端：{backend.Name}）。",
                Data = new() { ["error_code"] = "PATH_NOT_FOUND", ["backend"] = backend.Name },
            });

        var candidates = result.Hits.Select(h => new Dictionary<string, object?>
        {
            ["path"] = h.Path, ["name"] = h.MatchedName, ["score"] = h.Score,
        }).ToList();

        // 唯一 + 打开请求 → 直接打开；否则列候选
        var openRequested = r.GetParam("open", false);
        if (result.Hits.Count == 1 && openRequested)
        {
            Services.Explorer?.OpenDirectory(result.Hits[0].Path);
            return Task.FromResult(ToolResult.Ok($"已打开文件夹 {result.Hits[0].Path}（后端：{backend.Name}）。", [], new() { ["path"] = result.Hits[0].Path, ["backend"] = backend.Name }));
        }
        if (result.Hits.Count == 1)
            return Task.FromResult(ToolResult.Ok($"找到文件夹：{result.Hits[0].Path}（后端：{backend.Name}）。", [], new() { ["candidates"] = candidates, ["backend"] = backend.Name }));

        return Task.FromResult(new ToolResult
        {
            Success = false,
            Error = "AMBIGUOUS",
            Message = $"找到 {result.Hits.Count} 个候选文件夹，请选择：\n" +
                      string.Join("\n", result.Hits.Take(10).Select((h, i) => $"{i + 1}. {h.Path}")),
            Data = new() { ["error_code"] = "AMBIGUOUS", ["candidates"] = candidates, ["backend"] = backend.Name, ["needs_user_input"] = true },
        });
    }
}

/// <summary>通用文件/文件夹搜索：返回 backend/query/result_count/duration/warnings（提示词要求字段）。</summary>
public sealed class FileSearchTool : QiangToolBase
{
    public FileSearchTool(ToolServices s) : base(s) { }
    public override string Id => "file.search";
    public override string Name => "搜索文件";
    public override string Description => "按名称/通配符搜索文件与文件夹（Everything 秒级优先，未安装自动回退本地枚举）。只查看不打开不删除。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var query = r.GetParam<string?>("query", null) ?? r.GetParam<string?>("name", null) ?? r.GetParam<string?>("app", null);
        var pattern = r.GetParam<string?>("pattern", null);
        if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(pattern))
            return Task.FromResult(ToolResult.Fail("缺少搜索词（query，如「合同」）或 pattern（如 *.docx）。"));
        var root = r.GetParam<string?>("root", null) ?? r.GetParam<string?>("dir", null);
        var (validRoot, scopeErr) = SearchScope.Validate(Services.Settings, root);
        if (validRoot is null) return Task.FromResult(ToolResult.Fail(scopeErr ?? "搜索范围不可用。"));

        var limit = Math.Clamp(r.GetParam("limit", 20), 1, 50);
        var backend = SearchScope.PickBackend(Services);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = backend.Search(new FileSearchRequest
        {
            Query = query ?? "",
            Pattern = pattern,
            Root = validRoot,
            Limit = limit,
            IncludeFiles = r.GetParam("include_files", true),
            IncludeDirectories = r.GetParam("include_dirs", true),
        }, ct);
        result.DurationMs = sw.Elapsed.TotalMilliseconds;

        var sb = new StringBuilder();
        foreach (var h in result.Hits.Take(limit))
            sb.AppendLine($"{(h.IsDirectory ? "[目录]" : "[文件]")} {h.Path}");
        var warn = result.Warnings.Count > 0 ? $"\n提示：{string.Join("；", result.Warnings)}" : "";
        return Task.FromResult(new ToolResult
        {
            Success = result.Hits.Count > 0,
            Error = result.Hits.Count == 0 ? "NOT_FOUND" : null,
            Message = result.Hits.Count == 0
                ? $"没有找到匹配项（后端：{backend.Name}，范围：{validRoot}）。{warn}"
                : $"找到 {result.Hits.Count} 项（后端：{backend.Name}，耗时 {result.DurationMs:F0}ms，范围：{validRoot}）：\n{sb}{warn}",
            Data = new()
            {
                ["backend"] = backend.Name,
                ["query"] = query ?? pattern ?? "",
                ["result_count"] = result.Hits.Count,
                ["duration"] = result.DurationMs,
                ["warnings"] = result.Warnings,
                ["root"] = validRoot,
                ["hits"] = result.Hits.Select(h => new Dictionary<string, object?>
                    { ["path"] = h.Path, ["is_directory"] = h.IsDirectory, ["score"] = h.Score }).ToList(),
            },
        });
    }
}
