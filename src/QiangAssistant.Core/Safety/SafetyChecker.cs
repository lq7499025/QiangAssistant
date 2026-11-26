namespace QiangAssistant.Core;

/// <summary>
/// 安全确认机制。LOW 直接执行；MEDIUM/HIGH/CRITICAL 必须二次确认；默认取消不执行。
/// 第一版所有转换类操作输出新文件，不覆盖源文件。
/// </summary>
public static class SafetyChecker
{
    /// <summary>按工具 Id 评估风险级别（可在参数上叠加升级）。</summary>
    public static RiskLevel EvaluateRisk(IQiangTool? tool, ParsedIntent intent, List<TargetContext> targets)
    {
        var risk = tool?.Risk ?? RiskLevel.Medium;

        // 参数层升级
        if (intent.Parameters.TryGetValue("overwrite", out var ow) && IsTrue(ow)) risk = RiskLevel.High;
        if (intent.Parameters.TryGetValue("delete", out var del) && IsTrue(del)) risk = RiskLevel.High;
        if (intent.Parameters.TryGetValue("send", out var send) && IsTrue(send)) risk = RiskLevel.High;

        // 类别升级
        var id = intent.ToolId.ToLowerInvariant();
        if (id.Contains("send") || id.Contains("mail")) risk = Max(risk, RiskLevel.High);
        if (id.Contains("pay") || id.Contains("purchase") || id.Contains("publish") || id.Contains("submit"))
            risk = Max(risk, RiskLevel.Critical);
        if (id.Contains("shell") || id.Contains("run_command")) risk = Max(risk, RiskLevel.High);
        if (id.StartsWith("vision.")) risk = Max(risk, RiskLevel.High);
        // 抖音只读原则：任何发布/上传/删除类工具（即使被误注册）直接拉到 CRITICAL，且不应存在
        if (id.StartsWith("douyin.") && (id.Contains("publish") || id.Contains("upload") || id.Contains("delete") || id.Contains("like") || id.Contains("comment") || id.Contains("follow")))
            risk = RiskLevel.Critical;

        return risk;
    }

    public static bool RequiresConfirmation(RiskLevel risk) => risk >= RiskLevel.Medium;

    public static string BuildConfirmText(ParsedIntent intent, List<TargetContext> targets, string toolName)
    {
        if (!string.IsNullOrWhiteSpace(intent.Say)) return intent.Say;
        var target = targets.Count > 0 ? targets[0].Display() : "";
        return string.IsNullOrEmpty(target)
            ? $"准备执行：{toolName}，是否继续？"
            : $"准备对「{target}」执行：{toolName}，是否继续？";
    }

    private static bool IsTrue(object? v) => v is bool b ? b : (v?.ToString()?.Equals("true", StringComparison.OrdinalIgnoreCase) ?? false);

    private static RiskLevel Max(RiskLevel a, RiskLevel b) => (RiskLevel)Math.Max((int)a, (int)b);
}
