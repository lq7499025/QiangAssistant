using Xunit;
using QiangAssistant.Core;

namespace QiangAssistant.Tests;

public class FileTypeDetectionTests
{
    [Theory]
    [InlineData("C:\\a.jpg", FileCategory.Image)]
    [InlineData("C:\\a.JPEG", FileCategory.Image)]
    [InlineData("C:\\a.webp", FileCategory.Image)]
    [InlineData("C:\\a.mp4", FileCategory.Video)]
    [InlineData("C:\\a.mov", FileCategory.Video)]
    [InlineData("C:\\a.pdf", FileCategory.Pdf)]
    [InlineData("C:\\a.docx", FileCategory.Word)]
    [InlineData("C:\\a.doc", FileCategory.Word)]
    [InlineData("C:\\a.zip", FileCategory.Archive)]
    [InlineData("C:\\a.7z", FileCategory.Archive)]
    [InlineData("C:\\a.rar", FileCategory.Archive)]
    [InlineData("C:\\a.mp3", FileCategory.Audio)]
    [InlineData("C:\\a.txt", FileCategory.Text)]
    [InlineData("C:\\a.unknownext", FileCategory.Other)]
    public void 识别常见扩展名(string path, FileCategory expected)
    {
        Assert.Equal(expected, FileTypes.Detect(path));
    }

    [Fact]
    public void 文件夹识别()
    {
        Assert.Equal(FileCategory.Folder, FileTypes.Detect(Path.GetTempPath()));
    }

}

public class TargetContextTests
{
    [Fact]
    public void 浏览器图片显示为网页图片()
    {
        var t = new TargetContext { TargetType = TargetType.BrowserElement, ImageUrl = "https://a/b.png" };
        Assert.Equal("网页图片", t.Display());
    }

    [Fact]
    public void 窗口显示标题()
    {
        var t = new TargetContext { TargetType = TargetType.Window, WindowTitle = "无标题 - 记事本" };
        Assert.Equal("无标题 - 记事本", t.Display());
    }

    [Fact]
    public void 文件显示文件名和类别()
    {
        var t = new TargetContext { TargetType = TargetType.File, FilePath = "D:\\dir\\001.mp4" };
        Assert.Equal("视频 · 001.mp4", t.Display());
    }

    [Theory]
    [InlineData("C:\\桌面\\照片.png", "图片")]
    [InlineData("C:\\桌面\\报表.xlsx", "Excel")]
    public void LocalFileDisplayIncludesUsefulCategory(string path, string expected)
    {
        var target = new TargetContext { TargetType = TargetType.File, FilePath = path, Source = "shell" };
        Assert.Contains(expected, target.Display());
    }

    [Fact]
    public void Describe_包含关键字段且OCR截断()
    {
        var t = new TargetContext
        {
            TargetType = TargetType.UiElement,
            ProcessName = "notepad",
            UiaName = "文本编辑器",
            OcrText = new string('长', 500),
        };
        var d = t.Describe();
        Assert.Equal("notepad", d["processName"]);
        Assert.Equal("UiElement", d["targetType"]);
        var ocr = (string?)d["ocrText"];
        Assert.NotNull(ocr);
        Assert.True(ocr!.Length <= 300);
    }
}

public class RiskLevelTests
{
    private class FakeTool(string id, RiskLevel risk) : IQiangTool
    {
        public string Id => id;
        public string Name => id;
        public string Description => "";
        public TargetType[] AcceptedTargetTypes => Array.Empty<TargetType>();
        public RiskLevel Risk => risk;
        public bool CanExecute(ToolRequest request) => true;
        public Task<ToolResult> ExecuteAsync(ToolRequest request, IProgress<ToolProgress>? p, CancellationToken ct) => Task.FromResult(ToolResult.Ok("x"));
    }

    [Fact]
    public void 覆盖参数升级为高风险()
    {
        var intent = new ParsedIntent { ToolId = "file.image.compress", Parameters = new() { ["overwrite"] = true } };
        var risk = SafetyChecker.EvaluateRisk(new FakeTool("file.image.compress", RiskLevel.Low), intent, new());
        Assert.Equal(RiskLevel.High, risk);
        Assert.True(SafetyChecker.RequiresConfirmation(risk));
    }

    [Fact]
    public void 付费类为最高风险()
    {
        var intent = new ParsedIntent { ToolId = "browser.submit_pay" };
        var risk = SafetyChecker.EvaluateRisk(new FakeTool("browser.submit_pay", RiskLevel.Low), intent, new());
        Assert.Equal(RiskLevel.Critical, risk);
    }

    [Fact]
    public void 低风险不需要确认()
    {
        var intent = new ParsedIntent { ToolId = "file.image.convert.jpg" };
        var risk = SafetyChecker.EvaluateRisk(new FakeTool("file.image.convert.jpg", RiskLevel.Low), intent, new());
        Assert.False(SafetyChecker.RequiresConfirmation(risk));
    }

    [Fact]
    public void 中风险需要确认()
    {
        var intent = new ParsedIntent { ToolId = "file.batch.rename" };
        var risk = SafetyChecker.EvaluateRisk(new FakeTool("file.batch.rename", RiskLevel.Medium), intent, new());
        Assert.True(SafetyChecker.RequiresConfirmation(risk));
    }

    [Fact]
    public void 确认文案优先使用Say()
    {
        var intent = new ParsedIntent { ToolId = "x", Say = "准备压缩 a.mp4，目标 50MB。" };
        var text = SafetyChecker.BuildConfirmText(intent, new(), "压缩视频");
        Assert.Equal("准备压缩 a.mp4，目标 50MB。", text);
    }
}

/// <summary>
/// 失败文案的取法。两条书写约定并存：ToolResult.Fail(text) 把文本放进 Error，
/// 结构化错误码（AMBIGUOUS / VERIFY_FAILED）把人类文案放 Message、码放 Error。
/// 只取 Error 就会把「AMBIGUOUS」端给用户（真实事故：网易云播放失败只回三个字母）。
/// </summary>
public class ToolResultFailureTextTests
{
    [Fact]
    public void 带错误码时给人看的是Message不是码()
    {
        var r = new ToolResult
        {
            Success = false,
            Error = "AMBIGUOUS",
            Message = "搜索「唯一 邓紫棋」有 3 个候选，请确认要播放哪一首：\n1. 唯一 - G.E.M.邓紫棋",
        };
        Assert.Equal(r.Message, r.FailureText());
        Assert.DoesNotContain("AMBIGUOUS", r.FailureText());
    }

    [Fact]
    public void Fail只给文本时也认得()
    {
        var r = ToolResult.Fail("FFmpeg 提取失败：文件不存在。");
        Assert.Equal("FFmpeg 提取失败：文件不存在。", r.FailureText());
    }

    [Fact]
    public void 两头都空也不能回空串()
    {
        var r = new ToolResult { Success = false };
        Assert.False(string.IsNullOrWhiteSpace(r.FailureText()));
    }

    [Fact]
    public void Message是空白时退回Error()
    {
        var r = new ToolResult { Success = false, Error = "路径不存在", Message = "   " };
        Assert.Equal("路径不存在", r.FailureText());
    }
}
