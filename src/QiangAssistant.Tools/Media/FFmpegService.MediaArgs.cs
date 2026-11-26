using System.Globalization;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Media;

/// <summary>
/// 音频与进阶视频的命令构建（阶段 2）。全部是 public static 纯函数：进参数、出 argv，不碰进程也不碰磁盘，
/// 单测直接断言数组内容。UI 层永远不要自己拼 ffmpeg 命令（见 FFmpegService 类注释）。
/// </summary>
public sealed partial class FFmpegService
{
    // ================= 音频 =================

    // 只列纯音频容器：mp4/mkv/webm 那类的音频编码在 AudioEncodeArgs 里按视频容器挑，混在一张表里会互相顶。
    private static readonly Dictionary<string, string> AudioCodecs = new()
    {
        ["mp3"] = "libmp3lame",
        ["m4a"] = "aac",
        ["aac"] = "aac",
        ["wav"] = "pcm_s16le",
        ["flac"] = "flac",
        ["ogg"] = "libvorbis",
        ["opus"] = "libopus",
    };

    /// <summary>容器后缀 → 编码器。wav 是裸 PCM、flac 无损，两者不吃码率。</summary>
    public static string AudioCodecFor(string format) =>
        AudioCodecOrNullFor(format) ?? throw new ArgumentException($"暂不支持输出音频格式：{format}");

    /// <summary>纯音频容器才回编码器，其它（mp4/mkv/…）回 null。</summary>
    public static string? AudioCodecOrNullFor(string format) =>
        AudioCodecs.TryGetValue(Normalize(format), out var codec) ? codec : null;

    /// <summary>该格式能不能塞 -b:a（wav/flac 传了会被 ffmpeg 忽略或报错）。</summary>
    public static bool AudioTakesBitrate(string format) =>
        AudioCodecFor(format) is not ("pcm_s16le" or "flac");

    /// <summary>
    /// 源音频编码是否就是目标容器的原生编码——是的话直接 -c:a copy，音质一个 bit 都不掉。
    /// ffprobe 报的是码流名（mp3、vorbis），编码器名带 lib 前缀，所以要对一张别名表。
    /// </summary>
    public static bool AudioCanCopy(string? sourceCodec, string format)
    {
        if (string.IsNullOrEmpty(sourceCodec)) return false;
        try
        {
            return AudioCodecFor(format) switch
            {
                "aac" => sourceCodec == "aac",
                "libmp3lame" => sourceCodec == "mp3",
                "libvorbis" => sourceCodec == "vorbis",
                "libopus" => sourceCodec == "opus",
                "flac" => sourceCodec == "flac",
                "pcm_s16le" => sourceCodec == "pcm_s16le",
                _ => false,
            };
        }
        catch (ArgumentException)
        {
            return false; // 不认识的格式交给调用方抛错，这里只回答「能不能拷」
        }
    }

    /// <summary>
    /// 音频转码。源本来就是目标编码时直拷；bitrateKbps 为空时用编码器默认质量。
    /// </summary>
    public static string[] BuildAudioConvertArgs(string input, string output, string format, int? bitrateKbps = null, string? sourceCodec = null)
    {
        List<string> a = ["-vn", "-i", input];
        if (AudioCanCopy(sourceCodec, format))
        {
            a.AddRange(["-c:a", "copy", output]);
            return a.ToArray();
        }
        a.AddRange(["-c:a", AudioCodecFor(format)]);
        if (bitrateKbps is { } k && k > 0 && AudioTakesBitrate(format)) a.AddRange(["-b:a", $"{k}k"]);
        a.Add(output);
        return a.ToArray();
    }

    /// <summary>
    /// 按目标体积反推音频码率（kbit/s）：KB×8192 位 ÷ 1000 ÷ 秒。
    /// 钳到 24–320k；贴着下限说明目标体积本身不现实，调用方要如实回报而不是假装成功。
    /// </summary>
    public static int AudioBitrateForTarget(double targetKB, double durationSec)
    {
        if (targetKB <= 0) throw new ArgumentException("目标体积要大于 0。", nameof(targetKB));
        var kbps = (int)Math.Round(targetKB * 8192.0 / 1000.0 / Math.Max(durationSec, 0.5));
        return Math.Clamp(kbps, 24, 320);
    }

    /// <summary>目标体积压缩音频（恒定码率一遍过；音频不需要两遍编码）。</summary>
    public static string[] BuildAudioCompressArgs(string input, string output, double targetKB, double durationSec) =>
        BuildAudioConvertArgs(input, output, ExtOf(output), AudioBitrateForTarget(targetKB, durationSec));

