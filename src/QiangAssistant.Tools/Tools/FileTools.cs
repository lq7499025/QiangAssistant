using System.Diagnostics;
using System.Text;
using QiangAssistant.Core;
using QiangAssistant.Tools.Archive;
using QiangAssistant.Tools.Image;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Office;
using QiangAssistant.Tools.Pdf;

namespace QiangAssistant.Tools.Tools;

// ============================ 图片 ============================

public sealed class ImageCompressTool : QiangToolBase
{
    public ImageCompressTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.compress";
    public override string Name => "压缩图片";
    public override string Description => "压缩 JPG/PNG/WebP 图片，输出新文件（PNG 会转 WebP 以显著减小体积）";
    public override RiskLevel Risk => RiskLevel.Low;

    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths().Where(ImageService.IsSupportedInput).ToList();
        if (files.Count == 0) return Task.FromResult(ToolResult.Fail("没有可压缩的图片（支持 JPG/PNG/WebP/BMP/GIF）。"));

        var quality = r.GetParam("quality", 75);
        var outputs = new List<string>();
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ToolProgress { Percent = (i + 1) * 100.0 / files.Count, Message = $"压缩 {Path.GetFileName(files[i])}" });
            try { outputs.Add(ImageService.Compress(files[i], quality)); }
            catch (Exception ex) { Services.Log.Error($"压缩失败 {files[i]}", ex); }
        }
        if (outputs.Count == 0) return Task.FromResult(ToolResult.Fail("全部图片压缩失败，请确认文件未损坏。"));
        var msg = outputs.Count == files.Count ? $"已压缩 {outputs.Count} 张图片。" : $"已压缩 {outputs.Count}/{files.Count} 张（其余失败，详见日志）。";
        return Task.FromResult(ToolResult.Ok(msg, outputs));
    }
}

public sealed class ImageConvertTool : QiangToolBase
{
    private readonly string _ext;
    public ImageConvertTool(ToolServices s, string ext) : base(s) => _ext = ext;
    public override string Id => $"file.image.convert.{_ext}";
    public override string Name => $"转 {_ext.ToUpper()}";
    public override string Description => $"把图片转换为 {_ext.ToUpper()}";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths().Where(ImageService.IsSupportedInput).ToList();
        if (files.Count == 0) return Task.FromResult(ToolResult.Fail("没有可转换的图片。"));
        var outputs = new List<string>();
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ToolProgress { Percent = (i + 1) * 100.0 / files.Count, Message = $"转换 {Path.GetFileName(files[i])}" });
            try { outputs.Add(ImageService.Convert(files[i], _ext)); }
            catch (Exception ex) { Services.Log.Error($"转换失败 {files[i]}", ex); }
        }
        if (outputs.Count == 0) return Task.FromResult(ToolResult.Fail("全部图片转换失败。"));
        var note = _ext is "jpg" or "jpeg" ? "（注意：JPG 为有损格式，画质 95）" : "";
        return Task.FromResult(ToolResult.Ok($"已转换 {outputs.Count}/{files.Count} 张为 {_ext.ToUpper()}{note}。", outputs));
    }
}

public sealed class BatchRenameTool : QiangToolBase
{
    public BatchRenameTool(ToolServices s) : base(s) { }
    public override string Id => "file.batch.rename";
    public override string Name => "批量重命名";
    public override string Description => "按模板批量重命名文件，占位符：{序号} {原名} {日期}。会修改原文件名。";
    public override RiskLevel Risk => RiskLevel.Medium;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths();
        if (files.Count == 0) return Task.FromResult(ToolResult.Fail("没有要重命名的文件。"));
        var pattern = r.GetParam("pattern", "{原名}_{序号}") ?? "{原名}_{序号}";

        var plan = new List<(string from, string to)>();
        for (int i = 0; i < files.Count; i++)
        {
            var to = FileNameGenerator.Generate(Path.GetDirectoryName(files[i]) ?? ".", pattern, files[i], i + 1);
            if (!string.Equals(to, files[i], StringComparison.OrdinalIgnoreCase)) plan.Add((files[i], to));
        }
        // 先全部计划好再执行，避免「产品图_001」抢「001.png」的目标名导致计划失真
        var results = new List<string>();
        try
        {
            foreach (var (from, to) in plan)
            {
                ct.ThrowIfCancellationRequested();
                File.Move(from, to);
                results.Add(to);
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = $"重命名中断（已完成 {results.Count}/{plan.Count}）：{ex.Message}", OutputFiles = results });
        }
        return Task.FromResult(ToolResult.Ok($"已重命名 {results.Count} 个文件（模式：{pattern}）。", results));
    }
}

public sealed class LosslessCompressTool : QiangToolBase
{
    public LosslessCompressTool(ToolServices s) : base(s) { }
    public override string Id => "file.image.compress.lossless";
    public override string Name => "无损压缩图片";
    public override string Description => "PNG/WebP 无损重压缩，像素逐位不变只减小体积；JPG 无法无损会明确说明。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths().Where(ImageService.IsSupportedInput).ToList();
        if (files.Count == 0) return Task.FromResult(ToolResult.Fail("没有可压缩的图片。"));

        var outputs = new List<string>();
        var unchanged = new List<string>();
        var notes = new List<string>();
        long improvedBefore = 0, improvedAfter = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ToolProgress { Percent = (i + 1) * 100.0 / files.Count, Message = $"无损压缩 {Path.GetFileName(files[i])}" });
            var f = files[i];
            try
            {
                var (path, improved) = ImageService.CompressLossless(f);
                if (improved)
                {
                    outputs.Add(path);
                    improvedBefore += new FileInfo(f).Length;
                    improvedAfter += new FileInfo(path).Length;
                }
                else unchanged.Add(f);
            }
            catch (InvalidOperationException ex)
            {
                notes.Add($"{Path.GetFileName(f)}：{ex.Message}");
            }
            catch (Exception ex)
            {
                Services.Log.Error($"无损压缩失败 {f}", ex);
                notes.Add($"{Path.GetFileName(f)}：压缩失败（{ex.Message}）");
            }
        }

        var parts = new List<string>();
        if (outputs.Count > 0)
            parts.Add($"无损压缩 {outputs.Count} 张：{improvedBefore / 1024.0:N0}KB → {improvedAfter / 1024.0:N0}KB（省 {100 - improvedAfter * 100.0 / improvedBefore:F0}%，像素完全不变）");
        if (unchanged.Count > 0) parts.Add($"{unchanged.Count} 张已是优化状态（未改动）");
        foreach (var n in notes) parts.Add(n);
        var msg = string.Join("；", parts);
        var all = outputs.Concat(unchanged).ToList();
        if (!msg.EndsWith("。") && !msg.EndsWith("）")) msg += "。";
        return Task.FromResult(ToolResult.Ok(msg, outputs.Count > 0 ? outputs : all));
    }
}

