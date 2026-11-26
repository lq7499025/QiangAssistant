using Xunit;
using QiangAssistant.Core;
using QiangAssistant.Tools.Tools;

namespace QiangAssistant.Tests;

public class TaskRouterTests
{
    private static (TaskRouter Router, List<TargetContext> Targets, List<string> Files) Setup(params string[] files)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var targets = files.Select(f => new TargetContext
        {
            TargetType = FileTypes.Detect(f) == FileCategory.Folder ? TargetType.Folder : TargetType.File,
            FilePath = f,
            FilePaths = files.ToList(),
        }).ToList();
        return (router, targets, files.ToList());
    }

    private class FileLoggerStub : ILog
    {
        public void Debug(string msg) { }
        public void Info(string msg) { }
        public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    [Theory]
    [InlineData("压到 50M", new[] { "D:\\video.mp4" }, "file.video.compress", 50.0)]
    [InlineData("把这个视频压缩一下", new[] { "D:\\video.mov" }, "file.video.compress", null)]
    public void 视频压缩(string text, string[] files, string toolId, double? size)
    {
        var (router, targets, fs) = Setup(files);
        var intent = router.Parse(text, targets, fs);
        Assert.NotNull(intent);
        Assert.Equal(toolId, intent!.ToolId);
        if (size is not null)
            Assert.Equal(size.Value, (double)intent.Parameters["targetSizeMB"]!, precision: 1);
    }

    [Fact]
    public void 图片压缩_带质量()
    {
        var (router, targets, files) = Setup("C:\\a.png");
        var intent = router.Parse("压缩这张图片 质量70", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.image.compress", intent!.ToolId);
        Assert.Equal(70, intent.Parameters.GetValueOrDefault("quality"));
    }

    [Theory]
    [InlineData("转成 png", "file.image.convert.png")]
    [InlineData("转 webp", "file.image.convert.webp")]
    [InlineData("转JPG", "file.image.convert.jpg")]
    [InlineData("转成 bmp", "file.image.convert.bmp")]
    [InlineData("转为 tiff", "file.image.convert.tiff")]
    [InlineData("转 tif", "file.image.convert.tiff")]
    public void 图片转格式(string text, string toolId)
    {
        var (router, targets, files) = Setup("C:\\a.png");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal(toolId, intent!.ToolId);
    }

    [Fact]
    public void 批量重命名_提取模式()
    {
        var (router, targets, files) = Setup("C:\\a.jpg", "C:\\b.jpg", "C:\\c.jpg");
        var intent = router.Parse("批量重命名 格式：产品图_{序号}", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.batch.rename", intent!.ToolId);
        Assert.Equal("产品图_{序号}", intent.Parameters.GetValueOrDefault("pattern"));
    }

    [Fact]
    public void 解压_到新文件夹()
    {
        var (router, targets, files) = Setup("C:\\a.zip");
        var intent = router.Parse("解压到新文件夹", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.unzip.subfolder", intent!.ToolId);
    }

    [Fact]
    public void Word转PDF()
    {
        var (router, targets, files) = Setup("C:\\a.docx");
        var intent = router.Parse("转成 pdf", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.word_to_pdf", intent!.ToolId);
    }

    /// <summary>
    /// Excel/PPT 的「转 PDF」不能再挂到 file.word_to_pdf 上：那条名义上是 Word，
    /// 只是恰好能跑别的，一旦它被改名或加校验，全部办公文档转换会一起塌。
    /// </summary>
    [Theory]
    [InlineData("C:\\表.xlsx", "转成 pdf", "file.office_to_pdf")]
    [InlineData("C:\\旧表.xls", "转为PDF", "file.office_to_pdf")]
    [InlineData("C:\\演示.pptx", "转 pdf", "file.office_to_pdf")]
    public void 办公文档转PDF走通用入口(string file, string text, string toolId)
    {
        var (router, targets, files) = Setup(file);
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal(toolId, intent!.ToolId);
        Assert.Equal($"准备把 {Path.GetFileName(file)} 转成 PDF。", intent.Say);
    }

    [Theory]
    [InlineData("C:\\表.xlsx", "导出 csv", "file.excel_to_csv")]
    [InlineData("C:\\表.xlsx", "转成CSV", "file.excel_to_csv")]
    [InlineData("C:\\数据.csv", "转成 excel", "file.csv_to_xlsx")]
    [InlineData("C:\\数据.csv", "转为xlsx", "file.csv_to_xlsx")]
    public void CSV与Excel互转按扩展名分诊(string file, string text, string toolId)
    {
        var (router, targets, files) = Setup(file);
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal(toolId, intent!.ToolId);
    }

    /// <summary>CSV 说「转 PDF」仍走办公文档入口（.csv 归在 Excel 类别里），不能被 CSV 规则抢走。</summary>
    [Fact]
    public void CSV转PDF仍走办公入口()
    {
        var (router, targets, files) = Setup("C:\\数据.csv");
        var intent = router.Parse("转成 pdf", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.office_to_pdf", intent!.ToolId);
    }

    [Fact]
    public void 表格转CSV话术说明按工作表分文件()
    {
        var (router, targets, files) = Setup("C:\\表.xlsx");
        var intent = router.Parse("导出 csv", targets, files);
        Assert.NotNull(intent);
        Assert.Contains("每个工作表单独成一个文件", intent!.Say);
        Assert.DoesNotContain("只导出第一个", intent.Say);
    }

    [Fact]
    public void PDF转Word()
    {
        var (router, targets, files) = Setup("C:\\a.pdf");
        var intent = router.Parse("转 word", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.pdf_to_word", intent!.ToolId);
    }

    /// <summary>PDF 页级操作的话术分流（阶段 3-A）。每条都要有自己的归属，不能全落到「转图片」。</summary>
    [Theory]
    [InlineData("把这份pdf拆成单页", "file.pdf_split")]
    [InlineData("每页一个文件", "file.pdf_split")]
    [InlineData("删除第3页", "file.pdf_remove_pages")]
    [InlineData("去掉 2-5 页", "file.pdf_remove_pages")]
    [InlineData("只要前2页", "file.pdf_extract_pages")]
    [InlineData("提取第 1 页", "file.pdf_extract_pages")]
    [InlineData("加上页码", "file.pdf_page_numbers")]
    [InlineData("加水印：内部资料", "file.pdf_watermark")]
    [InlineData("转成图片", "file.pdf_to_images")]
    [InlineData("逐页存成图片", "file.pdf_to_images")]
    [InlineData("每页存一张图", "file.pdf_to_images")]
    [InlineData("压缩成图片", "file.pdf.fast.compress")]
    [InlineData("去掉水印", "file.pdf.fast.watermark")]
    [InlineData("拉伸铺满", "file.pdf.fast.stretch")]
    [InlineData("解除密码", "file.pdf.fast.unlock")]
    public void PDF页级操作各归其位(string text, string toolId)
    {
        var (router, targets, files) = Setup("C:\\a.pdf");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal(toolId, intent!.ToolId);
        // 四个极速工具是拖入即直接执行，开场用「正在本地」；其余是需要先确认的操作，用「准备」
        var expected = toolId.StartsWith("file.pdf.fast.") ? "正在本地" : "准备";
        Assert.StartsWith(expected, intent.Say);
    }

    [Fact]
    public void PDF页码话术把写法原样交给工具()
    {
        var (router, targets, files) = Setup("C:\\a.pdf");
        Assert.Equal("1-2", router.Parse("只要前2页", targets, files)!.Parameters["pages"]);
        Assert.Equal("2-5", router.Parse("去掉 2-5 页", targets, files)!.Parameters["pages"]);
        Assert.Equal("2、5", router.Parse("把 2、5 页单独提取出来", targets, files)!.Parameters["pages"]);
    }

    [Fact]
    public void 倒数几页不猜_退回菜单而不是删错页()
    {
        // 「后 3 页」没有对应的规格写法；裸抓数字会变成「第 3 页」，正好删掉用户想留的
        var (router, targets, files) = Setup("C:\\a.pdf");
        Assert.Null(router.Parse("删掉后3页", targets, files));
    }

    [Fact]
    public void 水印话术把文字带进参数()
    {
        var (router, targets, files) = Setup("C:\\a.pdf");
        Assert.Equal("内部资料", router.Parse("加水印：内部资料", targets, files)!.Parameters["text"]);
        // 没说要写什么就不猜：留空，由工具回一句「请先填写水印文字」
        Assert.Equal("", router.Parse("给这份pdf加水印", targets, files)!.Parameters["text"]);
    }

    [Fact]
    public void 压缩PDF没提图片时仍走原来那条()
    {
        // 「压缩成图片」现在走浏览器本地的极速压缩工具箱，不能因为都带「压缩」就抢走普通压缩
        var (router, targets, files) = Setup("C:\\a.pdf");
        Assert.Equal("file.pdf_compress", router.Parse("压缩这个pdf", targets, files)!.ToolId);
        Assert.Equal("file.pdf.fast.compress", router.Parse("压缩成图片", targets, files)!.ToolId);
        // 图片侧照旧：给 PDF 让路不能把真图片的「压缩成 JPG」也一起让掉
        var (r2, t2, f2) = Setup("C:\\a.png");
        Assert.Equal("file.image.compress", r2.Parse("压缩这张图片", t2, f2)!.ToolId);
        Assert.Equal("file.image.compress", r2.Parse("压缩成 JPG", t2, f2)!.ToolId);
    }

    [Fact]
    public void 输入文字到控件()
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var targets = new List<TargetContext> { new() { TargetType = TargetType.UiElement, ScreenRect = new RectI(10, 10, 100, 20) } };
        var intent = router.Parse("输入：你好，我是强哥小秘。", targets, new());
        Assert.NotNull(intent);
        Assert.Equal("win.input_text", intent!.ToolId);
        Assert.Equal("你好，我是强哥小秘。", intent.Parameters.GetValueOrDefault("text"));
    }

    [Fact]
    public void OCR_读取屏幕文字()
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var targets = new List<TargetContext> { new() { TargetType = TargetType.ScreenRegion } };
        var intent = router.Parse("读取这里的文字", targets, new());
        Assert.NotNull(intent);
        Assert.Equal("ocr.read_region_text", intent!.ToolId);
    }

    [Fact]
    public void 浏览器_打开URL()
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var intent = router.Parse("打开 https://example.com", new(), new());
        Assert.NotNull(intent);
        Assert.Equal("browser.open_url", intent!.ToolId);
        Assert.Equal("https://example.com", intent.Parameters.GetValueOrDefault("url"));
    }

    [Fact]
    public void 浏览器_搜索()
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var intent = router.Parse("搜索 强哥小秘", new(), new());
        Assert.NotNull(intent);
        Assert.Equal("browser.open_url", intent!.ToolId);
        Assert.Contains("bing.com", intent.Parameters.GetValueOrDefault("url")!.ToString());
    }

    /// <summary>
    /// 网页域的多段命令必须走 DOM 快车道：判成桌面视觉循环就等于每一步都截图重算，
    /// 用户嫌慢正是这么排出来的（抖音那句是原始报障原话）。
    /// </summary>
    [Theory]
    [InlineData("打开抖音网页版，播放罗永浩的最新的抖音视频")]
    [InlineData("打开浏览器搜一下杭州天气然后点开第一条结果")]
    [InlineData("去b站搜索老罗的采访，播放最新的一条")]
    // 真实报障原话（2026-09-25）：没有「然后」这类连接词，判据得看有没有第二件事，
    // 否则会被 douyin.search 接单，把「播放他的最新视频」整截打进搜索框。
    [InlineData("打开抖音网页版，搜索罗永浩，播放他的最新视频")]
    [InlineData("打开抖音网页版，搜索罗永浩并播放他的最新视频")]
    public void 网页多段命令_走DOM快车道(string text)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var intent = router.Parse(text, new(), new());
        Assert.Equal("browser.run_steps", intent!.ToolId);
        Assert.Equal(text, intent.Parameters.GetValueOrDefault("task"));
    }

    /// <summary>单步网页动作有确定性工具，不能被快车道抢走（抢走要多烧一次模型，还慢）。</summary>
    [Theory]
    [InlineData("打开 https://example.com", "browser.open_url")]
    [InlineData("搜索 强哥小秘", "browser.open_url")]
    [InlineData("打开抖音网页版", "douyin.open")]
    [InlineData("在抖音搜索罗永浩", "douyin.search")]
    [InlineData("打开网易云音乐，播放邓紫棋唱的唯一", "netmusic.play")]
    public void 单步与非网页任务_不被快车道抢走(string text, string expected)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        Assert.Equal(expected, router.Parse(text, new(), new())!.ToolId);
    }

    [Fact]
    public void 录屏_开始与停止()
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        Assert.Equal("win.start_recording", router.Parse("开始录屏", new(), new())!.ToolId);
        Assert.Equal("win.stop_recording", router.Parse("停止录屏", new(), new())!.ToolId);
    }

    [Theory]
    [InlineData("打开网易云音乐，播放邓紫棋唱的唯一")]
    [InlineData("打开网易云音乐播放邓紫棋的唯一")]
    [InlineData("播放邓紫棋的唯一")]
    [InlineData("放一首邓紫棋的唯一")]
    [InlineData("播放周杰伦的稻香")]
    public void 网易云播放路由到确定性Skill(string text)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var intent = router.Parse(text, new(), new());
        Assert.NotNull(intent);
        Assert.Equal("netmusic.play", intent!.ToolId);
    }

    [Fact]
    public void 播放音乐这类泛称不走网易云Skill()
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        Assert.NotEqual("netmusic.play", router.Parse("播放音乐", new(), new())?.ToolId);
        Assert.NotEqual("netmusic.play", router.Parse("打开抖音播放罗永浩的视频", new(), new())?.ToolId);
    }

    /// <summary>
    /// 桌面应用（不是网页）的复合播放任务仍然只有视觉循环能做多步鼠标键盘。
    /// 网页版抖音曾经也落在这里——每一步截图重算，就是用户报的"过分慢"。
    /// </summary>
    [Theory]
    [InlineData("用qq音乐播放晴天")]
    public void 桌面应用的复合播放任务仍路由到视觉Agent(string text)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new FileLoggerStub(), Settings = new AppSettings() }));
        var intent = router.Parse(text, new(), new());
        Assert.NotNull(intent);
        Assert.Equal("vision.agent", intent!.ToolId);
    }

    [Fact]
    public void 拖入文件_无指令_返回null交给菜单()
    {
        var (router, targets, files) = Setup("C:\\a.jpg");
        Assert.Null(router.Parse("", targets, files));
    }

    [Fact]
    public void 未注册工具_返回null()
    {
        var (router, targets, files) = Setup("C:\\a.xyz");
        // 未知类型 + 无匹配动词 → null（文件菜单接管）
        Assert.Null(router.Parse("", targets, files));
    }
}