    /// <summary>
    /// 音频截取。lossless=true 走流复制（mp3/m4a 秒级完成，切点对齐帧）；
    /// 带淡入淡出时必须重编码，调用方负责传 lossless=false。
    /// </summary>
    public static string[] BuildAudioTrimArgs(string input, string output, double startSec, double? durationSec,
        bool lossless = true, double? fadeInSec = null, double? fadeOutSec = null)
    {
        if (startSec < 0) throw new ArgumentException("起点不能是负数。", nameof(startSec));
        var a = new List<string>();
        if (startSec > 0) a.AddRange(["-ss", Num(startSec)]);
        a.AddRange(["-i", input]);
        if (durationSec is { } dur && dur > 0) a.AddRange(["-t", Num(dur)]);

        var fades = AudioFadeFilter(durationSec, fadeInSec, fadeOutSec);
        if (fades.Count > 0) a.AddRange(["-af", string.Join(",", fades), "-c:a", AudioCodecFor(ExtOf(output))]);
        else if (lossless) a.AddRange(["-c:a", "copy"]);
        else a.AddRange(["-c:a", AudioCodecFor(ExtOf(output))]);
        a.Add(output);
        return [.. a];
    }

    /// <summary>淡入淡出滤镜。秒数相对成品，所以淡出的起点要按截取长度倒推。</summary>
    private static List<string> AudioFadeFilter(double? durationSec, double? fadeInSec, double? fadeOutSec)
    {
        var filters = new List<string>();
        if (fadeInSec is { } fin && fin > 0) filters.Add($"afade=t=in:st=0:d={Num(fin)}");
        if (fadeOutSec is { } fout && fout > 0)
        {
            var total = durationSec is { } d && d > 0 ? d : 0;
            // 时长探测失败（total=0）时不加淡出：写个 st=负数 会让 ffmpeg 直接报错
            if (total > fout) filters.Add($"afade=t=out:st={Num(total - fout)}:d={Num(fout)}");
        }
        return filters;
    }

    /// <summary>音量处理：响度归一（loudnorm，播客常用的 -16 LUFS）与增益 dB 可叠加。</summary>
    public static string[] BuildAudioVolumeArgs(string input, string output, double? gainDb = null, bool normalize = false)
    {
        var filters = new List<string>();
        if (normalize) filters.Add("loudnorm=I=-16:TP=-1.5:LRA=11");
        if (gainDb is { } g && Math.Abs(g) > 0.01) filters.Add($"volume={Num(g)}dB");
        if (filters.Count == 0) throw new ArgumentException("既没选响度归一也没填增益。", nameof(gainDb));

        var format = ExtOf(output);
        List<string> a = ["-vn", "-i", input, "-af", string.Join(",", filters), "-c:a", AudioCodecFor(format)];
        if (AudioTakesBitrate(format)) a.AddRange(["-b:a", "192k"]);
        a.Add(output);
        return a.ToArray();
    }

    /// <summary>
    /// atempo 只接受 0.5–2.0，超出必须串多级：3 倍 = 2.0×1.5，0.25 倍 = 0.5×0.5。
    /// </summary>
    public static string AudioSpeedFilter(double speed)
    {
        if (speed <= 0) throw new ArgumentException("倍速要大于 0。", nameof(speed));
        var parts = new List<string>();
        var remain = speed;
        while (remain > 2.0 + 1e-9) { parts.Add($"atempo={Num(2.0)}"); remain /= 2.0; }
        while (remain < 0.5 - 1e-9) { parts.Add($"atempo={Num(0.5)}"); remain /= 0.5; }
        parts.Add($"atempo={Num(remain)}");
        return string.Join(",", parts);
    }

    /// <summary>音频变速不变调。</summary>
    public static string[] BuildAudioSpeedArgs(string input, string output, double speed)
    {
        var format = ExtOf(output);
        List<string> a = ["-vn", "-i", input, "-af", AudioSpeedFilter(speed), "-c:a", AudioCodecFor(format)];
        if (AudioTakesBitrate(format)) a.AddRange(["-b:a", "192k"]);
        a.Add(output);
        return a.ToArray();
    }

    // ================= 视频进阶 =================