// ============================ 视频 ============================

public sealed class VideoCompressTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoCompressTool(ToolServices s, FFmpegService ffmpeg) : base(s) => _ffmpeg = ffmpeg;
    public override string Id => "file.video.compress";
    public override string Name => "压缩视频";
    public override string Description => "用 FFmpeg 压缩视频。可指定目标体积（如 50MB），自动做码率估算。输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths();
        if (files.Count == 0) return ToolResult.Fail("没有可处理的视频文件。");
        var target = r.GetParam<double?>("targetSizeMB", null);
        int? scaleHeight = r.GetParam("scaleHeight", 0) is > 0 ? r.GetParam("scaleHeight", 0) : null;
        int? fps = r.GetParam("fps", 0) is > 0 ? r.GetParam("fps", 0) : null;

        var labelParts = new List<string>();
        if (scaleHeight is { } sh) labelParts.Add($"{sh}p");
        if (fps is { } f) labelParts.Add($"{f}帧");
        var label = string.Join("/", labelParts);

        var outputs = new List<string>();
        var failures = new List<string>();
        var notes = new List<string>();
        double srcMB = 0, outMB = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = files[i];
            progress?.Report(new ToolProgress { Message = files.Count > 1 ? $"压缩 {i + 1}/{files.Count}：{Path.GetFileName(file)}" : "压缩中…" });
            var duration = _ffmpeg.GetDuration(file);
            if (duration is null && target is not null)
            {
                failures.Add($"{Path.GetFileName(file)}（无法读取时长）");
                continue;
            }
            var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, "compressed");
            bool ok;
            string err = "";
            double actual = 0;
            if (target is { } mb && duration is { } d)
            {
                // 没音轨就不要给音频预留 128kbps：那段预算本来会白白浪费掉，画面反而糊一档。
                var audioKbps = _ffmpeg.ProbeCodecs(file).Audio is null ? 0 : 128;
                (ok, err, actual) = await CompressToTargetAsync(file, outPath, mb, d, audioKbps, scaleHeight, fps, progress, ct);
                // 只按实测判定达没达标：码率下限只是估算，x264 在平淡画面上常比预算更省，
                // 事先按估算喊「做不到」会在明明做出来的时候给出假警告。
                if (ok && actual > mb * 1.08) notes.Add(UnreachableNote(mb, actual));
            }
            else
            {
                (ok, err) = await _ffmpeg.RunAsync(
                    FFmpegService.BuildCompressCrfArgs(file, outPath, 24, scaleHeight, fps), duration, progress, ct);
            }
            if (!ok)
            {
                failures.Add($"{Path.GetFileName(file)}（{SummarizeFfmpegError(err)}）");
                continue;
            }
            outputs.Add(outPath);
            srcMB += SizeMb(file);
            outMB += SizeMb(outPath);
        }

        if (outputs.Count == 0)
            return ToolResult.Fail($"FFmpeg 压缩失败：{string.Join("；", failures)}");

        // 报实际体积，不报「目标约 X」：用户填了目标就想知道到底做到没有，报目标值等于把核对工作推回给他。
        var msg = (files.Count > 1 ? $"批量压缩完成 {outputs.Count}/{files.Count}" : "视频压缩完成")
                + $"：{srcMB:0.0}MB → {outMB:0.0}MB"
                + (target is { } t ? $"（目标 {t}MB）" : "（按恒定质量压缩，未指定目标体积）")
                + (label.Length > 0 ? $"（{label}）" : "")
                + (notes.Count > 0 ? "\n" + string.Join("\n", notes.Distinct()) : "")
                + (failures.Count > 0 ? $"\n失败：{string.Join("；", failures)}" : "");
        return ToolResult.Ok(msg, outputs);
    }

    private const double MbBytes = 1024 * 1024;

    private static double SizeMb(string file)
    {
        try { return new FileInfo(file).Length / MbBytes; }
        catch { return 0; }
    }

    /// <summary>压到码率下限仍然偏大时，给一条能照着做的下一步。</summary>
    internal static string UnreachableNote(double targetMB, double actualMB) =>
        $"已经用到最低码率还是 {actualMB:0.0}MB，比目标 {targetMB}MB 大：这么长的视频要这么小装不下。把目标填大一点，或降分辨率/帧率再压一次。";

    /// <summary>
    /// 两遍编码压到目标体积。偏差超过 8% 就按实测比例修正码率重跑一遍——
    /// x264 的统计在场景剧变时仍会偏，一次修正在 1080p 短片上比让用户自己试值便宜。
    /// </summary>
    private async Task<(bool ok, string err, double actualMB)> CompressToTargetAsync(
        string input, string output, double targetMB, double durationSec, int audioKbps,
        int? scaleHeight, int? fps, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var logDir = Path.Combine(Path.GetTempPath(), "QiangAssistant", "2pass", Guid.NewGuid().ToString("N"));
        try
        {
            var passTarget = targetMB;
            for (int pass = 0; ; pass++)
            {
                var (ok, err) = await _ffmpeg.CompressTwoPassAsync(
                    input, output, passTarget, durationSec, logDir,
                    scaleHeight, fps, audioKbps, progress, ct);
                if (!ok) return (false, err, 0);
                var actual = SizeMb(output);
                if (actual <= targetMB * 1.08 || pass >= 1) return (true, "", actual);
                // 码率 ∝ 目标体积/时长，所以按「目标/实际」的比例缩小下一遍的目标体积即可。
                var next = passTarget * targetMB / Math.Max(actual, 0.01);
                if (FFmpegService.VideoKbpsForTarget(next, durationSec, audioKbps).atFloor) return (true, "", actual);
                passTarget = Math.Round(next, 2);
                progress?.Report(new ToolProgress { Message = $"第一遍结果偏大（{actual:0.0}MB），按实测码率重编…" });
            }
        }
        finally
        {
            try { Directory.Delete(logDir, true); } catch { /* 临时目录删不掉不影响成品 */ }
        }
    }

    internal static string SummarizeFfmpegError(string tail) => SummarizeFfmpegError(tail, context: null);

    internal static string SummarizeFfmpegError(string tail, string? context)
    {
        if (tail.Contains("does not contain any stream", StringComparison.OrdinalIgnoreCase))
            return context == "audio"
                ? "该视频没有音频轨，无法提取音频。"
                : "文件里没有可用的流（可能损坏或为空）。";
        if (tail.Contains("No such file", StringComparison.OrdinalIgnoreCase))
            return "文件不存在或路径无法访问。";
        // 历史上「提取前10秒 / 压缩」在个别文件上反复回这句英文（Error opening input files: Illegal byte
        // sequence）。它是 Windows 侧路径转换失败，不是文件坏了，但用户看原文只会以为「功能坏了」，
        // 所以要给一条能照着做的下一步（真实反馈：只能干瞪眼）。
        if (tail.Contains("Illegal byte sequence", StringComparison.OrdinalIgnoreCase))
            return "这个文件的路径 FFmpeg 读不了（文件名里有它处理不了的字符，或所在目录不可访问）。" +
                   "把文件改个普通名字、或移到桌面/某个盘根目录后再拖进来试一次。";
        if (tail.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase))
            return "文件内容不像有效的音视频（可能损坏、下载不完整，或扩展名与实际格式不符）。";
        var lines = tail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var errLine = lines.LastOrDefault(l => l.Contains("Error", StringComparison.OrdinalIgnoreCase) || l.Contains("error", StringComparison.OrdinalIgnoreCase) || l.Contains("Invalid", StringComparison.OrdinalIgnoreCase));
        return errLine ?? lines.LastOrDefault() ?? "未知 FFmpeg 错误";
    }
}