public class AssistantRouterTests
{
    private static TaskRouter NewRouter()
        => new(ToolFactory.CreateDefault(new ToolServices { Log = new SilentLog(), Settings = new AppSettings() }));

    private class SilentLog : ILog
    {
        public void Debug(string msg) { } public void Info(string msg) { } public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    [Theory]
    [InlineData("把我刚复制的这段话润色一下")]
    [InlineData("翻译剪贴板里的内容")]
    [InlineData("总结一下刚复制的内容")]
    public void 剪贴板AI指令(string text)
    {
        var intent = NewRouter().Parse(text, new(), new());
        Assert.NotNull(intent);
        Assert.Equal("clip.ask", intent!.ToolId);
        Assert.False(string.IsNullOrWhiteSpace(intent.Parameters.GetValueOrDefault("instruction")?.ToString()));
    }

    [Theory]
    [InlineData("这个报错是什么意思")]
    [InlineData("为什么报错")]
    [InlineData("这个页面是什么")]
    public void 屏幕问答指令(string text)
    {
        var intent = NewRouter().Parse(text, new(), new());
        Assert.NotNull(intent);
        Assert.Equal("screen.ask", intent!.ToolId);
    }

    [Fact]
    public void 音量调到百分比()
    {
        var intent = NewRouter().Parse("音量调到 30%", new(), new());
        Assert.NotNull(intent);
        Assert.Equal("sys.volume", intent!.ToolId);
        Assert.Equal("set", intent.Parameters["action"]!.ToString());
        Assert.Equal(30, Convert.ToInt32(intent.Parameters["percent"]));
    }

