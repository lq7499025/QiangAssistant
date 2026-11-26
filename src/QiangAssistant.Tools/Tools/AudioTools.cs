using System.Globalization;
using QiangAssistant.Core;
using QiangAssistant.Tools.Media;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 媒体工具的公共骨架：逐个文件跑一条 ffmpeg 命令，把时长探测、失败原因和汇总话术收敛到一处。
/// 命令一律由 FFmpegService 的 public static Build* 生成，这里只做参数解析与批量循环。
/// </summary>
internal static class MediaBatch
{
    internal static List<string> Targets(ToolRequest r) => r.AllFilePaths();

    internal static ToolResult NoEngine(FFmpegService ffmpeg) =>
        ToolResult.Fail("没有检测到 FFmpeg，音频处理无法进行。强哥小秘安装脚本会自动带上便携版；或在设置里指定 ffmpeg.exe 路径。");

    internal static double? Double(ToolRequest r, string key)
    {
        var v = r.GetParam<string?>(key);
        return double.TryParse(v?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    /// <summary>秒数也接受 1:23 / 1:02.5 这种写法（用户手写参数时最常见）。</summary>
    internal static double? Seconds(ToolRequest r, string key)
    {
        var raw = r.GetParam<string?>(key)?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        if (raw.Contains(':'))
        {
            var parts = raw.Split(':');
            if (parts.Length == 2
                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var m)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
                return m * 60 + s;
            return null;
        }
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>跑一批：op 返回成品路径，或返回 null 表示这个文件失败（带原因）。</summary>
    internal static async Task<(List<string> Outputs, List<string> Notes)> RunAsync(
        IReadOnlyList<string> files, string verb, FFmpegService ffmpeg, ILog log,
        IProgress<ToolProgress>? progress, CancellationToken ct,
        Func<string, double, Task<(string? Out, string? Error)>> op)
    {
        var outputs = new List<string>();
        var notes = new List<string>();
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = files[i];
            progress?.Report(new ToolProgress
            {
                Percent = (i + 1) * 100.0 / files.Count,
                Message = files.Count > 1 ? $"{verb} {i + 1}/{files.Count}：{Path.GetFileName(path)}" : verb + "中…",
            });
            try
            {
                var (outPath, error) = await op(path, ffmpeg.GetDuration(path) ?? 0);
                if (outPath is not null) outputs.Add(outPath);
                else notes.Add($"{Path.GetFileName(path)}：{error}");
            }
            catch (Exception ex)
            {
                log.Error($"{verb}失败 {path}", ex);
                notes.Add($"{Path.GetFileName(path)}：{ex.Message}");
            }
        }
        return (outputs, notes);
    }

    internal static ToolResult Result(string verb, (List<string> Outputs, List<string> Notes) run, int total,
        string? detail = null)
    {
        if (run.Outputs.Count == 0)
            return ToolResult.Fail(run.Notes.Count > 0
                ? string.Join("；", run.Notes)
                : $"{verb}失败，请确认文件没有损坏。");

        var parts = new List<string>
        {
            run.Outputs.Count == total ? $"已{verb} {run.Outputs.Count} 个" : $"已{verb} {run.Outputs.Count}/{total} 个",
        };
        if (detail is not null) parts.Add(detail);
        parts.AddRange(run.Notes);
        return ToolResult.Ok(string.Join("；", parts) + "。", run.Outputs);
    }

    /// <summary>
    /// 沿用原文件的容器；扩展名缺失或 ffmpeg 不肯往里写时落到 mp3。
    /// </summary>
    internal static string WritableExt(string file)
    {
        var ext = OutputPlanner.NormalizeExt(Path.GetExtension(file));
        try { FFmpegService.AudioCodecFor(ext); return ext; }
        catch (ArgumentException) { return "mp3"; }
    }

    /// <summary>成品体积话术：GIF 动辄几十 MB，报个大小用户才知道要不要再调参数。</summary>
    internal static string Written(string path)
    {
        var kb = new FileInfo(path).Length / 1024.0;
        return kb >= 1024 ? $"{kb / 1024:0.#}MB" : $"{kb:0.#}KB";
    }
}

/// <summary>音频转格式：mp3 / m4a / aac / wav / flac / ogg / opus；源已是目标编码时直拷。</summary>
public sealed class AudioConvertTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public AudioConvertTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.audio.convert";
    public override string Name => "音频转格式";
    public override string Description => "音频在 MP3/M4A/WAV/FLAC/OGG/OPUS 之间转换；源已是目标编码时直接换封装，不重编码。输出新文件，不改动原音频。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var files = MediaBatch.Targets(r);
        var format = (r.GetParam("format", "mp3") ?? "mp3").Trim().TrimStart('.').ToLowerInvariant();
        try { FFmpegService.AudioCodecFor(format); }
        catch (ArgumentException) { return ToolResult.Fail($"暂不支持输出 {format.ToUpperInvariant()}。可选：mp3 / m4a / aac / wav / flac / ogg / opus。"); }

        // 码率只来自语音（「转成 128kbps」）；菜单不再摆这个字段——默认档的差异听不出来。
        int bitrate = r.GetParam("bitrateKbps", 0);
        bool takesBitrate = FFmpegService.AudioTakesBitrate(format);
        var run = await MediaBatch.RunAsync(files, "转格式", _ffmpeg, Services.Log, progress, ct, async (file, duration) =>
        {
            var outPath = OutputPlanner.EnsureFile(file, "." + format, out _, "converted");
            var (_, sourceCodec) = _ffmpeg.ProbeCodecs(file);
            var (ok, err) = await _ffmpeg.RunAsync(
                FFmpegService.BuildAudioConvertArgs(file, outPath, format,
                    takesBitrate && bitrate > 0 ? bitrate : null, sourceCodec),
                duration, progress, ct);
            return ok ? (outPath, null) : (null, VideoCompressTool.SummarizeFfmpegError(err, context: "audio"));
        });

        var codecNote = takesBitrate && bitrate > 0 ? $"，{bitrate} kbps" : "";
        return MediaBatch.Result("转格式", run, files.Count, files.Count == 1 ? $"成品 {format.ToUpperInvariant()}{codecNote}" : null);
    }
}

