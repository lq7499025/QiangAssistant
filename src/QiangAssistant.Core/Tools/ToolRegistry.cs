namespace QiangAssistant.Core;

/// <summary>所有能力都实现为 Tool。UI 不直接写 FFmpeg 命令，AI 不直接操作鼠标。</summary>
public interface IQiangTool
{
    /// <summary>点分 Id，例如 file.video.compress。</summary>
    string Id { get; }
    string Name { get; }
    string Description { get; }
    TargetType[] AcceptedTargetTypes { get; }
    RiskLevel Risk { get; }
    bool CanExecute(ToolRequest request);
    Task<ToolResult> ExecuteAsync(ToolRequest request, IProgress<ToolProgress>? progress, CancellationToken ct);
}

public abstract class QiangToolBase : IQiangTool
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public virtual TargetType[] AcceptedTargetTypes { get; } = { TargetType.File, TargetType.Folder, TargetType.Window, TargetType.UiElement, TargetType.BrowserElement, TargetType.ScreenRegion };
    public abstract RiskLevel Risk { get; }
    public virtual bool CanExecute(ToolRequest request) => true;
    public abstract Task<ToolResult> ExecuteAsync(ToolRequest request, IProgress<ToolProgress>? progress, CancellationToken ct);

    protected readonly ToolServices Services;

    protected QiangToolBase(ToolServices services) => Services = services;

    protected ToolResult NeedPlatform(string what) =>
        ToolResult.Fail($"当前运行模式不支持该能力：缺少 {what}。请通过桌面端使用。");

    /// <summary>
    /// 执行看门狗（秒）。超时后执行器会取消 ct 并中止外部进程，而不是留下孤儿进程继续写文件。
    /// 接口不带这个成员（会波及全部工具与测试替身），执行器按 QiangToolBase 读取。
    /// </summary>
    public virtual int TimeoutSeconds => 120;
}

/// <summary>
/// 依赖外部引擎（FFmpeg / LibreOffice / Ghostscript / 7-Zip）的工具。
/// 一段 1080p 压制或一本大 PPT 转 PDF 都以分钟计，默认 120 秒必然误判为失败。
/// </summary>
public abstract class ExternalEngineTool : QiangToolBase
{
    protected ExternalEngineTool(ToolServices services) : base(services) { }

    public override int TimeoutSeconds => 1800;
}

/// <summary>Tool 注册中心。Task Router 只按 Id 调用，不依赖具体 Tool 类型。</summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, IQiangTool> _tools = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILog _log;

    public ToolRegistry(ILog log) => _log = log;

    public void Register(IQiangTool tool)
    {
        if (!_tools.TryAdd(tool.Id, tool))
            _log.Warn($"Tool Id 重复注册被忽略: {tool.Id}");
    }

    public void RegisterAll(IEnumerable<IQiangTool> tools)
    {
        foreach (var t in tools) Register(t);
    }

    public IQiangTool? TryGet(string id) => _tools.GetValueOrDefault(id);

    public IQiangTool Get(string id) =>
        _tools.GetValueOrDefault(id)
        ?? throw new InvalidOperationException($"未注册的工具: {id}");

    public IReadOnlyCollection<IQiangTool> All => _tools.Values.OrderBy(t => t.Id).ToList();

    public string DescribeForLlm()
    {
        var lines = _tools.Values.OrderBy(t => t.Id)
            .Select(t => $"- {t.Id} | {t.Name} | {t.Description}");
        return string.Join("\n", lines);
    }
}
