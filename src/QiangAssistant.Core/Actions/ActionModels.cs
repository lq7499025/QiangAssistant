namespace QiangAssistant.Core;

/// <summary>
/// 验证步骤：动作执行后如何客观地确认结果。类型：
/// process_running / window_title_contains / ui_exists / ui_text_contains /
/// file_exists / url_contains / element_playing / none
/// </summary>
public sealed class VerificationStep
{
    public string Type { get; init; } = "none";
    public string? Expected { get; init; }
    /// <summary>验证目标：hwnd / appId / 文件路径 / URL 等，由验证器解释。</summary>
    public string? Target { get; init; }
    public int TimeoutMs { get; init; } = 5000;

    public static VerificationStep None() => new() { Type = "none" };
}

/// <summary>统一动作模型：AppSkill / UI 工具生成的最小可执行单元。</summary>
public sealed class ActionStep
{
    public string StepId { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string TargetApp { get; init; } = "";
    /// <summary>activate / click / double_click / type / select / scroll / hotkey / wait / close / verify。</summary>
    public string ActionType { get; init; } = "";
    /// <summary>定位器：UIA 查询 JSON、ref、坐标或文字。</summary>
    public string? Locator { get; init; }
    public Dictionary<string, object?> Arguments { get; init; } = new();
    public RiskLevel RiskLevel { get; init; } = RiskLevel.Low;
    public bool RequiresConfirmation { get; init; }
    public VerificationStep? Verification { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
    public int MaxRetries { get; init; } = 1;
}

/// <summary>统一执行结果：失败必须可解释（ErrorCode）、可重试、可请求用户输入。</summary>
public sealed class ActionResult
{
    public bool Success { get; init; }
    public string State { get; init; } = "";
    public string? Message { get; init; }
    public string? ErrorCode { get; init; }
    public Dictionary<string, object?> Data { get; init; } = new();
    public string[] EvidenceFiles { get; init; } = [];
    public bool CanRetry { get; init; }
    public bool NeedsUserInput { get; init; }

    public static ActionResult Ok(string message, Dictionary<string, object?>? data = null) =>
        new() { Success = true, State = "completed", Message = message, Data = data ?? new() };
    public static ActionResult Fail(string errorCode, string message, bool canRetry = false, bool needsUserInput = false) =>
        new() { Success = false, State = "failed", ErrorCode = errorCode, Message = message, CanRetry = canRetry, NeedsUserInput = needsUserInput };
    public static ActionResult NeedsInput(string message, Dictionary<string, object?>? data = null) =>
        new() { Success = false, State = "needs_user_input", Message = message, NeedsUserInput = true, Data = data ?? new() };
}
