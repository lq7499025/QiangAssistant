using QiangAssistant.Core;
using QiangAssistant.Tools.Tools;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 看门狗时长的约束测试。执行器过去写死 120 秒，压一段 1080p 或转一本大 PPT 必然「超时失败」，
/// 而外部进程因为拿到 CancellationToken.None 还在继续写盘——两头都不对，所以这里锁住。
/// </summary>
public sealed class ToolTimeoutTests
{
    private static ToolServices Services() => new()
    {
        Log = new StubLog(),
        Settings = new AppSettings { EverythingPath = @"C:\disabled" },
    };

    private static int TimeoutOf(string toolId) =>
        Assert.IsAssignableFrom<QiangToolBase>(ToolFactory.CreateDefault(Services()).Get(toolId)).TimeoutSeconds;

    [Theory]
    [InlineData("file.video.compress")]
    [InlineData("file.video.trim")]
    [InlineData("file.word_to_pdf")]
    [InlineData("file.pdf_compress")]
    [InlineData("file.unzip.here")]
    public void 外部引擎类工具_看门狗放宽到半小时(string toolId) =>
        Assert.Equal(1800, TimeoutOf(toolId));

    [Theory]
    [InlineData("file.image.compress")]
    [InlineData("file.batch.rename")]
    [InlineData("file.open_folder")]
    public void 进程内工具_保持默认看门狗(string toolId) =>
        Assert.Equal(120, TimeoutOf(toolId));

    private sealed class StubLog : ILog
    {
        public void Debug(string msg) { }
        public void Info(string msg) { }
        public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }
}
