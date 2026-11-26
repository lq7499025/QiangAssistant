namespace QiangAssistant.Core;

/// <summary>
/// 设置 → AI 模型 的厂商预设：选中一家就把 Base URL / 模型 / 视觉模型一次性填好，用户只贴 Key。
/// 下面那三个框仍然留着，是给自建端点（自定义）用的——派生值不该逼用户重打，但也不能没处改。
/// </summary>
public sealed record LlmVendor(string Tag, string Name, string BaseUrl, string Model, string VisionModel, string Hint)
{
    /// <summary>视觉模型为空 = 这家没有视觉模型，「问屏幕」用不了（ScreenAskTool 按这个拦）。</summary>
    public bool HasVision => !string.IsNullOrWhiteSpace(VisionModel);

    /// <summary>预设列表，顺序就是下拉框顺序。</summary>
    public static readonly IReadOnlyList<LlmVendor> All =
    [
        new LlmVendor("zhipu", "智谱 GLM",
            "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", "glm-4v-flash",
            "文本和视觉都有，视觉 glm-4v-flash 免费，「问屏幕」能用。"),
        new LlmVendor("dashscope", "阿里云百炼",
            "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", "qwen-vl-plus",
            "通义千问，文本和视觉走同一个地址和 Key。"),
        new LlmVendor("deepseek", "DeepSeek",
            "https://api.deepseek.com", "deepseek-chat", "",
            "只有文本模型，「问屏幕」用不了；浏览器和话术理解照常。"),
    ];

    /// <summary>自定义：只放开那三个输入框，不覆盖任何值。</summary>
    public static readonly LlmVendor Custom = new("custom", "自定义（自己填地址）", "", "", "",
        "下面的地址和模型自己填，用于自建或代理端点。");

    public static LlmVendor Find(string? tag) => All.FirstOrDefault(v => v.Tag == tag) ?? Custom;

    /// <summary>按已存配置反推选了哪家；地址末尾有没有斜杠都算同一家，对不上就是自定义。</summary>
    public static LlmVendor Match(string baseUrl, string model, string visionModel) =>
        All.FirstOrDefault(v =>
            Same(v.BaseUrl, baseUrl) && Same(v.Model, model) && Same(v.VisionModel, visionModel)) ?? Custom;

    private static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