    /// <summary>抽一帧（封面/截图）。atSec 为空取第一帧。</summary>
    public static string[] BuildFrameArgs(string input, string output, double? atSec = null)
    {
        var a = new List<string>();
        if (atSec is { } t && t > 0) a.AddRange(["-ss", Num(t)]);
        a.AddRange(["-i", input, "-frames:v", "1"]);
        // 存成 JPG/BMP 时像素格式必须收敛，否则 10bit 或带 alpha 的源会让 ffmpeg 直接失败
        if (ExtOf(output) is "jpg" or "jpeg" or "bmp") a.AddRange(["-pix_fmt", "yuvj420p"]);
        a.Add(output);
        return [.. a];
    }

    /// <summary>改画面尺寸：给高则宽按 -2 自动取偶数（x264 要求偶数边长），反之同理。</summary>
    public static string[] BuildVideoResizeArgs(string input, string output, int? scaleHeight, int? scaleWidth,
        int? fps = null, int crf = 20)
    {
        if (scaleHeight is null && scaleWidth is null) throw new ArgumentException("至少给一个目标边长。");
        var filter = scaleHeight is { } h ? $"scale=-2:{h}" : $"{scaleWidth}:-2";
        return BuildProcessArgs(input, output, [filter], [], fps: fps, crf: crf);
    }

    /// <summary>
    /// 改比例滤镜（纯字符串，可单测）。表达式里只有 iw/ih 和数字，不出现路径也不出现用户文本。
    /// crop：谁超出目标比例就居中裁谁；pad：谁不足就补谁，最后统一取偶数边长。
    /// 含逗号的表达式必须裹在单引号里——ffmpeg 的滤镜图语法拿逗号当滤镜分隔符；
    /// 引号内不能再转义逗号，反斜杠会被表达式解析器当字面量，只能用裸逗号。
    /// </summary>
    public static string BuildVideoRatioFilter(double ratio, string mode = "crop", string background = "black")
    {
        if (ratio <= 0) throw new ArgumentException("比例要大于 0。", nameof(ratio));
        var r = Num(ratio);
        var tooWide = $"gt(iw/ih,{r})";
        return mode == "pad"
            ? $"pad='if({tooWide},iw,ih*{r})':'if({tooWide},iw/{r},ih)':'(ow-iw)/2':'(oh-ih)/2':color={SafeColor(background)}," +
              "scale=trunc(iw/2)*2:trunc(ih/2)*2"
            : $"crop='if({tooWide},ih*{r},iw)':'if({tooWide},ih,iw/{r})':'(iw-ow)/2':'(ih-oh)/2'," +
              "scale=trunc(iw/2)*2:trunc(ih/2)*2";
    }

    /// <summary>按比例居中裁剪（一条命令：滤镜 + 重编码）。</summary>
    public static string[] BuildVideoRatioArgs(string input, string output, double ratio, string mode = "crop",
        string background = "black", int crf = 20) =>
        BuildProcessArgs(input, output, [BuildVideoRatioFilter(ratio, mode, background)], [], crf: crf);

    /// <summary>倍速：视频 setpts、音频 atempo（可去掉声）。</summary>
    public static string[] BuildVideoSpeedArgs(string input, string output, double speed, bool keepAudio = true, int crf = 20)
    {
        if (speed <= 0) throw new ArgumentException("倍速要大于 0。", nameof(speed));
        var args = new List<string> { "-i", input, "-vf", $"setpts=PTS/{Num(speed)}" };
        if (keepAudio) args.AddRange(["-af", AudioSpeedFilter(speed)]);
        args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", crf.ToString(), "-pix_fmt", "yuv420p"]);
        args.AddRange(keepAudio ? ["-c:a", "aac", "-b:a", "160k"] : ["-an"]);
        args.AddRange(["-movflags", "+faststart", output]);
        return [.. args];
    }

    /// <summary>GIF：一条命令里 split 出调色板再 paletteuse（两遍效果，省掉中间产物）。</summary>
    public static string[] BuildGifArgs(string input, string outputPath, int fps = 12, int? width = null,
        double? startSec = null, double? durationSec = null)
    {
        var a = new List<string>();
        if (startSec is { } ss && ss > 0) a.AddRange(["-ss", Num(ss)]);
        a.AddRange(["-i", input]);
        if (durationSec is { } d && d > 0) a.AddRange(["-t", Num(d)]);
        a.AddRange(["-filter_complex",
            $"[0:v]fps={Fps(fps)}{ScaleForGif(width)},split[a][b];[a]palettegen[p];[b][p]paletteuse=dither=bayer:bayer_scale=3",
            "-loop", "0", outputPath]);
        return [.. a];
    }