/// <summary>音频压到指定体积（按目标 KB 反推码率）。</summary>
public sealed class AudioCompressTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public AudioCompressTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.audio.compress";
    public override string Name => "压缩音频到指定体积";
    public override string Description => "把音频压到目标 KB 左右（自动反推码率）。压不到时会说明最低可行体积。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var files = MediaBatch.Targets(r);
        double targetKB = MediaBatch.Double(r, "targetKB") ?? 0;
        if (targetKB <= 0) return ToolResult.Fail("请先填写目标体积（KB）。");
        var format = (r.GetParam("format", "mp3") ?? "mp3").Trim().TrimStart('.').ToLowerInvariant();
        try { FFmpegService.AudioCodecFor(format); }
        catch (ArgumentException) { return ToolResult.Fail($"暂不支持输出 {format.ToUpperInvariant()}。可选：mp3 / m4a / aac / ogg / opus。"); }

        // 已经在目标以内的文件重编码只会变大，还会给出「压过了」的错觉：原样留着，只把话说清楚。
        static double KbOf(string f) => File.Exists(f) ? new FileInfo(f).Length / 1024.0 : double.MaxValue;
        var toDo = new List<string>();
        var already = new List<string>();
        foreach (var f in files)
        {
            if (KbOf(f) <= targetKB) already.Add(f); else toDo.Add(f);
        }
        if (toDo.Count == 0)
            return ToolResult.Ok($"这些音频本来就在 {targetKB:0.#}KB 以内" +
                                 $"（{(string.Join("、", already.Select(f => $"{Path.GetFileName(f)} {KbOf(f):0.#}KB")))}），没有再压。");

        var notes = new List<string>();
        if (already.Count > 0)
            notes.Add($"另有 {already.Count} 个本来就在目标以内，未改动");
        var run = await MediaBatch.RunAsync(toDo, "压缩", _ffmpeg, Services.Log, progress, ct, async (file, duration) =>
        {
            if (duration <= 0) return (null, "读不到时长，无法估算码率（文件可能损坏）");
            var outPath = OutputPlanner.EnsureFile(file, "." + format, out _, "compressed");
            var kbps = FFmpegService.AudioBitrateForTarget(targetKB, duration);
            var (ok, err) = await _ffmpeg.RunAsync(FFmpegService.BuildAudioCompressArgs(file, outPath, targetKB, duration),
                duration, progress, ct);
            if (!ok) return (null, VideoCompressTool.SummarizeFfmpegError(err, context: "audio"));
            var actual = new FileInfo(outPath).Length / 1024.0;
            if (actual > targetKB * 1.1)
                notes.Add($"{Path.GetFileName(file)}：已用最低码率 {kbps}k，实际 {actual:0.#}KB 仍大于目标");
            return (outPath, null);
        });

        return MediaBatch.Result("压缩", (run.Outputs, run.Notes.Concat(notes).ToList()), toDo.Count,
            toDo.Count == 1 && run.Outputs.Count == 1
                ? $"目标约 {targetKB:0.#}KB，实际 {new FileInfo(run.Outputs[0]).Length / 1024.0:0.#}KB"
                : null);
    }
}

