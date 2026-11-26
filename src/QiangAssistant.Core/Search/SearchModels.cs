namespace QiangAssistant.Core;

/// <summary>文件/文件夹搜索请求。搜索范围必须遵守 AllowedSearchRoots（由工具层校验）。</summary>
public sealed class FileSearchRequest
{
    public required string Query { get; init; }
    /// <summary>限定根目录；空 = 默认根（用户目录）。</summary>
    public string? Root { get; init; }
    public int Limit { get; init; } = 20;
    public bool IncludeFiles { get; init; } = true;
    public bool IncludeDirectories { get; init; } = true;
    /// <summary>通配模式（如 *.docx）；空 = 名称包含匹配。</summary>
    public string? Pattern { get; init; }
}

public sealed record FileSearchHit(string Path, bool IsDirectory, string MatchedName, double Score);

/// <summary>搜索结果：必须带 backend / result_count / duration / warnings（提示词第九节要求）。</summary>
public sealed class FileSearchResult
{
    public string Backend { get; init; } = "";
    public string Query { get; init; } = "";
    public int ResultCount => Hits.Count;
    public double DurationMs { get; set; }
    public List<FileSearchHit> Hits { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}

/// <summary>可选搜索后端（Everything 优先，未安装回退托管枚举）。实现必须可被禁用且不阻塞主程序。</summary>
public interface ISearchBackend
{
    string Name { get; }
    bool IsAvailable();
    FileSearchResult Search(FileSearchRequest request, CancellationToken ct);
}
