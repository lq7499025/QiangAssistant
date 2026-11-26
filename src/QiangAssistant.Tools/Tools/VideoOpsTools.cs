using QiangAssistant.Core;
using QiangAssistant.Tools.Image;
using QiangAssistant.Tools.Media;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 阶段 2 的视频补全：改尺寸、改比例、抽帧、转 GIF、文字水印、变速。
/// 与 FileTools 里的既有视频工具同一套路子——这里只解析参数与循环，命令一律由 FFmpegService 生成。
/// </summary>
public sealed class VideoResizeTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoResizeTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.resize";
    public override string Name => "修改视频尺寸";
    public override string Description => "按高度或宽度等比缩放视频（如 1080p 转 720p），可选降帧率。输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var file = r.FirstFilePath()!;
        int height = r.GetParam("height", 0);
        int width = r.GetParam("width", 0);
        int fps = r.GetParam("fps", 0);
        if (height <= 0 && width <= 0) return ToolResult.Fail("请先填写目标高度或宽度（例如 720）。");
        if (height is not (0 or >= 16 and <= 4320) || width is not (0 or >= 16 and <= 7680))
            return ToolResult.Fail("尺寸看着不太对（高度 16–4320、宽度 16–7680 之间）。");

        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, "resized");
        var duration = _ffmpeg.GetDuration(file);
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildVideoResizeArgs(file, outPath, height > 0 ? height : null, width > 0 ? width : null,
                fps > 0 ? fps : null),
            duration, progress, ct);
        if (!ok) return ToolResult.Fail($"FFmpeg 缩放失败：{VideoCompressTool.SummarizeFfmpegError(err)}");

        var label = height > 0 ? $"{height}p" : $"宽 {width}";
        return ToolResult.Ok($"已改尺寸（{label}{(fps > 0 ? $"，{fps} 帧" : "")}）。", [outPath]);
    }
}

/// <summary>视频改比例：居中裁掉超出部分，或用背景色补齐。</summary>
public sealed class VideoRatioTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoRatioTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.crop";
    public override string Name => "视频改比例";
    public override string Description => "把视频裁成或补成 16:9 / 9:16 / 1:1 / 4:3 等比例。输出新文件，不改动原视频。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var file = r.FirstFilePath()!;
        var ratioText = (r.GetParam<string?>("ratio") ?? "").Trim();
        if (!ImageOps.TryRatio(ratioText, out double ratio))
            return ToolResult.Fail("请先选择或填写目标比例（例如 16:9、9:16、1:1）。");
        var mode = (r.GetParam("mode", "crop") ?? "crop").Trim().ToLowerInvariant();
        if (mode is not ("crop" or "pad")) mode = "crop";
        var background = r.GetParam("bg", "black") ?? "black";

        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, mode == "pad" ? "pad" : "crop");
        var duration = _ffmpeg.GetDuration(file);
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildVideoRatioArgs(file, outPath, ratio, mode, background), duration, progress, ct);
        return ok
            ? ToolResult.Ok($"已把画面改成 {ratioText}（{(mode == "pad" ? "补齐" : "居中裁剪")}）。", [outPath])
            : ToolResult.Fail($"FFmpeg 改比例失败：{VideoCompressTool.SummarizeFfmpegError(err)}");
    }
}

/// <summary>抽一帧当封面/截图（默认第一帧）。</summary>
public sealed class VideoFrameTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoFrameTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.frame";
    public override string Name => "视频抽一帧";
    public override string Description => "从视频里取某一帧存成图片（封面图、截图），默认取第一帧。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var file = r.FirstFilePath()!;
        var at = MediaBatch.Seconds(r, "atSec") ?? 0;
        var format = (r.GetParam("format", "jpg") ?? "jpg").Trim().TrimStart('.').ToLowerInvariant();
        if (format is not ("jpg" or "jpeg" or "png" or "webp")) format = "jpg";
        var total = _ffmpeg.GetDuration(file) ?? 0;
        if (at > 0 && total > 0 && at >= total)
            return ToolResult.Fail($"第 {at:0.#} 秒已经超出视频时长（{total:0.#} 秒）。");

        var outPath = OutputPlanner.EnsureFile(file, "." + format, out _, at > 0 ? $"frame_{at:0.#}".Replace('.', '_') : "封面");
        var (ok, err) = await _ffmpeg.RunAsync(FFmpegService.BuildFrameArgs(file, outPath, at > 0 ? at : null),
            at > 0 ? at : null, progress, ct);
        if (!ok) return ToolResult.Fail($"FFmpeg 抽帧失败：{VideoCompressTool.SummarizeFfmpegError(err)}");
        if (!File.Exists(outPath) || new FileInfo(outPath).Length == 0)
            return ToolResult.Fail("没有取到画面（文件可能是纯音频或已损坏）。");
        return ToolResult.Ok($"已取{(at > 0 ? $"第 {at:0.#} 秒的" : "首")}画面：{Path.GetFileName(outPath)}。", [outPath]);
    }
}