public sealed class VideoConvertTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoConvertTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.convert";
    public override string Name => "视频转格式";
    public override string Description => "视频转 MP4/MOV/MKV/WebM（FFmpeg）。编码兼容时直接换封装，画质无损。输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var format = (r.GetParam("format", "mp4") ?? "mp4").TrimStart('.').ToLowerInvariant();
        var outPath = OutputPlanner.EnsureFile(file, "." + format, out _, "converted");
        var duration = _ffmpeg.GetDuration(file);
        var (videoCodec, audioCodec) = _ffmpeg.ProbeCodecs(file);
        var lossless = FFmpegService.ConvertsLosslessly(format, videoCodec, audioCodec);
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildConvertArgs(file, outPath, format, videoCodec, audioCodec), duration, progress, ct);
        if (!ok) return ToolResult.Fail($"FFmpeg 转换失败：{VideoCompressTool.SummarizeFfmpegError(err)}");
        var note = lossless ? "直接换封装，画质音质都没动"
            : videoCodec is null && audioCodec is null ? "没能探到源编码，按高画质重编码"
            : "源编码装不进该容器，按高画质重编码";
        return ToolResult.Ok($"已转换为 {format.ToUpper()}（{note}）。", [outPath]);
    }
}

/// <summary>从视频里抽出音频轨。默认 M4A；源已是 AAC 时直接流复制（无损），格式可选。</summary>
public sealed class ExtractAudioTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public ExtractAudioTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.extract_audio";
    public override string Name => "提取音频";
    public override string Description => "从视频中提取音频（默认 M4A，源音轨能直拷就无损直拷；可选 MP3/WAV/FLAC/OGG/OPUS）。输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var format = (r.GetParam("format", "m4a") ?? "m4a").Trim().TrimStart('.').ToLowerInvariant();
        try { FFmpegService.AudioCodecFor(format); }
        catch (ArgumentException) { return ToolResult.Fail($"暂不支持提取为 {format.ToUpperInvariant()}。可选：m4a / mp3 / aac / wav / flac / ogg / opus。"); }
        // 码率只来自语音/命令行；菜单不再让用户填这个（差得不多，默认档足够）。
        var bitrate = r.GetParam("bitrateKbps", 0);

        var outPath = OutputPlanner.EnsureFile(file, "." + format, out _, "audio");
        var duration = _ffmpeg.GetDuration(file);
        var (_, audioCodec) = _ffmpeg.ProbeCodecs(file);
        var copy = FFmpegService.AudioCanCopy(audioCodec, format);
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildExtractAudioArgs(file, outPath, bitrate, audioCodec), duration, progress, ct);
        if (!ok) return ToolResult.Fail($"FFmpeg 提取音频失败：{VideoCompressTool.SummarizeFfmpegError(err, context: "audio")}");
        return ToolResult.Ok(copy
            ? $"音频提取完成（{format.ToUpperInvariant()}，原音轨直拷，无损）。"
            : $"音频提取完成（{format.ToUpperInvariant()}）。", [outPath]);
    }
}

