namespace QiangAssistant.Core;

/// <summary>Skill 执行上下文：服务由组合根注入，参数来自路由/菜单。</summary>
public sealed class AppSkillContext
{
    public required ToolServices Services { get; init; }
    /// <summary>原始用户指令（决策与验证关键词用）。</summary>
    public string Task { get; init; } = "";
    public Dictionary<string, object?> Parameters { get; init; } = new();
    public IProgress<ToolProgress>? Progress { get; init; }
    public CancellationToken CancellationToken { get; init; } = CancellationToken.None;

    public ILog Log => Services.Log;
    public AppSettings Settings => Services.Settings;

    public string? Param(string key) =>
        Parameters.TryGetValue(key, out var v) && v is not null ? v.ToString() : null;
}

/// <summary>Skill 执行结果：不唯一时必须返回候选并 NeedsUserInput，不猜。</summary>
public sealed class AppSkillResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public string? ErrorCode { get; init; }
    public Dictionary<string, object?> Data { get; init; } = new();
    /// <summary>多候选（联系人/歌曲/文件夹/控件）。超过一个时调用方必须让用户选择。</summary>
    public List<Dictionary<string, object?>> Candidates { get; init; } = [];
    public bool NeedsUserInput { get; init; }
    public List<string> OutputFiles { get; init; } = [];
    public List<string> Warnings { get; init; } = [];

    public static AppSkillResult Ok(string message, Dictionary<string, object?>? data = null) =>
        new() { Success = true, Message = message, Data = data ?? new() };
    public static AppSkillResult Fail(string errorCode, string message) =>
        new() { Success = false, ErrorCode = errorCode, Message = message };
    public static AppSkillResult NeedsInput(string message, List<Dictionary<string, object?>> candidates) =>
        new() { Success = false, NeedsUserInput = true, Message = message, Candidates = candidates, ErrorCode = "AMBIGUOUS" };
}

/// <summary>
/// 应用技能：把「识别应用 → 前置条件 → 定位 → 动作 → 验证」固化为可复用流程，
/// 不让大模型每次从零猜完整流程。每个 Skill 通过 SkillTool 包装注册进 ToolRegistry。
/// </summary>
public interface IAppSkill
{
    string SkillId { get; }       // 如 netmusic.play
    string ApplicationId { get; } // 如 netease_music
    string DisplayName { get; }
    string Description { get; }
    RiskLevel RiskLevel { get; }
    Task<AppSkillResult> ExecuteAsync(AppSkillContext ctx, CancellationToken ct);
}

/// <summary>Skill 注册中心。SkillTool 按 SkillId 调用，路由不感知具体实现。</summary>
public sealed class AppSkillRegistry
{
    private readonly Dictionary<string, IAppSkill> _skills = new(StringComparer.OrdinalIgnoreCase);

    public void Register(IAppSkill skill)
    {
        if (!_skills.TryAdd(skill.SkillId, skill))
            throw new InvalidOperationException($"重复注册 AppSkill: {skill.SkillId}");
    }

    public IAppSkill? TryGet(string skillId) => _skills.GetValueOrDefault(skillId);
    public IReadOnlyCollection<IAppSkill> All => _skills.Values.ToList();
}
