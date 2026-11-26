using Xunit;
using QiangAssistant.Core;

namespace QiangAssistant.Tests;

/// <summary>
/// 设置 → AI 模型 的厂商预设。选厂商要能一次填好三行，用户只贴 Key，
/// 所以预设本身必须和 Python 侧的调用方式（base_url + "/chat/completions"）对得上。
/// </summary>
public class LlmVendorTests
{
    [Fact]
    public void 出厂默认配置就是一家预设厂商()
    {
        // 首启动的用户不该看到一个「自定义」下拉框加三个空想法：默认值必须落在某家预设上。
        var s = new AppSettings();
        Assert.Equal("zhipu", LlmVendor.Match(s.LlmBaseUrl, s.LlmModel, s.VisionModel).Tag);
    }

    [Fact]
    public void 地址末尾有没有斜杠都算同一家()
    {
        Assert.Equal("zhipu", LlmVendor.Match("https://open.bigmodel.cn/api/paas/v4/", "glm-4-flash", "glm-4v-flash").Tag);
        Assert.Equal("zhipu", LlmVendor.Match("HTTPS://OPEN.BIGMODEL.CN/api/paas/v4", "glm-4-flash", "glm-4v-flash").Tag);
    }

    [Fact]
    public void 对不上任何预设就是自定义()
    {
        Assert.Equal("custom", LlmVendor.Match("http://127.0.0.1:8080/v1", "qwen2.5", "").Tag);
        // 模型名换了不该掉回自定义看不出来？换模型 = 换配置，本来就是自定义状态。
        Assert.Equal("custom", LlmVendor.Match("https://open.bigmodel.cn/api/paas/v4", "glm-4-plus", "glm-4v-flash").Tag);
    }

    [Fact]
    public void 按标签找厂商_未知标签回落自定义()
    {
        Assert.Equal("glm-4-flash", LlmVendor.Find("zhipu").Model);
        Assert.Same(LlmVendor.Custom, LlmVendor.Find("nope"));
        Assert.Same(LlmVendor.Custom, LlmVendor.Find(null));
    }

    [Theory]
    [InlineData("zhipu", true)]
    [InlineData("dashscope", true)]
    [InlineData("deepseek", false)]
    [InlineData("custom", false)]
    public void 视觉模型有没有_决定问屏幕能不能用(string tag, bool hasVision)
    {
        // 视觉模型为空时 ScreenAskTool 会当场说明原因，不会把截图发给一个认不了图的模型。
        Assert.Equal(hasVision, LlmVendor.Find(tag).HasVision);
    }

    [Fact]
    public void 预设地址都是能直接拼chat_completions的兼容端点()
    {
        foreach (var v in LlmVendor.All)
        {
            Assert.StartsWith("https://", v.BaseUrl);
            // agent/llm.py 拼的是 base_url + "/chat/completions"，所以地址要停在端点前缀上：
            // 智谱是 /api/paas/v4、百炼是 /compatible-mode/v1、DeepSeek 是裸域名（官方 curl 示例即如此）。
            Assert.DoesNotContain("/chat/completions", v.BaseUrl);
            Assert.False(v.BaseUrl.EndsWith('/'));
            Assert.DoesNotContain(" ", v.BaseUrl);
            Assert.NotEmpty(v.Model);
            Assert.NotEmpty(v.Name);
            Assert.NotEmpty(v.Hint);
            Assert.NotEmpty(v.Tag);
        }
        // 自定义不覆盖任何东西，否则选它会把用户手填的地址抹掉。
        Assert.Equal("", LlmVendor.Custom.BaseUrl);
        Assert.Equal("", LlmVendor.Custom.Model);
    }
}