/// <summary>
/// 视频截取：「截取前 15 秒」「从 10 秒到 30 秒」「去掉前 5 秒」。
/// 默认流复制（秒级、无损）；accurate=true 时重编码帧级精确。
/// </summary>
public sealed class VideoTrimTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoTrimTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.trim";
    public override string Name => "截取视频片段";
    public override string Description => "按时间段截取视频（起点秒/时长秒/结束秒），输出新文件，不改动原视频。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var total = _ffmpeg.GetDuration(file) ?? 0;
        var start = Math.Max(0, GetDouble(r, "startSec") ?? 0);
        double? duration = GetDouble(r, "durationSec");

        // 「到 X 秒」→ 时长换算（记录原值用于命名与提示）
        var endSpecified = false;
        if (duration is null && GetDouble(r, "endSec") is { } end)
        {
            if (end <= start)
                return ToolResult.Fail($"结束时间（{end:0.#}s）需要晚于开始时间（{start:0.#}s）。");
            endSpecified = true;
            duration = end - start;
        }

        // 「去掉最后 N 秒」：保留到 总时长-开始-N
        var trimEnd = GetDouble(r, "trimEndSec");
        if (trimEnd is { } te && te > 0)
        {
            if (total <= 0) return ToolResult.Fail("无法读取视频时长，无法执行「去掉最后 N 秒」。");
            var keep = total - start - te;
            if (keep <= 0.2) return ToolResult.Fail($"去掉的长度太长：视频总长 {total:0.#}s，要去的开头 {start:0.#}s + 结尾 {te:0.#}s。");
            duration = keep;
        }
        if (duration is null && start == 0)
            return ToolResult.Fail("请告诉我截取哪一段：例如「截取前 15 秒」「从 10 秒到 30 秒」或「去掉前 5 秒」。");
        if (total > 0)
        {
            if (start >= total)
                return ToolResult.Fail($"开始时间（{start:0.#}s）超出了视频时长（{total:0.#}s）。");
            if (duration is { } d && start + d > total)
                duration = total - start; // 超出部分截到结尾
        }

        var accurate = r.GetParam("accurate", false);
        var endLabel = duration is { } dd ? $"{start:0.#}-{(endSpecified ? start + dd : (total > 0 ? Math.Min(start + dd, total) : start + dd)):0.#}" : $"{start:0.#}-end";
        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, $"clip_{endLabel}".Replace('.', '_'));

        progress?.Report(new ToolProgress { Message = $"截取 {endLabel} 秒…" });
        var estTotal = duration ?? (total > 0 ? total - start : null);
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildTrimArgs(file, outPath, start, duration, accurate),
            accurate ? estTotal : null, // 流复制秒级完成，进度条意义不大
            progress, ct);
        if (!ok)
            return ToolResult.Fail($"FFmpeg 截取失败：{VideoCompressTool.SummarizeFfmpegError(err, context: "trim")}");

        var outDur = _ffmpeg.GetDuration(outPath);
        return ToolResult.Ok(
            $"已截取 {endLabel} 秒片段{(accurate ? "（精确切割）" : "")}，时长 {outDur:0.#}s。", [outPath]);
    }

    private static double? GetDouble(ToolRequest r, string key)
    {
        if (!r.Parameters.TryGetValue(key, out var v) || v is null) return null;
        return double.TryParse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}

/// <summary>视频降噪：afftdn FFT 音频降噪（滤除稳定背景噪声），视频流原样复制。</summary>
public sealed class VideoDenoiseTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoDenoiseTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.denoise";
    public override string Name => "视频降噪";
    public override string Description => "降低视频里的背景噪声（风声/电流声/持续嗡嗡声），画面不变，输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        // nf 越低（越负）压得越狠；默认 -25 dB 适配一般环境噪声
        var strength = Math.Clamp(r.GetParam("strength", 25), 10, 40);
        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, "denoised");
        var duration = _ffmpeg.GetDuration(file);

        progress?.Report(new ToolProgress { Message = "音频降噪中…" });
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildAudioFilterArgs(file, outPath, $"afftdn=nf=-{strength}"),
            duration, progress, ct);
        return ok ? ToolResult.Ok($"降噪完成（噪声抑制 -{strength}dB，画面未改动）。", [outPath])
                  : ToolResult.Fail($"FFmpeg 降噪失败：{VideoCompressTool.SummarizeFfmpegError(err, context: "denoise")}");
    }
}

/// <summary>音量/响度：volume 增益（如 +8dB）或 loudnorm 响度标准化（EBU R128），视频流原样复制。</summary>
public sealed class VideoVolumeTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoVolumeTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.volume";
    public override string Name => "调整视频音量";
    public override string Description => "提高/降低视频音量（如 +8dB），或响度标准化（统一到标准响度）。画面不变，输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var normalize = r.GetParam("normalize", false);
        var gainDb = Math.Clamp(r.GetParam("gainDb", 8.0), -30.0, 30.0);
        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, normalize ? "loudnorm" : $"vol{(gainDb >= 0 ? "+" : "")}{gainDb:0.#}".Replace('.', '_'));
        var duration = _ffmpeg.GetDuration(file);

        var filter = normalize
            ? "loudnorm=I=-16:TP=-1.5:LRA=11" // EBU R128：流媒体标准响度
            : $"volume={gainDb.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}dB";

        progress?.Report(new ToolProgress { Message = normalize ? "响度标准化中…" : $"调整音量 {gainDb:+0.#;-0.#}dB…" });
        var (ok, err) = await _ffmpeg.RunAsync(FFmpegService.BuildAudioFilterArgs(file, outPath, filter), duration, progress, ct);
        return ok ? ToolResult.Ok(normalize
                    ? "响度标准化完成（EBU R128 -16 LUFS，声音大小已统一）。"
                    : $"音量已调整 {gainDb:+0.#;-0.#}dB。", [outPath])
                  : ToolResult.Fail($"FFmpeg 音量调整失败：{VideoCompressTool.SummarizeFfmpegError(err, context: "volume")}");
    }
}

/// <summary>视频旋转/翻转：顺/逆时针 90°、180°、水平镜像、垂直翻转。输出新文件。</summary>
public sealed class VideoRotateTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoRotateTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.rotate";
    public override string Name => "视频旋转/翻转";
    public override string Description => "把视频旋转 90°/180°/270° 或水平镜像、垂直翻转。画面重编码，输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var mode = (r.GetParam("mode", "") ?? "").ToLowerInvariant();
        var vf = mode switch
        {
            "cw90" or "90" or "right" => "transpose=1",
            "ccw90" or "270" or "left" => "transpose=2",
            "180" => "transpose=1,transpose=1",
            "hflip" or "mirror" => "hflip",
            "vflip" => "vflip",
            _ => "",
        };
        if (vf.Length == 0)
            return ToolResult.Fail("请说明旋转方式：顺时针90 / 逆时针90 / 180度 / 水平镜像 / 垂直翻转。");
        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, mode);
        var duration = _ffmpeg.GetDuration(file);
        progress?.Report(new ToolProgress { Message = $"处理画面（{mode}）…" });
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildProcessArgs(file, outPath, new[] { vf }, Array.Empty<string>(), totalDurationSec: duration),
            duration, progress, ct);
        return ok ? ToolResult.Ok($"画面已处理（{mode}）。", [outPath])
                  : ToolResult.Fail($"FFmpeg 旋转失败：{VideoCompressTool.SummarizeFfmpegError(err)}");
    }
}

