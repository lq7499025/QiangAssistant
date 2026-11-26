using Xunit;
using QiangAssistant.Core;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Tools;

namespace QiangAssistant.Tests;

public class FileNameGeneratorTests
{
    [Fact]
    public void 序号占位符_三位补零()
    {
        var path = FileNameGenerator.Generate(Path.GetTempPath(), "产品图_{序号}", "old.jpg", 1);
        Assert.EndsWith("产品图_001.jpg", path);
    }

    [Fact]
    public void 原名与日期占位符()
    {
        var path = FileNameGenerator.Generate(Path.GetTempPath(), "{原名}_{日期}", "old.png", 7);
        Assert.Contains("old_", path);
        Assert.EndsWith(".png", path);
        Assert.Contains(DateTime.Now.ToString("yyyyMMdd"), path);
    }

    [Fact]
    public void 非法字符被替换()
    {
        var path = FileNameGenerator.Generate(Path.GetTempPath(), "a/b{序号}", "old.jpg", 1);
        Assert.DoesNotContain("/", Path.GetFileName(path));
    }

    [Fact]
    public void 冲突自动去重()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qiang_fx_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var existing = Path.Combine(dir, "产品图_001.jpg");
        File.WriteAllText(existing, "x");
        var path = FileNameGenerator.Generate(dir, "产品图_{序号}", "old.jpg", 1);
        Assert.EndsWith("产品图_001 (2).jpg", path);
        File.Delete(existing);
        Directory.Delete(dir);
    }
}

public class BatchRenameToolTests
{
    private sealed class StubLog : ILog
    {
        public void Debug(string m) { } public void Info(string m) { } public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    [Fact]
    public void 批量重命名_顺序编号_保留扩展名()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qiang_rn_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var files = new List<string>();
        foreach (var ext in new[] { ".jpg", ".png", ".webp" })
        {
            var p = Path.Combine(dir, "img" + Guid.NewGuid().ToString("N")[..6] + ext);
            File.WriteAllText(p, "x");
            files.Add(p);
        }
        var tool = new BatchRenameTool(new ToolServices { Log = new StubLog(), Settings = new AppSettings() });
        var result = tool.ExecuteAsync(new ToolRequest
        {
            ToolId = "file.batch.rename",
            Targets = files.Select(f => new TargetContext { TargetType = TargetType.File, FilePath = f, FilePaths = files }).ToList(),
            Parameters = new() { ["pattern"] = "产品图_{序号}" },
        }, null, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(result.Success);
        var names = Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "产品图_001.jpg", "产品图_002.png", "产品图_003.webp" }, names);
        Directory.Delete(dir, true);
    }
}