    [Theory]
    [InlineData("声音小一点", "down")]
    [InlineData("声音大一点", "up")]
    [InlineData("静音", "mute")]
    public void 音量增减与静音(string text, string action)
    {
        var intent = NewRouter().Parse(text, new(), new());
        Assert.NotNull(intent);
        Assert.Equal("sys.volume", intent!.ToolId);
        Assert.Equal(action, intent.Parameters["action"]!.ToString());
    }

    [Theory]
    [InlineData("下一首", "next")]
    [InlineData("上一首", "prev")]
    [InlineData("暂停音乐", "play_pause")]
    public void 媒体控制指令(string text, string action)
    {
        var intent = NewRouter().Parse(text, new(), new());
        Assert.NotNull(intent);
        Assert.Equal("sys.media", intent!.ToolId);
        Assert.Equal(action, intent.Parameters["action"]!.ToString());
    }

    [Fact]
    public void 找大文件_带数量()
    {
        var intent = NewRouter().Parse("帮我找出最大的 20 个文件", new(), new());
        Assert.NotNull(intent);
        Assert.Equal("file.find_large", intent!.ToolId);
        Assert.Equal(20, Convert.ToInt32(intent.Parameters["limit"]));
    }

    [Fact]
    public void 动作类指令不会被误判为屏幕问答()
    {
        var intent = NewRouter().Parse("打开记事本", new(), new());
        Assert.NotNull(intent);
        Assert.NotEqual("screen.ask", intent!.ToolId);
    }
}

public class VideoEditRouterTests
{
    private static (TaskRouter Router, List<TargetContext> Targets, List<string> Files) Setup(string file)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new SilentLog2(), Settings = new AppSettings() }));
        var targets = new List<TargetContext> { new() { TargetType = TargetType.File, FilePath = file, FilePaths = new() { file } } };
        return (router, targets, new List<string> { file });
    }

    private class SilentLog2 : ILog
    {
        public void Debug(string msg) { } public void Info(string msg) { } public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    [Fact]
    public void 截取前15秒()
    {
        var (router, targets, files) = Setup("D:\a.mp4");
        var intent = router.Parse("帮我截取这个视频的前15秒", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.trim", intent!.ToolId);
        Assert.Null(intent.Parameters.GetValueOrDefault("startSec"));
        Assert.Equal("15", intent.Parameters["durationSec"]!.ToString());
    }

    [Fact]
    public void 规则读出参数时不再问大模型_只撞触发词时照旧问()
    {
        // 数字来自用户自己的用词，大模型只会添错：「前10秒」两次被解成 startSec=10（= 从第 10 秒起）
        var (router, targets, files) = Setup("D:\a.mp4");
        Assert.True(TaskRouter.RuleReadParams(router.Parse("截取前10秒", targets, files)));
        Assert.True(TaskRouter.RuleReadParams(router.Parse("压缩到 50M", targets, files)));
        Assert.True(TaskRouter.RuleReadParams(router.Parse("从10秒到30秒截取一段", targets, files)));

        // 只命中动作、没读出数字 → 不拦大模型（它可能补上「十秒左右」这类规则没覆盖的说法）
        Assert.False(TaskRouter.RuleReadParams(router.Parse("提取音频", targets, files)));
        Assert.False(TaskRouter.RuleReadParams(router.Parse("截取一段", targets, files)));

        // 非文件类工具与大模型无关，一律不在这条路上拦
        Assert.False(TaskRouter.RuleReadParams(null));
        Assert.False(TaskRouter.RuleReadParams(new ParsedIntent { ToolId = "wechat.send", Parameters = new() { ["contact"] = "文件传输助手" } }));
        // 值是 null 的参数（规则没匹配到）不算读出来了
        Assert.False(TaskRouter.RuleReadParams(new ParsedIntent { ToolId = "file.audio.compress", Parameters = new() { ["file"] = "a.mp3", ["targetKB"] = null } }));
    }

    [Fact]
    public void 从10秒到30秒()
    {
        var (router, targets, files) = Setup("D:\a.mp4");
        var intent = router.Parse("从10秒到30秒截取一段", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.trim", intent!.ToolId);
        Assert.Equal("10", intent.Parameters["startSec"]!.ToString());
        Assert.Equal("30", intent.Parameters["endSec"]!.ToString());
    }

    [Fact]
    public void 去掉前5秒()
    {
        var (router, targets, files) = Setup("D:\a.mp4");
        var intent = router.Parse("把这个视频去掉前5秒", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.trim", intent!.ToolId);
        Assert.Equal("5", intent.Parameters["startSec"]!.ToString());
    }

    [Theory]
    [InlineData("帮我把这个视频降噪")]
    [InlineData("消除背景噪声")]
    public void 降噪指令(string text)
    {
        var (router, targets, files) = Setup("D:\a.mp4");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.denoise", intent!.ToolId);
    }

    [Theory]
    [InlineData("视频声音太小了，提高音量")]
    [InlineData("帮我把音量加大")]
    public void 提高音量指令(string text)
    {
        var (router, targets, files) = Setup("D:\a.mp4");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.volume", intent!.ToolId);
        Assert.Equal(false.ToString().ToLower(), intent.Parameters["normalize"]!.ToString()!.ToLower());
    }

    [Fact]
    public void 响度标准化()
    {
        var (router, targets, files) = Setup("D:\a.mp4");
        var intent = router.Parse("帮我把这个视频响度标准化", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.volume", intent!.ToolId);
        Assert.Equal(true.ToString(), intent.Parameters["normalize"]!.ToString());
    }

    [Fact]
    public void 分贝增益大小写都要认()
    {
        var (router, targets, files) = Setup("D:\a.mp4");
        var intent = router.Parse("音量提高 6DB", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.volume", intent!.ToolId);
        Assert.Equal(6d, Convert.ToDouble(intent.Parameters["gainDb"], System.Globalization.CultureInfo.InvariantCulture), 1);
    }

    [Theory]
    [InlineData("打开 D 盘", @"D:\")]
    [InlineData("打开D盘的资料文件夹", @"D:\资料")]
    public void RoutesFolderCommandsBeforeGenericAppLaunch(string text, string expected)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(
            new ToolServices { Log = new SilentLog2(), Settings = new AppSettings() }));

        var intent = router.Parse(text, [], []);

        Assert.NotNull(intent);
        Assert.Equal("file.open_folder", intent!.ToolId);
        Assert.Equal(expected, intent.Parameters["path"]);
    }
}

public class VideoExtendedRouterTests
{
    private class SilentLog3 : ILog
    {
        public void Debug(string msg) { } public void Info(string msg) { } public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    private static (TaskRouter Router, List<TargetContext> Targets, List<string> Files) Setup(string file = "D:\a.mp4")
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(new ToolServices { Log = new SilentLog3(), Settings = new AppSettings() }));
        var targets = new List<TargetContext> { new() { TargetType = TargetType.File, FilePath = file, FilePaths = new() { file } } };
        return (router, targets, new List<string> { file });
    }

    [Fact]
    public void 时间格式截取_0030到0115()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("截取 00:30 到 01:15", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.trim", intent!.ToolId);
        Assert.Equal(30, Convert.ToDouble(intent.Parameters["startSec"], System.Globalization.CultureInfo.InvariantCulture), 1);
        Assert.Equal(75, Convert.ToDouble(intent.Parameters["endSec"], System.Globalization.CultureInfo.InvariantCulture), 1);
    }

    [Fact]
    public void 去掉最后10秒()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("去掉最后10秒", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.trim", intent!.ToolId);
        Assert.Equal("10", intent.Parameters["trimEndSec"]!.ToString());
    }

    [Theory]
    [InlineData("把这个视频旋转90度", "cw90")]
    [InlineData("水平镜像", "hflip")]
    public void 旋转镜像(string text, string mode)
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.rotate", intent!.ToolId);
        Assert.Equal(mode, intent.Parameters["mode"]!.ToString());
    }

    [Theory]
    [InlineData("转成avi")]
    [InlineData("帮我转flv")]
    [InlineData("转 ts")]
    public void 转格式扩展(string text)
    {
        var (router, targets, files) = Setup("D:\a.mov");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.convert", intent!.ToolId);
        Assert.NotEmpty(intent.Parameters["format"]!.ToString()!);
    }

    [Fact]
    public void 转文字已下线_不给假路由()
    {
        var (router, targets, files) = Setup();
        // 语音模型要 460MB，安装包里不带；这条能力整个撤掉，宁可回菜单也不把用户导去一个跑不通的工具
        Assert.Null(router.Parse("帮我把这个视频转文字", targets, files));
    }

    [Fact]
    public void 复合指令_降噪加大音量再压缩()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("帮我降噪，然后加大音量，再压缩到100M", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.process", intent!.ToolId);
        var ops = Assert.IsType<System.Text.Json.JsonElement>(intent.Parameters["ops"]);
        Assert.Equal(3, ops.GetArrayLength());
        Assert.Equal("denoise", ops[0].GetProperty("action").GetString());
        Assert.Equal("volume", ops[1].GetProperty("action").GetString());
        Assert.Equal("compress", ops[2].GetProperty("action").GetString());
        Assert.Equal(100, ops[2].GetProperty("targetSizeMB").GetDouble(), 1);
    }

    [Fact]
    public void 复合指令_缩放加帧率()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("降到720p然后30帧", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.process", intent!.ToolId);
        var ops = Assert.IsType<System.Text.Json.JsonElement>(intent.Parameters["ops"]);
        Assert.Equal(2, ops.GetArrayLength());
        Assert.Equal("scale", ops[0].GetProperty("action").GetString());
        Assert.Equal("720", ops[0].GetProperty("height").GetString());
        Assert.Equal("fps", ops[1].GetProperty("action").GetString());
    }

    [Fact]
    public void 单个压缩不进复合()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("压缩到 50M", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.video.compress", intent!.ToolId);
    }
}

/// <summary>
/// FileCategory.Audio 原先在路由器里一条规则都没有——说「转成 MP3」只会落到视频规则或返回 null。
/// </summary>
public class AudioRouterTests
{
    private class SilentLog4 : ILog
    {
        public void Debug(string msg) { } public void Info(string msg) { } public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    private static (TaskRouter Router, List<TargetContext> Targets, List<string> Files) Setup(string file = @"D:\歌\a.mp3")
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(
            new ToolServices { Log = new SilentLog4(), Settings = new AppSettings() }));
        var targets = new List<TargetContext> { new() { TargetType = TargetType.File, FilePath = file, FilePaths = new() { file } } };
        return (router, targets, new List<string> { file });
    }

    [Theory]
    [InlineData("把这段音频转成 MP3", "mp3")]
    [InlineData("转成 flac 无损", "flac")]
    [InlineData("帮我转 opus", "opus")]
    public void 音频转格式(string text, string format)
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.convert", intent!.ToolId);
        Assert.Equal(format, intent.Parameters["format"]);
    }

    [Fact]
    public void 音频转格式带码率()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("转成 mp3 128kbps", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.convert", intent!.ToolId);
        Assert.Equal("128", intent.Parameters["bitrateKbps"]);
    }

    [Theory]
    [InlineData("压到 500KB", "500")]
    [InlineData("压缩到 2MB", "2048")]
    [InlineData("这个音频太大了，压小一点", null)]
    public void 音频压缩按KB计(string text, string? targetKB)
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.compress", intent!.ToolId);
        Assert.Equal(targetKB, intent.Parameters.GetValueOrDefault("targetKB"));
    }

    [Fact]
    public void 音频倍速()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("1.5 倍速播放", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.speed", intent!.ToolId);
        Assert.Equal("1.5", intent.Parameters["speed"]);
    }

    [Theory]
    [InlineData("帮我把这段音频降噪")]
    [InlineData("消除背景噪声")]
    [InlineData("底噪太重了")]
    public void 音频降噪不会跑到音量上(string text)
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.denoise", intent!.ToolId);
    }

    [Fact]
    public void 音频降噪带强度()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("降噪 30", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.denoise", intent!.ToolId);
        Assert.Equal("30", intent.Parameters["strength"]);
    }

    [Fact]
    public void 音频音量分贝走增益_没给数字走标准化()
    {
        var (router, targets, files) = Setup();
        var gain = router.Parse("音量提高 6dB", targets, files);
        Assert.NotNull(gain);
        Assert.Equal("file.audio.volume", gain!.ToolId);
        Assert.Equal(6d, Convert.ToDouble(gain.Parameters["gainDb"], System.Globalization.CultureInfo.InvariantCulture), 1);
        Assert.False(gain.Parameters.ContainsKey("normalize"));

        var norm = router.Parse("声音太小了，响一点", targets, files);
        Assert.NotNull(norm);
        Assert.Equal("file.audio.volume", norm!.ToolId);
        Assert.Equal(true, norm.Parameters["normalize"]);
    }

    [Fact]
    public void 音频截取走音频工具而不是视频()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("截取这个音频的前 30 秒", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.trim", intent!.ToolId);
        Assert.Equal("30", intent.Parameters["durationSec"]!.ToString());
    }

    [Fact]
    public void 音频去掉最后一段有参数可用()
    {
        var (router, targets, files) = Setup();
        var intent = router.Parse("去掉最后 10 秒", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.audio.trim", intent!.ToolId);
        Assert.Equal("10", intent.Parameters["trimEndSec"]!.ToString());
    }

    [Fact]
    public void 音频转文字已下线_不给假路由()
    {
        var (router, targets, files) = Setup();
        Assert.Null(router.Parse("把这段音频转文字", targets, files));
    }

    [Fact]
    public void 视频说转成MP3不会被音频规则抢走()
    {
        var (router, targets, files) = Setup(@"D:\a.mp4");
        var intent = router.Parse("转成 m4a", targets, files);
        Assert.True(intent is null || !intent.ToolId.StartsWith("file.audio.", StringComparison.Ordinal));
    }
}