/// <summary>
/// 复合视频处理：一次指令任意组合 降噪/音量/响度/压缩/缩放/帧率/旋转/截取，
/// 合并为一条 FFmpeg 命令（滤镜链串联），如「降噪然后加大音量再压缩到100M」。
/// ops 由路由复合解析生成：[{"action":"denoise"},{"action":"volume","gainDb":8},{"action":"compress","targetSizeMB":100}]
/// </summary>
public sealed class VideoProcessTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoProcessTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.process";
    public override string Name => "视频组合处理";
    public override string Description => "一条指令组合多个视频操作（降噪+音量+压缩+缩放+旋转+截取等），一次执行。输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var total = _ffmpeg.GetDuration(file) ?? 0;
        var videoFilters = new List<string>();
        var audioFilters = new List<string>();
        double? startSec = null, durationSec = null, targetMB = null;
        int? fps = null, crf = null;
        var labels = new List<string>();

        // ops 兼容两种形态：路由传 JsonElement 数组；菜单快捷按钮传 JSON 字符串。
        // 字符串还可能被包在 JsonElement 里进来（CLI / Agent 的参数一律先反序列化成 JsonElement），
        // 少认这一种不会报错，只会让用户看到一句莫名其妙的「没有可执行的视频操作」。
        System.Text.Json.JsonElement? opsElem = r.Parameters.TryGetValue("ops", out var opsObj)
            ? opsObj switch
            {
                System.Text.Json.JsonElement je when je.ValueKind == System.Text.Json.JsonValueKind.Array => je,
                System.Text.Json.JsonElement je when je.ValueKind == System.Text.Json.JsonValueKind.String
                    => ParseOps(je.GetString()),
                string str => ParseOps(str),
                _ => null,
            }
            : null;
        if (opsElem is { } opsArr && opsArr.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var op in opsArr.EnumerateArray())
            {
                if (op.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                var action = op.TryGetProperty("action", out var act) ? act.GetString() ?? "" : "";
                switch (action)
                {
                    case "denoise":
                        var nf = 25;
                        if (op.TryGetProperty("strength", out var st) && int.TryParse(st.ToString(), out var s2)) nf = Math.Clamp(s2, 10, 40);
                        audioFilters.Add($"afftdn=nf=-{nf}");
                        labels.Add($"降噪-{nf}dB");
                        break;
                    case "volume":
                        var g = 8.0;
                        if (op.TryGetProperty("gainDb", out var gd) && double.TryParse(gd.ToString(), out var g2)) g = Math.Clamp(g2, -30, 30);
                        audioFilters.Add($"volume={g.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}dB");
                        labels.Add($"音量{g:+0.#;-0.#}dB");
                        break;
                    case "loudnorm":
                        audioFilters.Add("loudnorm=I=-16:TP=-1.5:LRA=11");
                        labels.Add("响度标准化");
                        break;
                    case "compress":
                        if (op.TryGetProperty("targetSizeMB", out var ts) && double.TryParse(ts.ToString(), out var mb)) targetMB = mb;
                        if (op.TryGetProperty("crf", out var cf) && int.TryParse(cf.ToString(), out var c2)) crf = c2;
                        labels.Add(targetMB is { } m ? $"压缩到{m:0}MB" : $"CRF{crf ?? 23}");
                        break;
                    case "scale":
                        if (op.TryGetProperty("height", out var h) && int.TryParse(h.ToString(), out var hh))
                        {
                            videoFilters.Add($"scale=-2:{Math.Clamp(hh, 144, 4320)}");
                            labels.Add($"{hh}p");
                        }
                        break;
                    case "fps":
                        if (op.TryGetProperty("fps", out var fr) && int.TryParse(fr.ToString(), out var f2))
                        {
                            fps = Math.Clamp(f2, 5, 120);
                            labels.Add($"{fps}帧");
                        }
                        break;
                    case "rotate":
                        var mode = op.TryGetProperty("mode", out var md) ? md.GetString() ?? "" : "";
                        var vf = mode switch
                        {
                            "cw90" or "90" => "transpose=1",
                            "ccw90" or "270" => "transpose=2",
                            "180" => "transpose=1,transpose=1",
                            "hflip" or "mirror" => "hflip",
                            "vflip" => "vflip",
                            _ => "",
                        };
                        if (vf.Length > 0) { videoFilters.Add(vf); labels.Add(mode); }
                        break;
                    case "trim":
                        if (op.TryGetProperty("startSec", out var ss) && double.TryParse(ss.ToString(), out var s3)) startSec = Math.Max(0, s3);
                        if (op.TryGetProperty("durationSec", out var ds) && double.TryParse(ds.ToString(), out var d3)) durationSec = d3;
                        if (op.TryGetProperty("endSec", out var es) && double.TryParse(es.ToString(), out var e3) && startSec is { } s4) durationSec = Math.Max(0.1, e3 - s4);
                        if (op.TryGetProperty("trimEndSec", out var te) && double.TryParse(te.ToString(), out var t3) && total > 0)
                            durationSec = Math.Max(0.1, total - (startSec ?? 0) - t3);
                        labels.Add("截取");
                        break;
                }
            }
        }

        if (videoFilters.Count == 0 && audioFilters.Count == 0 && !targetMB.HasValue && !crf.HasValue
            && !fps.HasValue && !startSec.HasValue && !durationSec.HasValue)
            return ToolResult.Fail("没有可执行的视频操作。支持：降噪 / 音量 / 响度标准化 / 压缩 / 分辨率 / 帧率 / 旋转镜像 / 截取。");

        if (durationSec.HasValue && total > 0 && startSec + durationSec > total)
            durationSec = total - (startSec ?? 0);

        var outPath = OutputPlanner.EnsureFile(file, ".mp4", out _, "processed");
        progress?.Report(new ToolProgress { Message = $"组合处理：{string.Join(" → ", labels)}…" });
        var est = durationSec ?? (total > 0 ? total - (startSec ?? 0) : null);
        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildProcessArgs(file, outPath, videoFilters, audioFilters,
                startSec, durationSec, fps, crf, targetMB, total),
            targetMB is not null ? est : (est > 0 ? est : total), progress, ct);
        if (!ok)
            return ToolResult.Fail($"FFmpeg 组合处理失败：{VideoCompressTool.SummarizeFfmpegError(err, context: "process")}");
        var outDur = _ffmpeg.GetDuration(outPath);
        var fi = new FileInfo(outPath);
        return ToolResult.Ok(
            $"组合处理完成（{string.Join(" → ", labels)}）。输出 {fi.Length / 1048576.0:F1}MB，时长 {outDur:0.#}s。", [outPath]);
    }

    /// <summary>ops 传的是 JSON 字符串时解成数组；空串或解不动都回 null（下面按"没有操作"如实拒绝）。</summary>
    private static System.Text.Json.JsonElement? ParseOps(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var el = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json);
            return el.ValueKind == System.Text.Json.JsonValueKind.Array ? el : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>视频拼接：多个视频按顺序合成一个。格式一致走流复制（秒级）；不一致自动重编码对齐。</summary>