public class ToolRegistryTests
{
    private sealed class StubLog : ILog
    {
        public void Debug(string m) { } public void Info(string m) { } public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    [Fact]
    public void 默认注册表包含全部MVP工具()
    {
        var registry = ToolFactory.CreateDefault(new ToolServices { Log = new StubLog(), Settings = new AppSettings() });
        string[] expected =
        {
            "file.image.compress", "file.image.convert.jpg", "file.image.convert.png", "file.image.convert.webp",
            "file.batch.rename", "file.video.compress", "file.video.convert", "file.video.extract_audio",
            "file.zip", "file.unzip.here", "file.unzip.subfolder",
            "file.word_to_pdf", "file.pdf_to_word", "file.pdf_to_long_image", "file.word_to_long_image",
            "file.pdf_compress", "file.open_file", "file.open_folder",
            "win.launch_app", "win.focus_window", "win.click_element", "win.input_text",
            "win.send_hotkey", "win.screenshot", "win.start_recording", "win.stop_recording",
            "browser.open_url", "browser.click_dom", "browser.input_dom", "browser.extract_text",
            "browser.find_images", "browser.download_image", "browser.download_resource",
            "ocr.read_region_text", "ocr.read_window_text",
            "file.image.compress.lossless", "vision.agent",
            "clip.ask", "screen.ask", "sys.volume", "sys.media", "file.find_large",
            "file.video.trim", "file.video.denoise", "file.video.volume",
            "file.video.rotate", "file.video.process", "file.video.concat",
        };
        foreach (var id in expected)
            Assert.NotNull(registry.TryGet(id));
        // MVP 工具全部在册；总数随桌面 Agent 能力（app./ui./file.search/browser.* 快照/各 Skill）增长，
        // 这里只锁定下限与「无重复 Id」，精确总数由 ToolFactory 审计与 CLI tools list 负责。
        Assert.Equal(expected.Length, expected.Distinct().Count());
        Assert.True(registry.All.Count >= expected.Length);
        // 桌面 Agent 新能力在册
        foreach (var id in new[]
                 {
                     "app.list", "app.find", "app.launch", "app.activate", "app.focus", "app.window_state", "app.close",
                     "ui.inspect", "ui.find", "ui.click", "ui.type", "ui.select", "ui.scroll", "ui.hotkey", "ui.wait", "ui.verify",
                     "file.verify_path", "file.find_folder", "file.search",
                     "browser.snapshot", "browser.find", "browser.click_ref", "browser.fill_ref", "browser.scroll", "browser.verify",
                     "browser.run_steps",
                     "netmusic.search", "netmusic.play", "netmusic.pause", "netmusic.next", "netmusic.verify_playing",
                     "wps.new_word", "wps.open_document", "wps.insert_text", "wps.save_document", "wps.export_pdf", "wps.verify_document",
                     "wechat.find_contact", "wechat.open_chat", "wechat.prepare_message", "wechat.preview_message",
                     "wechat.send_message", "wechat.verify_message_sent",
                     "douyin.open", "douyin.search", "douyin.play", "douyin.verify_playing",
                     "opencli.status",
                 })
            Assert.NotNull(registry.TryGet(id));
        // 抖音发布/删除/点赞/关注类工具绝不允许注册（代码层隔离）
        Assert.Null(registry.TryGet("douyin.publish"));
        Assert.Null(registry.TryGet("douyin.delete"));
        Assert.Null(registry.TryGet("douyin.auto_like"));
        Assert.Null(registry.TryGet("douyin.follow"));
        Assert.Null(registry.TryGet("douyin.upload"));
    }

    [Fact]
    public void Get未注册工具抛异常()
    {
        var registry = new ToolRegistry(new StubLog());
        Assert.Throws<InvalidOperationException>(() => registry.Get("nope.tool"));
    }

    [Fact]
    public void 重复Id只注册一次()
    {
        var registry = new ToolRegistry(new StubLog());
        var t1 = new OpenFileTool(new ToolServices { Log = new StubLog(), Settings = new AppSettings() });
        registry.Register(t1);
        registry.Register(t1);
        Assert.Single(registry.All);
    }
}

public class FFmpegCommandBuilderTests
{
    [Fact]
    public void 目标体积_码率估算正确()
    {
        // 50MB / 60s → 8192*50/60 ≈ 6827 kbps 总码率，视频 = 6827-128 = 6698
        var (kbps, atFloor) = FFmpegService.VideoKbpsForTarget(50, 60);
        Assert.Equal(6698, kbps);
        Assert.False(atFloor);
    }

    [Fact]
    public void 目标体积_低于码率下限要如实标记()
    {
        // 100s 想要 1MB → 82-128 = -46，落到 80k 下限，实际体积必然比目标大
        var (kbps, atFloor) = FFmpegService.VideoKbpsForTarget(1, 100);
        Assert.Equal(80, kbps);
        Assert.True(atFloor);
    }