/// <summary>音频截取：起点/时长/终点 + 可选淡入淡出，默认走无损流复制。</summary>
public sealed class AudioTrimTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public AudioTrimTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.audio.trim";
    public override string Name => "截取音频片段";
    public override string Description => "按时间段截取音频（起点秒、时长或终点），默认无损流复制，可选淡入淡出。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var file = r.FirstFilePath()!;
        var total = _ffmpeg.GetDuration(file) ?? 0;
        var start = Math.Max(0, MediaBatch.Seconds(r, "startSec") ?? 0);
        double? duration = MediaBatch.Seconds(r, "durationSec");
        if (duration is null && MediaBatch.Seconds(r, "endSec") is { } end)
        {
            if (end <= start) return ToolResult.Fail($"结束时间（{end:0.#}s）需要晚于开始时间（{start:0.#}s）。");
            duration = end - start;
        }
        // 「去掉最后 N 秒」：保留到 总时长-开始-N
        if (MediaBatch.Seconds(r, "trimEndSec") is { } te && te > 0)
        {
            if (total <= 0) return ToolResult.Fail("无法读取音频时长，无法执行「去掉最后 N 秒」。");
            var keep = total - start - te;
            if (keep <= 0.2) return ToolResult.Fail($"去掉的长度太长：音频总长 {total:0.#}s，要去的开头 {start:0.#}s + 结尾 {te:0.#}s。");
            duration = keep;
        }
        if (duration is null && start <= 0)
            return ToolResult.Fail("请告诉我要哪一段：例如「截取前 15 秒」或「从 30 秒到 60 秒」。");
        if (total > 0)
        {
            if (start >= total) return ToolResult.Fail($"开始时间（{start:0.#}s）超出了音频时长（{total:0.#}s）。");
            if (duration is { } d && start + d > total) duration = total - start;
        }

        var fadeIn = MediaBatch.Seconds(r, "fadeInSec");
        var fadeOut = MediaBatch.Seconds(r, "fadeOutSec");
        bool lossless = fadeIn is not > 0 && fadeOut is not > 0 && r.GetParam("lossless", true);

        var endLabel = duration is { } dd ? $"{start:0.#}-{start + dd:0.#}" : $"{start:0.#}-end";
        var outExt = MediaBatch.WritableExt(file);
        var outPath = OutputPlanner.EnsureFile(file, "." + outExt, out _, $"clip_{endLabel}".Replace('.', '_'));
        // 同格式截取才谈得上无损：换容器时 copy 出来的文件名字对不上内容
        if (lossless && outExt != OutputPlanner.NormalizeExt(Path.GetExtension(file)))
            lossless = false;

        var (ok, err) = await _ffmpeg.RunAsync(
            FFmpegService.BuildAudioTrimArgs(file, outPath, start, duration, lossless, fadeIn, fadeOut),
            duration ?? (total > 0 ? total - start : null), progress, ct);
        return ok
            ? ToolResult.Ok($"已截取 {endLabel} 秒{(lossless ? "（无损，秒级完成）" : "")}。", [outPath])
            : ToolResult.Fail($"FFmpeg 截取失败：{VideoCompressTool.SummarizeFfmpegError(err, context: "trim")}");
    }
}