public sealed class VideoConcatTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public VideoConcatTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.video.concat";
    public override string Name => "视频拼接";
    public override string Description => "把多个视频按顺序拼接成一个文件。格式相同时秒级无损；不同格式自动转码对齐。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count >= 2;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths();
        if (files.Count < 2) return ToolResult.Fail("拼接需要至少两个视频。");
        var outPath = OutputPlanner.EnsureBatchFile(files, ".mp4", out _, "concat");
        var totalDur = files.Sum(f => _ffmpeg.GetDuration(f) ?? 0);

        // 路径 1：concat demuxer + copy（快、无损，要求编码参数一致）
        var listFile = Path.Combine(Path.GetTempPath(), $"qiang_concat_{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(listFile,
                string.Join("\n", files.Select(f => "file '" + f.Replace("'", "'\\''") + "'")), ct);
            progress?.Report(new ToolProgress { Message = $"拼接 {files.Count} 个视频（流复制）…" });
            var (ok, err) = await _ffmpeg.RunAsync(FFmpegService.BuildConcatCopyArgs(listFile, outPath), null, progress, ct);
            if (ok)
            {
                var d = _ffmpeg.GetDuration(outPath);
                return ToolResult.Ok($"已拼接 {files.Count} 个视频（无损），总时长 {d:0.#}s。", [outPath]);
            }
            Services.Log.Warn($"concat copy 失败，回退重编码：{err}");
        }
        finally
        {
            try { File.Delete(listFile); } catch { }
        }

        // 路径 2：重编码 concat filter（格式不一致）。先带音频，失败（无音轨）再按无声处理
        progress?.Report(new ToolProgress { Message = "格式不一致，转码拼接…" });
        var (okA, errA) = await _ffmpeg.RunAsync(FFmpegService.BuildConcatReencodeArgs(files, outPath, withAudio: true), totalDur, progress, ct);
        if (okA)
            return ToolResult.Ok($"已拼接 {files.Count} 个视频（已转码对齐，含音频），总时长 {totalDur:0.#}s。", [outPath]);
        var (okV, errV) = await _ffmpeg.RunAsync(FFmpegService.BuildConcatReencodeArgs(files, outPath, withAudio: false), totalDur, progress, ct);
        return okV
            ? ToolResult.Ok($"已拼接 {files.Count} 个视频（部分输入无音轨，已按无声处理），总时长 {totalDur:0.#}s。", [outPath])
            : ToolResult.Fail($"FFmpeg 拼接失败：{VideoCompressTool.SummarizeFfmpegError(errV ?? errA)}");
    }
}

// ============================ 压缩包 ============================

public sealed class ZipTool : ExternalEngineTool
{
    private readonly ArchiveService _archive;
    public ZipTool(ToolServices s, ArchiveService archive) : base(s) { _archive = archive; }
    public override string Id => "file.zip";
    public override string Name => "打包为 ZIP";
    public override string Description => "把文件/文件夹打包为 ZIP（系统自带能力，无需安装）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var files = r.AllFilePaths();
        var outPath = files.Count == 1
            ? OutputPlanner.EnsureFile(files[0], ".zip", out _)
            : OutputPlanner.EnsureBatchFile(files, ".zip", out _, "archive_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        var zipPath = _archive.CreateZip(files, outPath);
        return Task.FromResult(ToolResult.Ok("打包完成。", [zipPath]));
    }
}

public sealed class UnzipTool : ExternalEngineTool
{
    private readonly ArchiveService _archive;
    private readonly bool _toSubfolder;
    public UnzipTool(ToolServices s, ArchiveService archive, bool toSubfolder) : base(s) { _archive = archive; _toSubfolder = toSubfolder; }
    public override string Id => _toSubfolder ? "file.unzip.subfolder" : "file.unzip.here";
    public override string Name => _toSubfolder ? "解压到新文件夹" : "解压到小秘目录";
    public override string Description => _toSubfolder
        ? "解压到 <压缩包名>_小秘/<压缩包名>/ 子文件夹（ZIP/RAR/7z/tar/gz 都行）"
        : "解压到压缩包旁的 <压缩包名>_小秘/ 目录，不额外套一层（ZIP/RAR/7z/tar/gz 都行）";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var archives = r.AllFilePaths();
        var outputs = new List<string>();
        var notes = new List<string>();
        foreach (var zip in archives)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(zip);
            var ext = Path.GetExtension(zip).ToLowerInvariant();
            var stem = Path.GetFileNameWithoutExtension(zip);
            var outDir = OutputPlanner.OutputDir(zip);
            var dest = _toSubfolder
                ? OutputPlanner.EnsureSubDir(outDir, stem)
                : OutputPlanner.EnsureDir(outDir);