    [Fact]
    public void 两遍编码_第一遍丢画面第二遍写成品()
    {
        var p1 = string.Join(' ', FFmpegService.BuildCompressTwoPassArgs("in.mp4", "out.mp4", 10, 60, 1, "log/x264_2pass", scaleHeight: 720, fps: 30));
        var p2 = string.Join(' ', FFmpegService.BuildCompressTwoPassArgs("in.mp4", "out.mp4", 10, 60, 2, "log/x264_2pass", scaleHeight: 720, fps: 30));

        Assert.Contains("-pass 1", p1);
        Assert.Contains("-an", p1);
        Assert.Contains("-f null NUL", p1);
        Assert.DoesNotContain("-c:a", p1);

        Assert.Contains("-pass 2", p2);
        Assert.Contains("-c:a aac", p2);
        Assert.Contains("out.mp4", p2);
        Assert.DoesNotContain("-maxrate", p2); // VBV 会把总字节顶偏
        Assert.DoesNotContain("NUL", p2);

        // 两遍必须用同一套滤镜和码率，否则统计对不上。10MB/60s → 8192*10/60=1365 − 128 = 1237
        Assert.Contains("-b:v 1237k", p1);
        Assert.Contains("-b:v 1237k", p2);
        Assert.Contains("scale=-2:720", p1);
        Assert.Contains("-r 30", p2);
    }

    [Fact]
    public void 两遍编码_无声片不给音频留预算()
    {
        // 没有音轨时 audioKbps 传 0：整段预算都归画面，且不能再挂 -b:a
        var (kbps, _) = FFmpegService.VideoKbpsForTarget(10, 60, audioKbps: 0);
        Assert.Equal(1365, kbps); // 比带 128k 音频时多出正好那 128k
        var p2 = string.Join(' ', FFmpegService.BuildCompressTwoPassArgs("in.mp4", "out.mp4", 10, 60, 2, "lg", audioKbps: 0));
        Assert.DoesNotContain("-b:a", p2);
        Assert.DoesNotContain("-c:a", p2);
    }

    [Fact]
    public void CRF压缩参数()
    {
        var args = FFmpegService.BuildCompressCrfArgs("in.mp4", "out.mp4", 24);
        Assert.Contains("-crf 24", string.Join(' ', args));
    }

    [Fact]
    public void 提取音频_带vn()
    {
        var args = FFmpegService.BuildExtractAudioArgs("in.mp4", "out.m4a");
        Assert.Contains("-vn", string.Join(' ', args));
    }

    [Fact]
    public void 录屏参数_gdigrab()
    {
        var args = FFmpegService.BuildRecordingArgs("rec.mp4", new RectI(0, 0, 1920, 1080), 30);
        var joined = string.Join(' ', args);
        Assert.Contains("gdigrab", joined);
        Assert.Contains("-video_size 1920x1080", joined);
    }
}

public class LosslessCompressTests
{
    private sealed class StubLog : ILog
    {
        public void Debug(string m) { } public void Info(string m) { } public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    /// <summary>删产物文件；它所在的 &lt;原名&gt;_小秘/ 目录空了就一并删掉（recursive:false 保证不会误删有内容的目录）。</summary>
    private static void CleanOutput(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        try { Directory.Delete(OutputPlanner.OutputDir(path!), false); } catch { }
    }