/// <summary>音量：响度归一（直播/播客标准）与增益 dB，可同时开。</summary>
public sealed class AudioVolumeTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public AudioVolumeTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.audio.volume";
    public override string Name => "调整音频音量";
    public override string Description => "响度归一到 -16 LUFS（听着一致）或按 dB 增减音量，输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var files = MediaBatch.Targets(r);
        bool normalize = r.GetParam("normalize", true);
        double? gainDb = MediaBatch.Double(r, "gainDb");
        if (!normalize && gainDb is null) return ToolResult.Fail("请至少选一项：响度归一，或者填增益 dB。");

        var run = await MediaBatch.RunAsync(files, "调音量", _ffmpeg, Services.Log, progress, ct, async (file, duration) =>
        {
            var outPath = OutputPlanner.EnsureFile(file, "." + MediaBatch.WritableExt(file), out _, "audio");
            var (ok, err) = await _ffmpeg.RunAsync(
                FFmpegService.BuildAudioVolumeArgs(file, outPath, gainDb, normalize), duration, progress, ct);
            return ok ? (outPath, null) : (null, VideoCompressTool.SummarizeFfmpegError(err, context: "audio"));
        });

        var what = (normalize ? "响度归一" : "") + (normalize && gainDb is not null ? " + " : "") +
                   (gainDb is { } g ? $"{(g >= 0 ? "+" : "")}{g:0.#}dB" : "");
        return MediaBatch.Result("调音量", run, files.Count, files.Count == 1 ? what : null);
    }
}

/// <summary>音频降噪：afftdn 滤掉稳定的背景噪声（电流声/风声/持续嗡嗡声）。</summary>
public sealed class AudioDenoiseTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public AudioDenoiseTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.audio.denoise";
    public override string Name => "音频降噪";
    public override string Description => "降低音频里的持续背景噪声（电流声、风声、嗡嗡声），人声基本不变，输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var files = MediaBatch.Targets(r);
        int strength = Math.Clamp(r.GetParam("strength", 25), 10, 40);
        var ext = MediaBatch.WritableExt(files[0]);

        var run = await MediaBatch.RunAsync(files, "降噪", _ffmpeg, Services.Log, progress, ct, async (file, duration) =>
        {
            var outPath = OutputPlanner.EnsureFile(file, "." + ext, out _, "denoised");
            // nf 越低（越负）压得越狠；-25dB 适配一般环境噪声
            var (ok, err) = await _ffmpeg.RunAsync(
                FFmpegService.BuildAudioFilterArgs(file, outPath, $"afftdn=nf=-{strength}"), duration, progress, ct);
            return ok ? (outPath, null) : (null, VideoCompressTool.SummarizeFfmpegError(err, context: "denoise"));
        });

        return MediaBatch.Result("降噪", run, files.Count, files.Count == 1 ? $"噪声抑制 -{strength}dB" : null);
    }
}