            // 按文件头分引擎，不看扩展名：RAR 改名成 .zip 的文件用 ZipFile 开只会抛「归档损坏」，
            // 而随包的 7-Zip 按内容嗅探，RAR/RAR5/7z/tar/gz 全都能解。
            if (ext == ".zip" && ArchiveService.HasZipMagic(zip))
            {
                try
                {
                    var n = _archive.ExtractZip(zip, dest);
                    outputs.Add(dest);
                    notes.Add($"{name} → {n} 个文件");
                }
                catch (InvalidDataException)
                {
                    var partial = Path.GetFileNameWithoutExtension(zip) + "_小秘";
                    return Task.FromResult(ToolResult.Fail(
                        $"{name}：这个 ZIP 读到一半就断了（常见于没下载完），解出来的部分在 {partial} 里，但整包不完整。重新下载一次再拖进来。"));
                }
            }
            else if (_archive.DetectSevenZip() is null)
            {
                return Task.FromResult(ToolResult.Fail(
                    $"{ext} 格式要靠 7-Zip 解。强哥小秘是自带它的，这里却没找到——重新运行一次安装程序（选“修复”）就能补回来。"));
            }
            else if (_archive.ExtractWith7z(zip, dest, ct) is null)
            {
                // 引擎在、还是解不出来：加密、分卷缺片、或文件本身不是压缩包。不能拿「没装 7-Zip」当挡箭牌。
                return Task.FromResult(ToolResult.Fail(
                    $"{name}：7-Zip 没能解开它。可能是设了密码（目前没地方输密码，先用 WinRAR/7-Zip 解出明文再拖进来）、分卷缺了其它几本，或者这文件本身不是压缩包。"));
            }
            else
            {
                outputs.Add(dest);
                notes.Add($"{name} → 已解压");
            }
            progress?.Report(new ToolProgress { Percent = outputs.Count * 100.0 / archives.Count, Message = notes[^1] });
        }
        return Task.FromResult(ToolResult.Ok("解压完成：" + string.Join("；", notes), outputs));
    }
}

// ============================ 文档 ============================

public sealed class WordToPdfTool : ExternalEngineTool
{
    private readonly OfficeService _office;
    public WordToPdfTool(ToolServices s, OfficeService office) : base(s) { _office = office; }
    public override string Id => "file.word_to_pdf";
    public override string Name => "Word 转 PDF";
    public override string Description => "Word/PPT/Excel 转 PDF。优先 Microsoft Office COM，回退 LibreOffice。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        progress?.Report(new ToolProgress { Message = "正在转换文档…" });
        try
        {
            var outPath = _office.ConvertToPdf(file, ct);
            return Task.FromResult(ToolResult.Ok("已生成 PDF。", [outPath]));
        }
        catch (OperationCanceledException) { throw; } // 超时/中止由执行器统一报，别混成「转换失败」
        catch (InvalidOperationException ex) { return Task.FromResult(ToolResult.Fail(ex.Message)); }
        catch (Exception ex) { return Task.FromResult(ToolResult.Fail($"文档转换失败：{ex.Message}")); }
    }
}

public sealed class PdfToWordTool : ExternalEngineTool
{
    public PdfToWordTool(ToolServices s) : base(s) { }
    public override string Id => "file.pdf_to_word";
    public override string Name => "PDF 转 Word";
    public override string Description => "PDF 转 DOCX（本机内置组件按版面还原文字、表格与图片）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive())
            return Task.FromResult(ToolResult.Fail("PDF → Word 需要内置文档组件，它当前未启动——请重启强哥小秘后再试。"));
        progress?.Report(new ToolProgress { Message = "正在识别文档类型并转换…" });

        // 输出落到规范的 _小秘 目录、自动避免重名覆盖（与其余转换工具一致）
        var outPath = OutputPlanner.EnsureFile(file, "docx", out _, "转换");
        var payload = new Dictionary<string, object?>
        {
            ["path"] = file,
            ["out_path"] = outPath,
            ["mode"] = "auto", // 文本直取 / 扫描 OCR / 复杂版面高保真，由服务端按类型分流
        };
        Dictionary<string, object?>? resp;
        try
        {
            // 15 分钟上限，且把 ct 传下去：超时/取消时真正断开请求，不留孤儿任务
            resp = agent.Post("/doc/pdf_to_word", payload, timeoutSec: 900, ct);
        }
        catch (OperationCanceledException) { throw; } // 超时/中止由执行器统一报，别混成「转换失败」

        if (resp is null) return Task.FromResult(ToolResult.Fail("内置文档组件调用失败，请重启强哥小秘后再试。"));
        if (resp.TryGetValue("error", out var e) && e is not null)
            return Task.FromResult(ToolResult.Fail($"PDF → Word 失败：{e}"));
        var output = resp.TryGetValue("output_path", out var op) ? op?.ToString() : null;
        if (output is null) return Task.FromResult(ToolResult.Fail("内置文档组件未返回输出文件。"));

        // 如实说明用了哪条路径、有没有缺页，避免用户误判结果
        var engine = resp.TryGetValue("engine", out var eng) ? eng?.ToString() : null;
        var pages = resp.TryGetValue("pages", out var pg) ? pg?.ToString() : null;
        // Json 反序列化后数值是 JsonElement，Convert.ToInt64 会抛 "Unable to cast ... to IConvertible"。
        // 统一先 ToString() 再解析，JsonElement/number/string 三种形态都能吃。
        var chars = resp.TryGetValue("chars", out var ch) && ch is not null
            && long.TryParse(ch.ToString(), out var cn) ? cn : 0;
        var msg = engine switch
        {
            "ocr" or "hybrid" => $"已生成 Word（扫描页经本地 OCR 识别，共 {pages} 页，请对照原文校对识别结果）。",
            "pdf2docx" => $"已生成 Word（复杂版面按原样还原，共 {pages} 页）。",
            "cache" => "已生成 Word（命中缓存，秒出）。",
            _ => $"已生成 Word（文字与图片已保留，共 {pages} 页）。",
        };
        if (chars == 0 && engine != "cache")
            msg += " 注意：未提取到可编辑文字，原文件可能是纯图片扫描件。";
        return Task.FromResult(ToolResult.Ok(msg, [output]));
    }
}