/// <summary>视频转 GIF（内联调色板，两遍效果）。</summary>
public sealed class VideoToGifTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoToGifTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.to_gif";
    public override string Name => "视频转 GIF";
    public override string Description => "把视频（或其中一段）转成循环 GIF，可调帧率与宽度。输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var file = r.FirstFilePath()!;
        int fps = r.GetParam("fps", 12);
        int width = r.GetParam("width", 0);
        var start = MediaBatch.Seconds(r, "startSec") ?? 0;
        double? duration = MediaBatch.Seconds(r, "durationSec");
        if (duration is null && MediaBatch.Seconds(r, "endSec") is { } end && end > start) duration = end - start;

        var total = _ffmpeg.GetDuration(file) ?? 0;
        // GIF 动辄上百 MB：没有明确区间时只取前 10 秒，并在话术里说清楚
        var capped = false;
        if (duration is null && total > 10) { duration = 10; capped = true; }

        var outPath = OutputPlanner.EnsureFile(file, ".gif", out _, "gif");
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildGifArgs(file, outPath, fps, width > 0 ? width : 480, start > 0 ? start : null, duration),
            duration ?? total, progress, ct);
        if (!ok) return ToolResult.Fail($"FFmpeg 转 GIF 失败：{VideoCompressTool.SummarizeFfmpegError(err)}");

        var size = MediaBatch.Written(outPath);
        return ToolResult.Ok($"已转成 GIF（{(width > 0 ? width : 480)} 宽、{Math.Clamp(fps, 1, 50)} 帧，约 {size}）"
            + (capped ? "；默认只做了前 10 秒，要更长请填时长" : "") + "。", [outPath]);
    }
}

/// <summary>视频加文字水印（drawtext，中文走 textfile 绕开滤镜转义）。</summary>
public sealed class VideoWatermarkTool : ExternalEngineTool
{
    private static readonly string[] FontCandidates =
    [
        @"C:\Windows\Fonts\msyh.ttc",   // 微软雅黑：中文最稳
        @"C:\Windows\Fonts\msyh.ttf",
        @"C:\Windows\Fonts\simhei.ttf",
        @"C:\Windows\Fonts\Deng.ttf",
    ];

    private readonly FFmpegService _ffmpeg;
    public VideoWatermarkTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.watermark";
    public override string Name => "视频加文字水印";
    public override string Description => "在画面上叠加一行文字水印（位置、字号、颜色、透明度可调）。输出新文件，不改动原视频。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var file = r.FirstFilePath()!;
        var text = (r.GetParam<string?>("text") ?? "").Trim();
        if (text.Length == 0) return ToolResult.Fail("请先输入水印文字。");
        if (text.Length > 120) return ToolResult.Fail("水印文字太长了（最多 120 字），一行放不下。");
        if (text.Contains('\n') || text.Contains('\r')) return ToolResult.Fail("水印文字请写成一行。");

        var position = r.GetParam("position", "br") ?? "br";
        int fontSize = r.GetParam("fontSize", 0);
        var color = r.GetParam("color", "white") ?? "white";
        int opacity = r.GetParam("opacity", 80);
        var font = FontCandidates.FirstOrDefault(File.Exists);

        var textFile = Path.Combine(Path.GetTempPath(), $"qiang_wm_{Guid.NewGuid():N}.txt");
        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, "水印");
        try
        {
            // textfile 用 UTF-8：ffmpeg 按 UTF-8 读，中文才不会变问号
            await File.WriteAllTextAsync(textFile, text, new System.Text.UTF8Encoding(false), ct);
            var duration = _ffmpeg.GetDuration(file);
            var (ok, err) = await _ffmpeg.RunAsync(
                FFmpegService.BuildWatermarkArgs(file, outPath, textFile, position, fontSize, font, color, opacity),
                duration, progress, ct);
            if (!ok)
                return ToolResult.Fail($"FFmpeg 加水印失败：{VideoCompressTool.SummarizeFfmpegError(err)}"
                    + (font is null ? "（本机没找到常见中文字体文件，水印可能显示不出中文）" : ""));
            return ToolResult.Ok("已加水印。", [outPath]);
        }
        finally
        {
            try { File.Delete(textFile); } catch { }
        }
    }
}

/// <summary>视频变速（0.25–8 倍，音画同步）。</summary>
public sealed class VideoSpeedTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoSpeedTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.speed";
    public override string Name => "视频变速";
    public override string Description => "整段加快或放慢视频（默认保留声音并同步变速）。输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var files = MediaBatch.Targets(r);
        double speed = MediaBatch.Double(r, "speed") ?? 0;
        if (speed is < 0.25 or > 8) return ToolResult.Fail("倍速请在 0.25 到 8 之间（例如 2）。");
        bool keepAudio = r.GetParam("keepAudio", true);

        var run = await MediaBatch.RunAsync(files, "变速", _ffmpeg, Services.Log, progress, ct, async (file, duration) =>
        {
            var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, $"speed_{speed:0.##}".Replace('.', '_'));
            var (ok, err) = await _ffmpeg.RunAsync(
                FFmpegService.BuildVideoSpeedArgs(file, outPath, speed, keepAudio),
                duration > 0 ? duration / speed : null, progress, ct);
            return ok ? (outPath, null) : (null, VideoCompressTool.SummarizeFfmpegError(err));
        });

        return MediaBatch.Result("变速", run, files.Count, files.Count == 1 ? $"{speed:0.##} 倍速" : null);
    }
}
