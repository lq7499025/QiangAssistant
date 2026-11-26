using System.Text.Json;
using Xunit;
using QiangAssistant.Core;

namespace QiangAssistant.Tests;

/// <summary>
/// 参数读取。三个下发方给的值都不是工具声明的类型：文件操作界面把数字校验完仍以字符串下发，
/// CLI 下发 JsonElement，LLM 路由归一化后下发 long。这里兜住全部来源——
/// 真实事故：压缩视频填「目标体积 10MB」被静默丢掉，ffmpeg 走了 crf 24 兜底，出 24MB 还报成功。
/// </summary>
public class ToolParamReadTests
{
    private static ToolRequest Req(params (string Key, object? Value)[] items)
    {
        var r = new ToolRequest();
        foreach (var (k, v) in items) r.Parameters[k] = v;
        return r;
    }

    [Fact]
    public void 可空类型要能读字符串数字()
    {
        // T = double?：以前 typeof(T) != typeof(double)，解析分支全不命中，异常又被吞掉，值就这么没了
        Assert.Equal(10, Req(("targetSizeMB", "10")).GetParam<double?>("targetSizeMB", null));
        Assert.Equal(10.5, Req(("targetSizeMB", "10.5")).GetParam<double?>("targetSizeMB", null));
        Assert.Equal(500, Req(("targetKB", "500")).GetParam<int?>("targetKB", null));
        Assert.True(Req(("flag", "true")).GetParam<bool?>("flag", null));
    }

    [Fact]
    public void 各种下发方的值形状都要能读()
    {
        using var doc = JsonDocument.Parse("""{"targetSizeMB":10,"fps":24,"name":"abc"}""");
        var cli = Req(
            ("targetSizeMB", doc.RootElement.GetProperty("targetSizeMB")),
            ("fps", doc.RootElement.GetProperty("fps")),
            ("name", doc.RootElement.GetProperty("name")));
        Assert.Equal(10, cli.GetParam<double?>("targetSizeMB", null));
        Assert.Equal(24, cli.GetParam<int?>("fps", null));
        Assert.Equal("abc", cli.GetParam<string?>("name", null));

        // LLM 路由归一化：整数存成 long
        Assert.Equal(10d, Req(("targetSizeMB", (long)10)).GetParam<double?>("targetSizeMB", null));
        Assert.Equal(10, Req(("fps", (long)10)).GetParam<int?>("fps", null));
    }

    [Fact]
    public void 非空类型的老行为不变()
    {
        Assert.Equal(30, Req(("fps", "30")).GetParam("fps", 0));
        Assert.Equal(1.5, Req(("x", "1.5")).GetParam("x", 0d));
        Assert.True(Req(("keep", "true")).GetParam("keep", false));
        Assert.Equal(7, Req(("x", (long)7)).GetParam("x", 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("10MB")]
    public void 读不出来的值要用默认值而不是硬猜(string junk)
    {
        // 留空 = 不下发（界面就是这么约定的）；垃圾字符串不能被当成 0 使出去
        Assert.Null(Req(("targetSizeMB", junk)).GetParam<double?>("targetSizeMB", null));
        Assert.Equal(24, Req(("fps", junk)).GetParam("fps", 24));
    }

    [Fact]
    public void 缺失的键返回调用方给的默认值()
    {
        Assert.Null(Req().GetParam<double?>("targetSizeMB", null));
        Assert.Equal(95, Req().GetParam("quality", 95));
        // 显式存了 null（界面「留空不下发」传的就是 null）也走默认值
        Assert.Null(Req(("targetSizeMB", null)).GetParam<double?>("targetSizeMB", null));
    }
}