public sealed class PdfToLongImageTool : ExternalEngineTool
{
    private readonly PdfService _pdf;
    public PdfToLongImageTool(ToolServices s, PdfService pdf) : base(s) { _pdf = pdf; }
    public override string Id => "file.pdf_to_long_image";
    public override string Name => "PDF 转长图";
    public override string Description => "逐页渲染 PDF 并纵向拼接为长图（超长自动分块）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        try
        {
            var outputs = _pdf.ToLongImage(file, progress: progress, ct: ct);
            return Task.FromResult(ToolResult.Ok(outputs.Count == 1 ? "长图已生成。" : $"长图已生成（超长分块，共 {outputs.Count} 张）。", outputs));
        }
        catch (Exception ex) { return Task.FromResult(ToolResult.Fail($"PDF 转长图失败：{ex.Message}")); }
    }
}

public sealed class WordToLongImageTool : ExternalEngineTool
{
    private readonly OfficeService _office;
    private readonly PdfService _pdf;
    public WordToLongImageTool(ToolServices s, OfficeService office, PdfService pdf) : base(s) { _office = office; _pdf = pdf; }
    public override string Id => "file.word_to_long_image";
    public override string Name => "Word 转长图";
    public override string Description => "先转 PDF，再复用 PDF→长图（不写两套逻辑）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        try
        {
            progress?.Report(new ToolProgress { Message = "第 1 步：转换为 PDF…" });
            var pdf = _office.ConvertToPdf(file, ct);
            progress?.Report(new ToolProgress { Message = "第 2 步：拼接长图…" });
            var outputs = _pdf.ToLongImage(pdf, progress: progress, ct: ct);
            try { File.Delete(pdf); } catch { }
            return Task.FromResult(ToolResult.Ok("长图已生成。", outputs));
        }
        catch (InvalidOperationException ex) { return Task.FromResult(ToolResult.Fail(ex.Message)); }
        catch (Exception ex) { return Task.FromResult(ToolResult.Fail($"Word 转长图失败：{ex.Message}")); }
    }
}

public sealed class PdfCompressTool : ExternalEngineTool
{
    private readonly PdfService _pdf;
    public PdfCompressTool(ToolServices s, PdfService pdf) : base(s) { _pdf = pdf; }
    public override string Id => "file.pdf_compress";
    public override string Name => "压缩 PDF";
    public override string Description => "用 Ghostscript 压缩 PDF；填了目标体积会逐档下压直到达标，压不到也照实说。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        var target = r.GetParam<double?>("targetSizeMB", null);
        try
        {
            var outPath = _pdf.Compress(file, progress, ct, targetMB: target);
            var before = SizeText(new FileInfo(file).Length);
            var after = SizeText(new FileInfo(outPath).Length);
            // 报实测体积 + 有没有达标，不报「目标约 X」了事：用户填了目标就是要这个结论。
            var msg = target is null ? $"压缩完成：{before} → {after}。"
                : new FileInfo(outPath).Length <= target * 1048576
                    ? $"压缩完成：{before} → {after}（目标 {target:0.###}MB，已达到）。"
                    : $"压缩完成：{before} → {after}，没到目标 {target:0.###}MB——已经压到最小档（72dpi），再往下只是把页面压糊、体积却省不了多少。想更小可以在 PDF 菜单里试「压缩（极速）」，浏览器本地引擎按图像重编码，通常更快。";
            return Task.FromResult(ToolResult.Ok(msg, [outPath]));
        }
        catch (InvalidOperationException ex) { return Task.FromResult(ToolResult.Fail(ex.Message)); }
        catch (Exception ex) { return Task.FromResult(ToolResult.Fail($"压缩 PDF 失败：{ex.Message}")); }
    }

    /// <summary>PDF 常在 1MB 以下，一律按 MB 报会变成 0.0MB，看不出压没压动。</summary>
    private static string SizeText(long bytes) =>
        bytes < 1048576 ? $"{bytes / 1024.0:0.#}KB" : $"{bytes / 1048576.0:0.##}MB";
}

// ============================ 打开 ============================

public sealed class OpenFileTool : QiangToolBase
{
    public OpenFileTool(ToolServices s) : base(s) { }
    public override string Id => "file.open_file";
    public override string Name => "打开文件";
    public override string Description => "用系统默认程序打开文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var file = r.FirstFilePath()!;
        if (!File.Exists(file) && !Directory.Exists(file)) return Task.FromResult(ToolResult.Fail($"文件不存在：{file}"));
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        return Task.FromResult(ToolResult.Ok($"已打开 {Path.GetFileName(file)}。"));
    }
}

public sealed class OpenFolderTool : QiangToolBase
{
    public OpenFolderTool(ToolServices s) : base(s) { }
    public override string Id => "file.open_folder";
    public override string Name => "打开所在文件夹";
    public override string Description => "在资源管理器中打开并选中文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) =>
        r.FirstFilePath() is not null ||
        r.GetParam<string?>("path", null) is not null ||
        r.GetParam<string?>("file", null) is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var path = r.FirstFilePath()
            ?? r.GetParam<string?>("path", null)
            ?? r.GetParam<string?>("file", null);
        if (string.IsNullOrWhiteSpace(path))
            return Task.FromResult(ToolResult.Fail("缺少要打开的文件夹路径。"));

        var launcher = Services.Explorer ?? new ProcessExplorerLauncher();
        if (Directory.Exists(path))
        {
            launcher.OpenDirectory(path);
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            return Task.FromResult(ToolResult.Ok($"已打开文件夹 {(name.Length > 0 ? name : path)}。"));
        }
        if (File.Exists(path))
        {
            launcher.SelectFile(path);
            return Task.FromResult(ToolResult.Ok("已打开所在文件夹并选中文件。"));
        }
        return Task.FromResult(ToolResult.Fail($"路径不存在：{path}"));
    }
}