    [Fact]
    public void 无损压缩_像素完全一致且体积不增大()
    {
        var png = Path.Combine(Path.GetTempPath(), "qiang_ll_" + Guid.NewGuid().ToString("N")[..8] + ".png");
        // 生成一张未优化存储的 PNG（zlib 级别低、有冗余）
        using (var bmp = new SkiaSharp.SKBitmap(400, 300))
        {
            new SkiaSharp.SKCanvas(bmp).Clear(new SkiaSharp.SKColor(240, 120, 30));
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var pix = bmp.PeekPixels();
            using var data = pix.Encode(new SkiaSharp.SKPngEncoderOptions(SkiaSharp.SKPngEncoderFilterFlags.NoFilters, 0));
            using var fs = File.Create(png);
            data.SaveTo(fs);
        }
        var services = new ToolServices { Log = new StubLog(), Settings = new AppSettings() };
        var tool = new LosslessCompressTool(services);
        var result = tool.ExecuteAsync(new ToolRequest
        {
            ToolId = "file.image.compress.lossless",
            Targets = new() { new TargetContext { TargetType = TargetType.File, FilePath = png, FilePaths = new() { png } } },
        }, null, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(result.Success, result.Error);
        var out1 = result.OutputFiles.First();
        // 像素完全一致
        Assert.True(QiangAssistant.Tools.Image.ImageService.PixelsEqual(png, out1), "无损压缩后像素必须完全一致");
        // 体积不增大
        Assert.True(new FileInfo(out1).Length <= new FileInfo(png).Length);
        File.Delete(png);
        if (out1 != png) CleanOutput(out1);
    }

    [Fact]
    public void JPG无损压缩_明确说明不可行()
    {
        var jpg = Path.Combine(Path.GetTempPath(), "qiang_ll_" + Guid.NewGuid().ToString("N")[..8] + ".jpg");
        using (var bmp = new SkiaSharp.SKBitmap(50, 40))
        {
            new SkiaSharp.SKCanvas(bmp).Clear(SkiaSharp.SKColors.Orange);
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            using var fs = File.Create(jpg);
            data.SaveTo(fs);
        }
        var services = new ToolServices { Log = new StubLog(), Settings = new AppSettings() };
        var tool = new LosslessCompressTool(services);
        var result = tool.ExecuteAsync(new ToolRequest
        {
            ToolId = "file.image.compress.lossless",
            Targets = new() { new TargetContext { TargetType = TargetType.File, FilePath = jpg, FilePaths = new() { jpg } } },
        }, null, CancellationToken.None).GetAwaiter().GetResult();
        // JPG 无法无损：以说明性消息（而非静默成功）返回
        var text = result.Error + result.Message;
        Assert.Contains("有损", text);
        Assert.Empty(result.OutputFiles);
        File.Delete(jpg);
    }

    [Fact]
    public async Task 图片转换_接受内容正确但扩展名错误的文件()
    {
        var source = Path.Combine(Path.GetTempPath(), "qiang_real_image_" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        string? output = null;
        try
        {
            using (var bmp = new SkiaSharp.SKBitmap(32, 24))
            {
                using var canvas = new SkiaSharp.SKCanvas(bmp);
                canvas.Clear(SkiaSharp.SKColors.Orange);
                using var image = SkiaSharp.SKImage.FromBitmap(bmp);
                using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                using var stream = File.Create(source);
                data.SaveTo(stream);
            }

            var tool = new ImageConvertTool(new ToolServices { Log = new StubLog(), Settings = new AppSettings() }, "webp");
            var result = await tool.ExecuteAsync(new ToolRequest
            {
                ToolId = tool.Id,
                Targets = [new TargetContext { TargetType = TargetType.File, FilePath = source }],
            }, null, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            output = Assert.Single(result.OutputFiles);
            Assert.Equal(".webp", Path.GetExtension(output));
        }
        finally
        {
            if (File.Exists(source)) File.Delete(source);
            CleanOutput(output);
        }
    }
}

public class SettingsAndHistoryTests
{
    private sealed class StubLog : ILog
    {
        public void Debug(string m) { } public void Info(string m) { } public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    [Fact]
    public void 设置_保存并读取()
    {
        var file = Path.Combine(Path.GetTempPath(), "qiang_set_" + Guid.NewGuid().ToString("N")[..8] + ".json");
        var store = new SettingsStore(file);
        var s = store.Load();
        Assert.Equal("external_ime", s.VoiceMode); // 默认：微信输入法按住式
        Assert.Equal("ctrl+win", s.VoiceHotkey);
        s.LlmModel = "glm-4-flash";
        s.AgentPort = 17777;
        s.SnapToEdge = false;
        store.Save(s);
        var s2 = new SettingsStore(file).Load();
        Assert.Equal("glm-4-flash", s2.LlmModel);
        Assert.Equal(17777, s2.AgentPort);
        Assert.False(s2.SnapToEdge);
        File.Delete(file);
    }

    [Fact]
    public void 历史写入读取与清空()
    {
        var file = Path.Combine(Path.GetTempPath(), "qiang_his_" + Guid.NewGuid().ToString("N")[..8] + ".jsonl");
        var store = new TaskHistoryStore(file, keepDays: 30);
        store.Add(new TaskRecord { UserCommand = "压到 50M", ToolId = "file.video.compress", Success = true });
        store.Add(new TaskRecord { UserCommand = "第二条", ToolId = "x", Success = false });
        var list = store.LoadRecent();
        Assert.Equal(2, list.Count);
        Assert.Equal("file.video.compress", list[1].ToolId); // 最新在前
        store.Clear();
        Assert.Empty(store.LoadRecent());
        File.Delete(file);
    }

    [Fact]
    public void ToolResult_便捷构造()
    {
        var ok = ToolResult.Ok("done", ["a.png"]);
        Assert.True(ok.Success);
        Assert.Single(ok.OutputFiles);
        var fail = ToolResult.Fail("没有检测到 FFmpeg");
        Assert.False(fail.Success);
        Assert.Contains("FFmpeg", fail.Error);
    }

    [Fact]
    public void 日志自动打码已注册密钥()
    {
        var log = new FileLogger(debug: true);
        log.RegisterSecret("e87f2efaeb3741b881e3adcef048580c.ZZTOPSECRET");
        var red = log.Redact("Authorization: Bearer e87f2efaeb3741b881e3adcef048580c.ZZTOPSECRET");
        Assert.DoesNotContain("ZZTOPSECRET", red);
        Assert.Contains("***", red);
    }
}

public sealed class OpenFolderToolTests
{
    [Fact]
    public async Task UsesExplicitPathWhenNoTargetExists()
    {
        var dir = Directory.CreateTempSubdirectory("qiang_open_").FullName;
        var launcher = new RecordingExplorerLauncher();
        try
        {
            var tool = MakeTool(launcher);
            var result = await tool.ExecuteAsync(new ToolRequest
            {
                ToolId = tool.Id,
                Parameters = new() { ["path"] = dir },
            }, null, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.Equal(dir, launcher.OpenedDirectory);
            Assert.Null(launcher.SelectedFile);
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    [Fact]
    public async Task SelectsAFileTarget()
    {
        var file = Path.GetTempFileName();
        var launcher = new RecordingExplorerLauncher();
        try
        {
            var tool = MakeTool(launcher);
            var result = await tool.ExecuteAsync(new ToolRequest
            {
                ToolId = tool.Id,
                Targets = [new TargetContext { TargetType = TargetType.File, FilePath = file }],
            }, null, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.Equal(file, launcher.SelectedFile);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ExplorerSelectArgumentPreservesPathsWithSpaces()
    {
        var info = ProcessExplorerLauncher.BuildStartInfo(@"D:\含 空格\报表.xlsx", select: true);

        Assert.Equal("explorer.exe", info.FileName);
        Assert.Equal([@"/select,D:\含 空格\报表.xlsx"], info.ArgumentList);
    }

    private static OpenFolderTool MakeTool(IExplorerLauncher launcher) => new(new ToolServices
    {
        Log = new StubLog(),
        Settings = new AppSettings(),
        Explorer = launcher,
    });

    private sealed class RecordingExplorerLauncher : IExplorerLauncher
    {
        public string? OpenedDirectory { get; private set; }
        public string? SelectedFile { get; private set; }
        public void OpenDirectory(string path) => OpenedDirectory = path;
        public void SelectFile(string path) => SelectedFile = path;
    }

    private sealed class StubLog : ILog
    {
        public void Debug(string msg) { }
        public void Info(string msg) { }
        public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }
}