    /// <summary>
    /// 文字水印。文本走 textfile：滤镜字符串里出现不了用户文字，
    /// 冒号/引号/反斜杠这些 filter 转义问题一次性绕开（中文同样不用额外处理）。
    /// </summary>
    public static string[] BuildWatermarkArgs(string input, string output, string textFilePath,
        string position = "br", int fontSize = 0, string? fontFile = null,
        string color = "white", int opacityPercent = 80)
    {
        var (x, y) = position switch
        {
            "tl" => ("20", "20"),
            "tr" => ("w-tw-20", "20"),
            "bl" => ("20", "h-th-20"),
            "center" => ("(w-tw)/2", "(h-th)/2"),
            _ => ("w-tw-20", "h-th-20"),
        };
        var alpha = (Math.Clamp(opacityPercent, 5, 100) / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
        var draw = $"drawtext=textfile='{FilterPath(textFilePath)}':fontcolor={SafeColor(color)}@{alpha}:x={x}:y={y}";
        if (fontSize > 0) draw += $":fontsize={fontSize}";
        if (fontFile is not null) draw += $":fontfile='{FilterPath(fontFile)}'";

        return ["-i", input, "-vf", draw, "-c:v", "libx264", "-preset", "veryfast", "-crf", "20",
            "-pix_fmt", "yuv420p", "-c:a", "copy", "-movflags", "+faststart", output];
    }

    /// <summary>
    /// 滤镜参数里的路径：换成 / 并转义盘符冒号（滤镜语法里 : 是选项分隔符、\ 是转义符）。
    /// 这是 drawtext/fontfile 最容易踩的坑，单测锁死。
    /// </summary>
    public static string FilterPath(string path) => path.Replace('\\', '/').Replace(":", "\\:");

    /// <summary>颜色白名单：用户填的颜色进不了滤镜字符串，也就没有转义压力。</summary>
    private static string SafeColor(string color) =>
        color.ToLowerInvariant() is "white" or "black" or "red" or "green" or "blue" or "yellow" or "gray" or "grey"
            ? color.ToLowerInvariant() : "white";

    private static string ScaleForGif(int? width) => width is { } w ? $",scale={Even(w)}:-1:flags=lanczos" : "";

    private static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Fps(int fps) => Math.Clamp(fps, 1, 50).ToString();
    private static int Even(int v) => v < 2 ? 2 : v % 2 == 0 ? v : v + 1;
    private static string Normalize(string format) => format.Trim().TrimStart('.').ToLowerInvariant();
    private static string ExtOf(string path) => Normalize(System.IO.Path.GetExtension(path));

    /// <summary>ffprobe 取结构化信息（JSON）。</summary>
    public static string[] BuildProbeInfoArgs(string input) =>
        ["-v", "error", "-show_format", "-show_streams", "-of", "json", input];

    /// <summary>用 ffprobe 输出 JSON；没装 ffprobe 或读取失败返回 null。</summary>
    public string? ProbeJson(string mediaFile)
    {
        var exe = Detect() ?? throw new InvalidOperationException("没有检测到 FFmpeg。");
        var probe = _ffprobePath ?? exe.Replace("ffmpeg", "ffprobe");
        if (!File.Exists(probe)) return null;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = probe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in BuildProbeInfoArgs(mediaFile)) psi.ArgumentList.Add(arg);
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return null;
            var json = p.StandardOutput.ReadToEnd();
            p.WaitForExit(20000);
            return p.ExitCode == 0 ? json : null;
        }
        catch (Exception ex)
        {
            _log.Warn($"ffprobe 失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 取第一条视频流 / 音频流的编码名，用于判断能否直拷。
    /// null = 没探到（没装 ffprobe、文件读不了）；空串 = 探测成功但没有这条流。
    /// </summary>
    public (string? Video, string? Audio) ProbeCodecs(string mediaFile)
    {
        if (Detect() is null) return (null, null);
        var json = ProbeJson(mediaFile);
        return json is null ? (null, null) : ParseCodecs(json);
    }

    /// <summary>解析 ffprobe 的 JSON（纯函数，单测锁死）。</summary>
    public static (string? Video, string? Audio) ParseCodecs(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("streams", out var streams)
                || streams.ValueKind != System.Text.Json.JsonValueKind.Array)
                return (null, null);

            string? video = null, audio = null;
            foreach (var s in streams.EnumerateArray())
            {
                if (s.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                var type = s.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                var codec = s.TryGetProperty("codec_name", out var c) ? c.GetString() : null;
                if (type == "video" && video is null) video = codec ?? "";
                else if (type == "audio" && audio is null) audio = codec ?? "";
            }
            return (video ?? "", audio ?? "");
        }
        catch (Exception)
        {
            return (null, null);
        }
    }
}