/// <summary>音频变速不变调（0.25–8 倍）。</summary>
public sealed class AudioSpeedTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public AudioSpeedTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.audio.speed";
    public override string Name => "音频变速";
    public override string Description => "加快或放慢音频而不改变音调（atempo），输出新文件。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.AllFilePaths().Count > 0;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return MediaBatch.NoEngine(_ffmpeg);
        var files = MediaBatch.Targets(r);
        double speed = MediaBatch.Double(r, "speed") ?? 0;
        if (speed is < 0.25 or > 8) return ToolResult.Fail("倍速请在 0.25 到 8 之间（例如 1.5）。");

        var ext = MediaBatch.WritableExt(files[0]); // 一批共用一个容器，成品名字才整齐

        var run = await MediaBatch.RunAsync(files, "变速", _ffmpeg, Services.Log, progress, ct, async (file, duration) =>
        {
            var outPath = OutputPlanner.EnsureFile(file, "." + ext, out _, $"speed_{speed:0.##}".Replace('.', '_'));
            var (ok, err) = await _ffmpeg.RunAsync(FFmpegService.BuildAudioSpeedArgs(file, outPath, speed),
                duration > 0 ? duration / speed : null, progress, ct);
            return ok ? (outPath, null) : (null, VideoCompressTool.SummarizeFfmpegError(err, context: "audio"));
        });

        return MediaBatch.Result("变速", run, files.Count, files.Count == 1 ? $"{speed:0.##} 倍速" : null);
    }
}

/// <summary>音频信息：编码器、时长、码率、采样率、声道（ffprobe JSON 摘要）。</summary>
public sealed class AudioInfoTool : ExternalEngineTool
{
    private readonly FFmpegService _ffmpeg;
    public AudioInfoTool(ToolServices s, FFmpegService ffmpeg) : base(s) { _ffmpeg = ffmpeg; }
    public override string Id => "file.audio.info";
    public override string Name => "查看音频信息";
    public override string Description => "读出音频的时长、格式、码率、采样率与声道数。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.FirstFilePath() is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (!_ffmpeg.IsAvailable) return Task.FromResult(MediaBatch.NoEngine(_ffmpeg));
        var files = MediaBatch.Targets(r);
        var lines = new List<string>();
        foreach (var file in files)
        {
            var json = _ffmpeg.ProbeJson(file);
            if (json is null) { lines.Add($"{Path.GetFileName(file)}：读不到信息"); continue; }
            lines.Add($"{Path.GetFileName(file)}：{Summarize(json)}");
        }
        return Task.FromResult(ToolResult.Ok(string.Join("\n", lines)));
    }

    /// <summary>从 ffprobe 的 JSON 里挑人要看的那几项；解析失败就退回报时长。</summary>
    internal static string Summarize(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var audio = root.TryGetProperty("streams", out var streams)
                ? streams.EnumerateArray().FirstOrDefault(s => s.TryGetProperty("codec_type", out var t) && t.GetString() == "audio")
                : default;
            var format = root.TryGetProperty("format", out var f) ? f : default;

            var parts = new List<string>();
            if (HasStr(audio, "codec_name", out var codec)) parts.Add(codec);
            var durationSec = format.ValueKind == System.Text.Json.JsonValueKind.Object
                              && format.TryGetProperty("duration", out var dur)
                              && double.TryParse(dur.ToString(), out var d) ? d : 0;
            if (durationSec > 0)
                parts.Add(TimeSpan.FromSeconds(durationSec).ToString(durationSec >= 3600 ? @"h\:mm\:ss" : @"mm\:ss"));

            // 码率：容器上那份更准，音频流自己标了就用音频流的
            var bitRate = Num(format, "bit_rate") ?? Num(audio, "bit_rate");
            if (bitRate is { } br && br > 0) parts.Add($"{br / 1000}kbps");
            if (Num(audio, "sample_rate") is { } sr) parts.Add($"{sr}Hz");
            if (Num(audio, "channels") is { } ch) parts.Add($"{ch} 声道");
            return parts.Count > 0 ? string.Join(" · ", parts) : "没有音频流";
        }
        catch (Exception)
        {
            return "信息解析失败";
        }
    }

    private static bool HasStr(System.Text.Json.JsonElement e, string prop, out string value)
    {
        value = "";
        if (e.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
        if (!e.TryGetProperty(prop, out var v)) return false;
        value = v.ToString();
        return value.Length > 0;
    }

    private static long? Num(System.Text.Json.JsonElement e, string prop)
    {
        if (e.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        if (!e.TryGetProperty(prop, out var v)) return null;
        return long.TryParse(v.ToString(), out var n) ? n : null;
    }
}