/// <summary>电子书路由（阶段 4）：真实用户踩过的坑——拖 epub 说「转成TXT格式」被丢给大模型乱答。</summary>
public class EbookRouterTests
{
    private sealed class SilentLog : ILog
    {
        public void Debug(string msg) { }
        public void Info(string msg) { }
        public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    private static (TaskRouter Router, List<TargetContext> Targets, List<string> Files) Setup(string file)
    {
        var router = new TaskRouter(ToolFactory.CreateDefault(
            new ToolServices { Log = new SilentLog(), Settings = new AppSettings() }));
        var files = new List<string> { file };
        var targets = new List<TargetContext>
        {
            new() { TargetType = TargetType.File, FilePath = file, FilePaths = files },
        };
        return (router, targets, files);
    }

    [Theory]
    [InlineData("转成TXT格式")]
    [InlineData("转 txt")]
    [InlineData("把这本 epub 转成文本")]
    [InlineData("导出为纯文本")]
    public void epub转TXT(string text)
    {
        var (router, targets, files) = Setup(@"C:\Desktop\少年王.epub");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.epub_to_txt", intent!.ToolId);
        Assert.Equal("single", intent.Parameters["split"]);
        Assert.Contains("TXT", intent.Say);
    }

    [Fact]
    public void epub按章导出()
    {
        var (router, targets, files) = Setup(@"C:\Desktop\少年王.epub");
        var intent = router.Parse("每章存一个 txt", targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.epub_to_txt", intent!.ToolId);
        Assert.Equal("chapters", intent.Parameters["split"]);
    }

    [Theory]
    [InlineData("转成PDF")]
    [InlineData("把这本 epub 转 pdf")]
    [InlineData("排成 pdf 看")]
    public void epub转PDF(string text)
    {
        var (router, targets, files) = Setup(@"C:\Desktop\少年王.epub");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.epub_to_pdf", intent!.ToolId);
        // 插图带不过去是这行的代价，话术要在执行前就讲明白
        Assert.Contains("插图", intent.Say);
    }

    [Theory]
    [InlineData("这本书多少字")]
    [InlineData("看下作者是谁")]
    public void epub问书籍信息(string text)
    {
        var (router, targets, files) = Setup(@"C:\Desktop\少年王.epub");
        var intent = router.Parse(text, targets, files);
        Assert.NotNull(intent);
        Assert.Equal("file.ebook.info", intent!.ToolId);
    }

    [Fact]
    public void mobi不路由到epub工具()
    {
        // 工具只吃 epub：给 mobi 指过去等于给用户一个必然失败的按钮
        var (router, targets, files) = Setup(@"C:\Desktop\少年王.mobi");
        Assert.Null(router.Parse("转成TXT格式", targets, files));
    }
}
