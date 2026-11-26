using Xunit;
using QiangAssistant.Core;
using QiangAssistant.Tools.Tools;
using SkiaSharp;

namespace QiangAssistant.Tests;

/// <summary>视觉 Agent 重构后的纯逻辑单测：动作批提取 / 计划解析 / click_text 定位 / 帧差。</summary>
public class VisionAgentPlannerTests
{
    [Fact]
    public void 动作批_展开为多动作()
    {
        var resp = Json.Deserialize<Dictionary<string, object?>>(
            """{"thought":"搜索","actions":[{"action":"click","index":1},{"action":"type","text":"晴天"},{"action":"hotkey","key":"enter"}]}""");
        var acts = VisionAgentTool.ExtractActions(resp!);
        Assert.Equal(3, acts.Count);
        Assert.Equal("click", acts[0]["action"]!.ToString());
        Assert.Equal("晴天", acts[1]["text"]!.ToString());
        Assert.Equal("enter", acts[2]["key"]!.ToString());
    }

    [Fact]
    public void 动作批_超上限截断为5个()
    {
        var json = """{"actions":[""" + string.Join(",", Enumerable.Range(0, 8)
            .Select(i => $$"""{"action":"click","index":{{i}}}""")) + """]}""";
        var resp = Json.Deserialize<Dictionary<string, object?>>(json);
        Assert.Equal(5, VisionAgentTool.ExtractActions(resp!).Count);
    }

    [Fact]
    public void 单动作响应_原样回退()
    {
        var resp = Json.Deserialize<Dictionary<string, object?>>("""{"action":"finish","text":"done"}""");
        var acts = VisionAgentTool.ExtractActions(resp!);
        Assert.Single(acts);
        Assert.Equal("finish", acts[0]["action"]!.ToString());
    }

    [Fact]
    public void 动作批_空数组时回退单动作()
    {
        var resp = Json.Deserialize<Dictionary<string, object?>>("""{"action":"fail","text":"x","actions":[]}""");
        var acts = VisionAgentTool.ExtractActions(resp!);
        Assert.Single(acts);
        Assert.Equal("fail", acts[0]["action"]!.ToString());
    }

    [Fact]
    public void 计划steps_解析并截断为8()
    {
        var json = """{"thought":"计划","steps":[""" + string.Join(",", Enumerable.Range(0, 10)
            .Select(i => $$"""{"action":"open_app","app":"app{{i}}"}""")) + """]}""";
        var resp = Json.Deserialize<Dictionary<string, object?>>(json);
        var steps = VisionAgentTool.ExtractPlanSteps(resp!);
        Assert.Equal(8, steps.Count);
        Assert.Equal("open_app", steps[0]["action"]!.ToString());
    }

    [Fact]
    public void 计划steps_缺失时返回空()
    {
        var resp = Json.Deserialize<Dictionary<string, object?>>("""{"thought":"只有想法"}""");
        Assert.Empty(VisionAgentTool.ExtractPlanSteps(resp!));
    }

    [Fact]
    public void 文字定位_精确匹配优先于包含匹配()
    {
        var list = new List<Dictionary<string, object?>>
        {
            new() { ["x"] = 10, ["y"] = 20, ["text"] = "周杰伦的晴天" },
            new() { ["x"] = 30, ["y"] = 40, ["text"] = "晴天" },
        };
        Assert.Equal((30, 40), VisionAgentTool.FindTextTarget(list, "晴天"));
        Assert.Equal((10, 20), VisionAgentTool.FindTextTarget(list, "周杰伦"));
        Assert.Null(VisionAgentTool.FindTextTarget(list, "七里香"));
        Assert.Null(VisionAgentTool.FindTextTarget(list, ""));
    }

    [Fact]
    public void 帧差_相同图接近0_显著变化超阈值()
    {
        var pngA = SolidPng(100, 100, 100, 100, 100);
        var pngB = SolidPng(100, 100, 240, 240, 240);
        Assert.True(VisionAgentTool.FrameDiff(pngA, pngA) < 0.01);
        Assert.True(VisionAgentTool.FrameDiff(pngA, pngB) > FrameThresholdProxy());
    }

    /// <summary>与 FrameChangeThreshold 同量级的断言下界（灰阶 100→240 平均通道差应远超 2.0）。</summary>
    private static double FrameThresholdProxy() => 10.0;

    private static byte[] SolidPng(int w, int h, byte r, byte g, byte b)
    {
        using var bmp = new SKBitmap(w, h);
        bmp.Erase(new SKColor(r, g, b));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream();
        data.SaveTo(ms);
        return ms.ToArray();
    }
}
