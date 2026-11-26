using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Media;

/// <summary>
/// FFmpeg 统一入口：检测、命令构建（纯函数可单测）、执行与进度解析、录屏。
/// UI 层永远不要自己拼 ffmpeg 命令。
/// 构建结果是 argv 数组，逐元素进 ProcessStartInfo.ArgumentList：路径原样放进数组即可，
/// 自己加的引号不会被剥掉，反而会变成文件名的一部分（含空格的路径会当场打不开）。
/// </summary>
public sealed partial class FFmpegService
{
    private readonly AppSettings _settings;
    private readonly ILog _log;
    private string? _ffmpegPath;
    private string? _ffprobePath;

    public FFmpegService(AppSettings settings, ILog log)
    {
        _settings = settings;
        _log = log;
    }

    public bool IsAvailable => Detect() is not null;

    public string? Detect()
    {
        if (_ffmpegPath is not null) return File.Exists(_ffmpegPath) ? _ffmpegPath : null;

        // 测试/调试可用环境变量强制指定；指向无效路径时保持"未检测到"的诚实行为
        var forced = Environment.GetEnvironmentVariable("QIANG_FFMPEG_PATH");
        if (forced is not null)
        {
            _ffmpegPath = File.Exists(forced) ? forced : "";
            return _ffmpegPath == "" ? null : _ffmpegPath;
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_settings.FFmpegPath)) candidates.Add(_settings.FFmpegPath);
        var bundled = BundledTools.Find("ffmpeg", "ffmpeg.exe");
        if (bundled is not null) candidates.Add(bundled);
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        candidates.AddRange(SplitPathDirs(pathEnv).Select(d => Path.Combine(d, "ffmpeg.exe")));
        candidates.Add(@"C:\ffmpeg\bin\ffmpeg.exe");
        candidates.Add(@"C:\Program Files\ffmpeg\bin\ffmpeg.exe");

        foreach (var c in candidates)
        {
            if (!File.Exists(c)) continue;
            _ffmpegPath = c;
            var probe = Path.Combine(Path.GetDirectoryName(c)!, "ffprobe.exe");
            _ffprobePath = File.Exists(probe) ? probe : null;
            _log.Info($"FFmpeg: {c}");
            return c;
        }
        _log.Warn("没有检测到 FFmpeg");
        return null;
    }

    private static IEnumerable<string> SplitPathDirs(string pathEnv) =>
        pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>取媒体时长（秒）。失败返回 null。</summary>
    public double? GetDuration(string mediaFile)
    {
        var probe = Detect();
        if (probe is null) return null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _ffprobePath ?? probe.Replace("ffmpeg", "ffprobe"),
                Arguments = $"-v error -show_entries format=duration -of csv=p=0 \"{mediaFile}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(15000);
            return double.TryParse(output, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        }
        catch (Exception ex)
        {
            _log.Warn($"ffprobe 失败: {ex.Message}");
            return null;
        }
    }

    // ================= 命令构建（纯函数，单元测试覆盖） =================

    /// <summary>
    /// 源视频编码能不能原样装进目标容器。探不到（null）就返回 false —— 宁可慢，也别赌出一个打不开的文件。
    /// codec 为空串表示这个媒体根本没有视频流，那没什么可编的，算可以直拷。
    /// </summary>
    public static bool CanMuxVideo(string? codec, string format)
    {
        if (codec is "") return true;
        if (string.IsNullOrEmpty(codec)) return false;
        return Normalize(format) switch
        {
            "mkv" => true, // Matroska 几乎什么都装
            "mp4" or "mov" or "m4v" => codec is "h264" or "hevc" or "mpeg4" or "av1",
            "flv" => codec is "h264" or "hevc",
            "ts" or "mpegts" => codec is "h264" or "hevc" or "mpeg2video" or "mpeg4",
            "webm" => codec is "vp8" or "vp9" or "av1",
            _ => false, // avi/wmv 这类老容器一律重编码
        };
    }

    /// <summary>源音频编码能不能原样装进目标容器（判据同 <see cref="CanMuxVideo"/>）。</summary>
    public static bool CanMuxAudio(string? codec, string format)
    {
        if (codec is "") return true;
        if (string.IsNullOrEmpty(codec)) return false;
        return Normalize(format) switch
        {
            "mkv" => true,
            "mp4" or "mov" or "m4v" => codec is "aac" or "alac",
            "flv" => codec is "aac" or "mp3" or "mp2",
            "ts" or "mpegts" => codec is "aac" or "mp3" or "mp2" or "ac3",
            "webm" => codec is "opus" or "vorbis",
            _ => false,
        };
    }

    /// <summary>
    /// 容器转换。能直拷就直拷：mp4→mkv 这种只是换个包装盒，重编码会把画质掉一档、体积凭空少一半
    /// （用户踩过的坑）。只有源编码真的装不进目标容器时才重编码，且走视觉无损档（crf 18）。
    /// </summary>
    public static string[] BuildConvertArgs(string input, string output, string format, string? videoCodec = null, string? audioCodec = null)
    {
        var f = Normalize(format);
        var copyVideo = CanMuxVideo(videoCodec, f);
        var copyAudio = CanMuxAudio(audioCodec, f);

        var a = new List<string> { "-i", input };
        if (copyVideo && copyAudio) a.AddRange(["-c", "copy"]);
        else
        {
            a.AddRange(copyVideo ? ["-c:v", "copy"] : VideoEncodeArgs(f));
            a.AddRange(copyAudio ? ["-c:a", "copy"] : AudioEncodeArgs(f));
        }
        if (f is "mp4" or "mov" or "m4v") a.AddRange(["-movflags", "+faststart"]);
        a.Add(output);
        return [.. a];
    }

    /// <summary>该容器是否整条流都能直拷（工具用它决定给用户报「画质无损」还是「已重编码」）。</summary>
    public static bool ConvertsLosslessly(string format, string? videoCodec, string? audioCodec) =>
        CanMuxVideo(videoCodec, format) && CanMuxAudio(audioCodec, format);

    private static string[] VideoEncodeArgs(string f) => f switch
    {
        "webm" => ["-c:v", "libvpx-vp9", "-b:v", "0", "-crf", "30", "-deadline", "good", "-cpu-used", "3"],
        "avi" => ["-c:v", "mpeg4", "-qscale:v", "3"],
        _ => ["-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p"],
    };

    private static string[] AudioEncodeArgs(string f) => f switch
    {
        "webm" => ["-c:a", "libopus", "-b:a", "160k"],
        "avi" => ["-c:a", "libmp3lame", "-b:a", "192k"],
        "flv" => ["-c:a", "aac", "-ar", "44100", "-b:a", "160k"],
        "ts" or "mpegts" => ["-c:a", "aac", "-b:a", "160k", "-f", "mpegts"],
        _ => ["-c:a", "aac", "-b:a", "160k"],
    };

    /// <summary>CRF 恒定质量压缩。可同时缩放分辨率（高度，宽自动）/降帧率。</summary>
    public static string[] BuildCompressCrfArgs(string input, string output, int crf = 24, int? scaleHeight = null, int? fps = null)
    {
        List<string> a = ["-i", input];
        var vf = new List<string>();
        if (scaleHeight is { } sh) vf.Add($"scale=-2:{sh}");
        if (vf.Count > 0) a.AddRange(["-vf", string.Join(",", vf)]);
        if (fps is { } f) a.AddRange(["-r", f.ToString()]);
        a.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", crf.ToString(), "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", output]);
        return a.ToArray();
    }

    /// <summary>
    /// 目标体积 → 视频码率 kbps（8bit/字节 = 8192 kbit/MB，再扣掉音频；无声片传 audioKbps:0，
    /// 不然会白留 128k 给不存在的音轨，画面平白糊一层）。
    /// atFloor 表示算出来已经跌破 80k 下限：这个目标体积对该时长来说根本做不到，调用方要如实告诉用户，
    /// 不能默默按 80k 编完再报「压缩完成」。
    /// </summary>
    public static (int videoKbps, bool atFloor) VideoKbpsForTarget(double targetMB, double durationSec, int audioKbps = 128)
    {
        var raw = targetMB * 8192.0 / Math.Max(durationSec, 1.0) - audioKbps;
        return ((int)Math.Clamp(raw, 80, 100_000), raw <= 80);
    }

    /// <summary>
    /// 两遍编码的单遍参数。第一遍只统计画面复杂度（-an -f null），第二遍才写成品。
    /// 为什么两遍：用户填了目标体积就得按目标出片，单遍 ABR 是按「平均码率」硬编，复杂场景会大幅超支——
    /// 真实反馈是「填 10MB 出来 23MB」，那这个输入框就没有意义了。x264 第二遍会按第一遍的统计把字节
    /// 分配到每个帧上，误差通常在几个百分点内。
    /// 这里不挂 -maxrate/-bufsize：VBV 约束会把总字节数顶偏，反而降低估算精度。
    /// </summary>
    public static string[] BuildCompressTwoPassArgs(
        string input, string output, double targetMB, double durationSec, int pass, string passLogPrefix,
        int audioKbps = 128, int? scaleHeight = null, int? fps = null)
    {
        var (videoKbps, _) = VideoKbpsForTarget(targetMB, durationSec, audioKbps);
        List<string> a = ["-i", input];
        var vf = new List<string>();
        if (scaleHeight is { } sh) vf.Add($"scale=-2:{sh}");
        if (vf.Count > 0) a.AddRange(["-vf", string.Join(",", vf)]);
        if (fps is { } f) a.AddRange(["-r", f.ToString()]);
        a.AddRange(
        [
            "-c:v", "libx264", "-preset", "medium",
            "-b:v", $"{videoKbps}k", "-pass", pass.ToString(), "-passlogfile", passLogPrefix,
            "-pix_fmt", "yuv420p",
        ]);
        if (pass == 1) return [.. a, "-an", "-f", "null", NullSink];
        if (audioKbps > 0) a.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k"]);
        a.AddRange(["-movflags", "+faststart", output]);
        return a.ToArray();
    }

    /// <summary>第一遍的丢弃目标：Windows 的空设备。FFmpeg 认 NUL，不认 /dev/null。</summary>
    private const string NullSink = "NUL";

    /// <summary>
    /// 目标体积两遍编码。passLogDir 是本调用的私有目录（x264 会在里面写 -0.log/-0.log.mbtree），
    /// 由调用方负责建与删；不同文件不能共用前缀，否则统计会互相污染。
    /// </summary>
    public async Task<(bool ok, string stderrTail)> CompressTwoPassAsync(
        string input, string output, double targetMB, double durationSec, string passLogDir,
        int? scaleHeight = null, int? fps = null, int audioKbps = 128,
        IProgress<ToolProgress>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(passLogDir);
        var prefix = Path.Combine(passLogDir, "x264_2pass");
        progress?.Report(new ToolProgress { Message = "第一遍：统计画面复杂度…" });
        var p1 = BuildCompressTwoPassArgs(input, output, targetMB, durationSec, 1, prefix, audioKbps, scaleHeight, fps);
        var (ok1, err1) = await RunAsync(p1, durationSec, progress, ct);
        if (!ok1) return (false, err1);

        progress?.Report(new ToolProgress { Message = "第二遍：按目标体积编码…" });
        var p2 = BuildCompressTwoPassArgs(input, output, targetMB, durationSec, 2, prefix, audioKbps, scaleHeight, fps);
        return await RunAsync(p2, durationSec, progress, ct);
    }

    /// <summary>
    /// 复合视频处理：任意组合 旋转/镜像/缩放（视频滤镜链）+ 降噪/音量/响度（音频滤镜链）
    /// + 截取（-ss/-t）+ 降帧率 + 压缩（目标体积或 CRF），一条 FFmpeg 命令完成。
    /// 每条流按需编解码：没动的流走 copy，速度最优。
    /// </summary>
    public static string[] BuildProcessArgs(
        string input, string output,
        IReadOnlyList<string> videoFilters, IReadOnlyList<string> audioFilters,
        double? startSec = null, double? durationSec = null,
        int? fps = null, int? crf = null, double? targetMB = null, double? totalDurationSec = null)
    {
        var needVideoEncode = videoFilters.Count > 0 || fps is not null || crf is not null || targetMB is not null;
        var needAudioEncode = audioFilters.Count > 0 || needVideoEncode; // 重编码视频时音频也转 AAC 保持容器兼容

        List<string> a = [];
        if (startSec is { } ss && ss > 0) a.AddRange(["-ss", ss.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        a.AddRange(["-i", input]);
        if (durationSec is { } dur && dur > 0) a.AddRange(["-t", dur.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        if (videoFilters.Count > 0) a.AddRange(["-vf", string.Join(",", videoFilters)]);
        if (audioFilters.Count > 0) a.AddRange(["-af", string.Join(",", audioFilters)]);
        if (fps is { } f) a.AddRange(["-r", f.ToString()]);

        if (needVideoEncode)
        {
            int? vKbps = null;
            if (targetMB is { } mb && totalDurationSec is { } td)
            {
                var (v, _) = VideoKbpsForTarget(mb, td);
                vKbps = v;
                a.AddRange(["-b:v", $"{vKbps}k", "-maxrate", $"{(int)(vKbps * 1.45)}k", "-bufsize", $"{vKbps * 2}k"]);
            }
            a.AddRange(["-c:v", "libx264", "-preset", targetMB is not null ? "medium" : "veryfast",
                "-crf", (crf ?? 20).ToString(), "-pix_fmt", "yuv420p"]);
        }
        else
        {
            a.Add("-c:v");
            a.Add("copy");
        }

        if (needAudioEncode) a.AddRange(["-c:a", "aac", "-b:a", "160k"]);
        else a.AddRange(["-c:a", "copy"]);
        a.AddRange(["-movflags", "+faststart", output]);
        return a.ToArray();
    }

    /// <summary>拼接多个视频：concat demuxer + 流复制（输入格式需一致，不一致时由调用方回退重编码）。</summary>
    public static string[] BuildConcatCopyArgs(string concatListFile, string output) =>
        ["-f", "concat", "-safe", "0", "-i", concatListFile, "-c", "copy", "-movflags", "+faststart", output];

    /// <summary>拼接（重编码回退）：输入格式不一致时用 concat filter。</summary>
    public static string[] BuildConcatReencodeArgs(IReadOnlyList<string> inputs, string output, bool withAudio)
    {
        List<string> a = [];
        foreach (var f in inputs) a.AddRange(["-i", f]);
        if (withAudio)
        {
            var map = string.Join("", inputs.Select((_, i) => $"[{i}:v][{i}:a]"));
            a.AddRange(["-filter_complex", $"{map}concat=n={inputs.Count}:v=1:a=1[v][a]", "-map", "[v]", "-map", "[a]"]);
        }
        else
        {
            var map = string.Join("", inputs.Select((_, i) => $"[{i}:v]"));
            a.AddRange(["-filter_complex", $"{map}concat=n={inputs.Count}:v=1:a=0[v]", "-map", "[v]"]);
        }
        a.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", output]);
        return a.ToArray();
    }

    /// <summary>
    /// 提取音轨。源编码已经是目标容器的原生编码时（mp4 里的 AAC → M4A，最常见那条路）直接流复制，
    /// 音质零损失还快；确实需要转码才走编码，码率缺省 192k。wav/flac 是无损编码，不能吃 -b:a。
    /// </summary>
    public static string[] BuildExtractAudioArgs(string input, string output, int bitrateKbps = 0, string? sourceCodec = null)
    {
        var format = ExtOf(output);
        List<string> a = ["-i", input, "-vn"];
        if (AudioCanCopy(sourceCodec, format))
        {
            a.AddRange(["-c:a", "copy", output]);
            return [.. a];
        }
        a.AddRange(["-c:a", AudioCodecFor(format)]);
        if (AudioTakesBitrate(format))
            a.AddRange(["-b:a", $"{Math.Clamp(bitrateKbps > 0 ? bitrateKbps : 192, 32, 320)}k"]);
        a.Add(output);
        return [.. a];
    }

    /// <summary>
    /// 视频截取。快路径（accurate=false）：-ss 输入前 seek + 流复制，秒级完成、无转码损耗，
    /// 切点对齐关键帧（起点精确，终点误差通常 &lt;2s）；accurate=true 时重编码，帧级精确但慢。
    /// </summary>
    public static string[] BuildTrimArgs(string input, string output, double startSec, double? durationSec, bool accurate = false)
    {
        var args = new List<string>();
        if (startSec > 0) args.AddRange(["-ss", startSec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", input]);
        if (durationSec is { } dur && dur > 0)
            args.AddRange(["-t", dur.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        if (accurate)
        {
            args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k"]);
        }
        else
        {
            args.AddRange(["-c", "copy", "-movflags", "+faststart"]);
        }
        args.Add(output);
        return [.. args];
    }

    /// <summary>
    /// 只处理音频滤镜（降噪 afftdn / 音量 volume / 响度 loudnorm），视频流原样复制，速度快。
    /// 音频编码器必须跟着输出容器走：写死 aac 在 .mp3 上直接失败，
    /// 而且报的是 muxer 那句「Exactly one MP3 audio stream is required」，完全看不出根因是编码器。
    /// </summary>
    public static string[] BuildAudioFilterArgs(string input, string output, string audioFilter)
    {
        var f = ExtOf(output);
        List<string> encode = AudioCodecOrNullFor(f) switch
        {
            null => [.. AudioEncodeArgs(f)],                        // mp4/mkv/webm/avi：按视频容器挑原生编码
            "pcm_s16le" or "flac" => ["-c:a", AudioCodecFor(f)],    // 无损容器不吃 -b:a
            var codec => ["-c:a", codec, "-b:a", "160k"],
        };
        return ["-i", input, "-c:v", "copy", "-af", audioFilter, .. encode, output];
    }

    /// <summary>
    /// 录制子进程的全局参数（必须排在 <c>-i</c> 之前，否则 ffmpeg 会把输出文件名当输入去开）。
    /// <c>-progress pipe:1</c> 只为一个目的：让上层知道第一帧真的进了编码器，事件时钟以那一刻为零点。
    /// <c>-stats_period 0.02</c> 是给这个零点定精度——默认 0.5 秒才打一行，光这一项就有半秒误差。
    /// </summary>
    public static string[] BuildRecorderGlobalArgs() =>
        ["-hide_banner", "-y", "-progress", "pipe:1", "-stats_period", "0.02"];

    public static string[] BuildRecordingArgs(string output, RectI screen, int fps = 60, string? micDevice = null,
        bool drawMouse = true)
    {
        var args = new List<string>
        {
            "-f", "gdigrab",
            "-framerate", fps.ToString(),
            "-offset_x", screen.X.ToString(), "-offset_y", screen.Y.ToString(),
            "-video_size", $"{screen.Width}x{screen.Height}",
            // draw_mouse 是 gdigrab 自己的选项，必须排在 -i 之前。挂在 -i desktop 后面时它其实
            // 落到了「下一个输入」的上下文里：只有一个输入时没人接它，静默失效（画面有光标只是因为
            // gdigrab 本来就默认画光标）；加了麦克风后它被塞给 dshow，直接报
            // 「Option draw_mouse not found」，整个录制开不起来（本机实测）。
            // 0 是「这台机器的 GDI 看不见指针」时用的：反正它也不会画，关掉省一次无用的判定，
            // 光标改由成片那一路自己贴（见 CursorLayerComposer）。
            "-draw_mouse", drawMouse ? "1" : "0",
            "-i", "desktop",
        };
        // 麦克风是第二个输入，且必须排在 -i desktop 之后：dshow 打开设备要几百毫秒，
        // 放在前面会让整个录制进程晚起步，事件时钟跟着漂。
        // 显式 map 是为了「有麦克风就收、没有就纯视频」两种情况共用一条命令。
        if (!string.IsNullOrWhiteSpace(micDevice))
        {
            args.AddRange(["-f", "dshow", "-i", $"audio={micDevice}"]);
            args.AddRange(["-map", "0:v", "-map", "1:a", "-c:a", "aac", "-b:a", "160k", "-ar", "48000"]);
        }
        args.AddRange(
        [
            // 这一遍是实时采集，preset 只能是 veryfast（跑不动就丢帧，丢帧比码率难看多了）。
            // 母带是「要被人放大看的那一层」（边框成片静止档就放大 1.16 倍，深推到 1.86 倍），
            // 所以母带这里省的每一比特都会在放大后被看见。判据始终是**一次采集、多路同时编码**
            //（同一帧序列各落一档，再各自对 ffv1 无损参考量 PSNR）：
            // crf 16 → 12：50.84 → 54.31dB（264 帧，同一 6 秒屏录），SSIM 0.99771 → 0.99882，
            // 体积 1308KB → 1712KB（+31%），编码耗时 1.566 → 1.593 秒（+2%）——离掉帧还很远。
            // （先记一条踩过的坑：拿"已压过的母带再压一遍"比两档 crf 是测不出差别的，54.77 vs 54.83，
            //  因为细节在第一遍就丢了；三次独立采集比 PSNR 也不成立，屏幕内容会变，量到的是时间错位。）
            // 4:4:4 母带试过、量过，结论是不值：拿同一次采集编两版母带，走**装机版原样**那条 4K 合成分命令
            //（窗口 1322×800 → 卡片 3068×1856 → 镜头推到 1.3× → crf14 编成 4K → 面积法折回 1080p 显示尺寸），
            // 分平面平均梯度：色度 u/v 1.006/0.473 → **1.060/0.504**（+5%/+7%），亮度 7.37 对 7.36 没动。
            // 为什么之前在简化链上能量到 +31%/+49%：那条链净放大 2.3 倍，母带的色度格子是短板；
            // 真链净放大只有 1.5 倍，而 4K 成片的 4:2:0 色度平面正好是 1920×1080 = 显示尺寸本身，
            // **短板换成了成片这一刀**，母带多出来的那些色度采样在折回 1080p 时被平均掉了。
            // 代价却是实打实的：profile 变 High 4:4:4 Predictive（硬件解码普遍不认，而母带是交给用户的成品）、
            // 体积 +12.5%（本机 1080p60/crf12 实测 3.31 对 2.94 Mbps）。所以留在 4:2:0。
            // -tune zerolatency 不是为了画面不卡，是为了**事件时钟**：录屏以「ffmpeg 报出第一帧」为零点，
            // 而 x264 默认要先把 rc-lookahead + 帧线程攒满才吐第一帧。本机 1080p60/veryfast 实测：
            // 不挂它，第一帧上报时编码器已压了 29 帧、progress 又每 0.5 秒才打一行，零点比母带真正的
            // 第 0 帧晚 1.046 秒 —— 镜头于是比动作早动整整一秒（用户看到的正是"还没点就放大了"）。
            // 挂上它 + `-stats_period 0.02` 之后晚 0.060 秒（3~4 帧）。代价：母带体积涨八成（静态桌面 0.8→1.5MB/10s）。
            "-c:v", "libx264", "-preset", "veryfast", "-tune", "zerolatency", "-crf", "12", "-pix_fmt", "yuv420p",
            "-movflags", "+faststart",
            output,
        ]);
        return [.. args];
    }

    /// <summary>
    /// 从 <c>ffmpeg -f dshow -list_devices true -i dummy</c> 的 stderr 里挑出音频输入设备名。
    /// 那份输出长这样：视频段先报一句「找不到视频设备」，然后 <c>"麦克风 (USB Audio)" (audio)</c>。
    /// 只认 (audio) 结尾的行，且丢掉「Alternative name」那种 @device_ 开头的别名——那是给 -alt_audio 用的，
    /// 当设备名传给 dshow 打不开。
    /// </summary>
    public static List<string> ParseDshowAudioDevices(string ffmpegStderr)
    {
        var found = new List<string>();
        foreach (var raw in ffmpegStderr.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.EndsWith("(audio)", StringComparison.Ordinal)) continue;
            var start = line.IndexOf('"');
            var end = line.LastIndexOf('"');
            if (start < 0 || end <= start) continue;
            var name = line[(start + 1)..end];
            if (name.StartsWith("@device_", StringComparison.OrdinalIgnoreCase)) continue;
            found.Add(name);
        }
        return found;
    }

    /// <summary>
    /// 录屏二次加工：把动态缩放滤镜套上去另存一份。滤镜串必须整条走 -vf，
    /// 随包自带的 ffmpeg nightly 已经不认 -filter_script:v / -filter_complex_script（报 Option not found）。
    /// 有光标层时改用 -filter_complex：贴图和母带是两路输入，-vf 那条简单链塞不下。
    /// <paramref name="durationSec"/> 只在有光标层时起作用，见 <see cref="CursorStage"/> 里那条 -t 的理由。
    /// </summary>
    public static string[] BuildZoomArgs(string input, string output, string zoomFilter,
        ZoomPathPlanner.CursorLayer? cursor = null, int fps = 60, double durationSec = 0)
    {
        var tail = new List<string>
        {
            // 收了麦克风就不能在放大这一遍把声音丢了（原来固定 -an）。
            // 「?」让「母带没有音轨」也走得通——不收声时这条命令和以前一模一样。
            "-map", "0:v", "-map", "0:a?", "-c:a", "copy",
            // 放大就是把压缩痕迹一起放大，这一遍是离线后处理，慢得起。
            // 判据：拿用户自己那条 3541 字符的真实 -vf（12 秒）跑两遍，与同一条滤镜的 -qp 0 无损渲染比 PSNR：
            // medium/crf18 = 47.25dB、0.99691（6.6MB）→ medium/crf14 = 50.68dB、0.99834（9.2MB，+39%），
            // 再往 crf10 只有 54.12dB / 12.4MB（+87%），性价比拐点在 14。
            // 帧率跟着母带（滤镜串自己首尾用 fps= 补成定帧率），成片不该比母带更卡。
            "-c:v", "libx264", "-preset", "medium", "-crf", "14", "-pix_fmt", "yuv420p",
            "-movflags", "+faststart",
            output,
        };
        if (cursor is not { Any: true })
            return ["-i", input, "-vf", zoomFilter, .. tail];
        var (inputs, prefix, pad) = CursorStage(cursor.Value, "[0:v]", 1, fps);
        // -loop 1 的贴图是无限流，overlay 不会替我们收口：本机实测不加 -t 时 6 秒的母带
        // 合出了 16MB 还在长（窗口成片那一路早就踩到过，同一个坑）。时长是已知量，钉死。
        var bound = durationSec > 0
            ? new[] { "-t", durationSec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) }
            : [];
        return ["-i", input, .. inputs, "-filter_complex",
                prefix + $"{pad}{(zoomFilter.Length == 0 ? "null" : zoomFilter)}[vout]",
                "-map", "[vout]", "-map", "0:a?", "-c:a", "copy",
                "-c:v", "libx264", "-preset", "medium", "-crf", "14", "-pix_fmt", "yuv420p",
                .. bound, "-movflags", "+faststart", output];
    }

    /// <summary>
    /// 光标层的贴图输入 + 挂在 <paramref name="basePad"/> 那一路前面的 overlay。只把真用得到的那一路读进来：
    /// 没有可画的轨迹就不去解码那张箭头。全屏/区域挂在母带上，窗口成片挂在拼好边框的画布上
    /// （见 <see cref="BuildMatteZoomArgs"/> 的③，挂在母带上会被圆角遮罩削掉一角）。
    /// 贴在<b>运镜之前</b>是刻意的——箭头和高亮环从此跟内容同一个坐标系，放大多少倍都跟着走，
    /// 不会出现「环在原地、内容已经推近」那种贴纸感。
    /// <b>代价</b>：这两路是 <c>-loop 1</c> 的无限流，graph 不会因为母带放完就收口，
    /// 所以带光标的两条命令都必须给输出加 <c>-t</c>（否则 ffmpeg 一直往磁盘上写）。
    /// </summary>
    private static (string[] Inputs, string Prefix, string Pad) CursorStage(
        ZoomPathPlanner.CursorLayer c, string basePad, int firstNewIdx, int fps)
    {
        var inputs = new List<string>();
        var pad = basePad;
        var prefix = "";
        var idx = firstNewIdx;
        if (c.HasPointer)
        {
            inputs.AddRange(["-loop", "1", "-framerate", fps.ToString(), "-i", c.PointerPng!]);
            prefix += $"{basePad}[{idx}:v]overlay=x='{c.PointerX}':y='{c.PointerY}':format=auto[cp];";
            pad = "[cp]";
            idx++;
        }
        if (c.HasHalo)
        {
            inputs.AddRange(["-loop", "1", "-framerate", fps.ToString(), "-i", c.HaloPng!]);
            prefix += $"{pad}[{idx}:v]overlay=x='{c.HaloX}':y='{c.HaloY}':format=auto"
                      + $":enable='{c.HaloEnable}'[ch];";
            pad = "[ch]";
        }
        return (inputs.ToArray(), prefix, pad);
    }

    /// <summary>
    /// 窗口取景成片的版式：把录到的那块窗口内容居中贴在画布上，四周留出背景。
    /// <paramref name="RenderScale"/> 是「4K 导出」那一档：整张画布按它翻倍（1 = 屏幕真实分辨率，2 = 4K），
    /// 版式比例不变，只是每一格都多一份像素可用。母带尺寸不参与——它始终按屏幕真实分辨率采集。
    /// </summary>
    public readonly record struct FrameLayout(int CanvasW, int CanvasH, int ContentW, int ContentH, int X, int Y,
        double Scale, int RenderScale = 1)
    {
        /// <summary>
        /// 卡片最大放大到 1.6 倍。再往上就是拿采集端的像素硬撑，笔画开始发毛。
        /// </summary>
        private const double MaxUpscale = 1.6;

        /// <summary>
        /// <b>会放大，但留够一圈边</b>。两个方向上的余量不能压太死：
        /// ① 透视挂在卡片自己那一层（见 <see cref="CardW"/>），底板四周那圈阴影得装得下；
        /// ② 镜头推到边角时取景框要能在卡片<b>外</b>那一圈里走，那圈阴影和背景就是"点击还在画面里"的余量
        /// （见 <see cref="ZoomPathPlanner.ViewportX"/>）。
        /// 上一版按 3% 留边，1322×800 的窗口上下各只剩 32px，边框读起来像没留，用户原话
        /// 「这个背景也不好看，好像还不如上一个版本的好看」——7% 是能看见一圈、又不显得卡片太小的位置。
        /// </summary>
        public static FrameLayout Fit(int srcW, int srcH, int canvasW, int canvasH, double marginRatio = 0.07,
            int renderScale = 1)
        {
            if (srcW <= 0 || srcH <= 0 || canvasW <= 0 || canvasH <= 0) return default;
            // 画布翻倍时放大上限要跟着翻倍，否则卡片只占到画面的一半，构图就变了：
            // 1080p 下 1322 宽的窗口是按上下边卡住的（1.16 倍），换成 4K 画布却撞 1.6 上限，
            // 于是卡片从占 80% 宽掉到 55% —— 用户会先看到"窗口变小了"，而不是"更清楚了"。
            canvasW *= renderScale;
            canvasH *= renderScale;
            var availW = Math.Max(16, (int)(canvasW * (1 - 2 * marginRatio)));
            var availH = Math.Max(16, (int)(canvasH * (1 - 2 * marginRatio)));
            var scale = Math.Min(MaxUpscale * renderScale, Math.Min(availW / (double)srcW, availH / (double)srcH));
            var w = Math.Max(16, (int)Math.Round(srcW * scale / 2) * 2);
            var h = Math.Max(16, (int)Math.Round(srcH * scale / 2) * 2);
            return new FrameLayout(canvasW, canvasH, w, h, (canvasW - w) / 2, (canvasH - h) / 2, scale, renderScale);
        }

        /// <summary>
        /// 底板四周给阴影留的那圈边。它同时是"透视那一层比卡片大多少"，所以必须留在卡片
        /// 与画布之间的空档里，否则贴回画布时会出界。上限 88 是阴影最远能铺出去的量
        /// （<c>WindowFrameComposer.DrawShadow</c> 按这一圈边反推半径），再大也只是把卡片推小。
        /// 所以这个上限是「像素」而不是「比例」：4K 画布上按同一比例留，否则阴影会细一半。
        /// </summary>
        public int Pad => Math.Max(4, Math.Min(88 * RenderScale, Math.Min(X, Y)));

        /// <summary>卡片层（含阴影边）的尺寸。<b>透视的四个角点必须以这个为基准</b>。</summary>
        public int CardW => ContentW + 2 * Pad;
        public int CardH => ContentH + 2 * Pad;

        /// <summary>录到的那块窗口里的坐标 → 画布坐标。镜头改成在画布上走以后，关键帧要靠它搬过去。</summary>
        public double ToCanvasX(double x) => X + x * Scale;
        public double ToCanvasY(double y) => Y + y * Scale;

        /// <summary>
        /// 一个关键帧搬到画布上。倍率原样保留：它本来就是「相对当前这一帧画面」的量，
        /// 而镜头看到的画面从窗口换成了贴好边框的画布，多出来的那圈边框就是推近时的余量。
        /// </summary>
        public ZoomPathPlanner.Keyframe OnCanvas(ZoomPathPlanner.Keyframe k) =>
            k with { CenterX = ToCanvasX(k.CenterX), CenterY = ToCanvasY(k.CenterY) };

        /// <summary>
        /// 同一个关键帧搬到<b>卡片层</b>的坐标系里（原点是底板左上角，含 <see cref="Pad"/> 那圈边）。
        /// 透视挂在这一层，它得知道镜头停在卡片的哪个位置，才能算出该往哪一边收。
        /// </summary>
        public ZoomPathPlanner.Keyframe OnCard(ZoomPathPlanner.Keyframe k) =>
            k with { CenterX = k.CenterX * Scale + Pad, CenterY = k.CenterY * Scale + Pad };
    }

    /// <summary>
    /// 窗口内容 → 带背景边框的成片，镜头一个像素都不动（没有可放大的动作时用这条）。
    /// 真正干活的是 <see cref="BuildMatteZoomArgs"/>，这里只是把镜头和透视都换成空。
    /// </summary>
    public static string[] BuildFrameArgs(string input, string backdrop, string plate, string mask, string output,
        FrameLayout layout, int fps, double durationSec) =>
        BuildMatteZoomArgs(input, backdrop, plate, mask, output, layout, "", "", "", fps, durationSec);

    /// <summary>
    /// 「背景钉住不动，卡片这一层自己缩放翻转」，一条命令做完。四路输入：
    /// 0=静止背景（画布尺寸）、1=录到的窗口、2=卡片底板（<b>卡片层</b>尺寸 RGBA：阴影＋边框环，中间透明）、
    /// 3=圆角遮罩（内容尺寸）。
    /// <code>
    /// [1]放大到内容尺寸 → 叠在 [2]底板的透明洞上 = 一张"卡片＋阴影"的图层（比卡片大一圈 Pad）
    ///   → 光标层贴在这一张上（还没翻透视）→ 补定帧率 → 透视（sense=destination：这一层的四个角
    ///     真的转起来，阴影和光标跟着一起转）
    ///   → 补回画布大小、贴在 (X-Pad, Y-Pad) → 镜头（按倍率放大再裁取景框）
    /// [0]背景一动不动 → 把上面那一路叠上去 → 锐化
    /// </code>
    /// 顺序里最要紧的两条：
    /// ① <b>透视在镜头之前、只作用在卡片层</b>。反过来先运镜再对整幅画面做透视，等于让背景替卡片
    ///   一起缩：推到边角时那 8% 的收边没有地方落，直接把边缘内容挤出画面（装机验收里用户原话
    ///   「点击边缘的时候，因为有一定的 3D 缩放，就直接出画了内容」）。
    /// ② <b>透视的角点基准 = 这一层自己的像素尺寸</b>（<see cref="FrameLayout.CardW"/>）。
    ///   <c>perspective</c> 的四个角说的是<b>它所处理的那一帧</b>的四角，写小了就是给整帧加一个
    ///   恒定的缩放：曾经把 1678×1016 的基准写在 1920×1080 的流上，于是 <c>enable</c> 一开画面
    ///   立刻缩掉 13%、一关又弹回来——用户看到的「斜角抽拉的变形」和「返回全屏时抽搐」全是这一下。
    ///   卡片层比卡片只大一圈 Pad，所以基准几乎就是卡片，转起来才是"整块板子在飞"。
    /// ③ <b>光标层挂在 [card0]（卡片域）而不是母带或画布上</b。挂在母带那一层它会被圆角遮罩裁掉：
    ///   实渲核对量到点在窗口左上 (6,6) 时高亮环被削去一角（拟合半径 36.6 对 45.1，圆心偏 (+6.6,+6.6)），
    ///   而这恰恰是用户说的「点击边角完全看不到」那一处。搬到画布 [lay] 能躲开遮罩，但画布那一路
    ///   <b>已经翻过透视了</b>——装机验收 3D 档实测环停在 (500,252)、卡片那个角却在 (690,242)，
    ///   环整整飘了 190px：环说「我点的是这儿」，画面里那角内容在别处，等于用户报的毛病没修好。
    ///   挂在 [card0]（遮罩之后、透视之前）两头都对：它不会被圆角削，而且跟着卡片一起翻，
    ///   环就是贴在卡片上的一个贴纸。卡片四周还留着 Pad 那一圈阴影边，角上的环放得下。
    ///   代价：环会被透视压成椭圆——那正是「它真的在那块板子上」的样子。
    /// 参考片逐帧量下来背景是静止的（同一块背景像素在 t=0.5 与 t=3 完全相同），卡片才是那个会动的图层。
    /// 三个滤镜串都可以给空串，空的那一步原样通过。
    /// 锐化只能挂在最终画面上：卡片那一路全程带 alpha，而 unsharp 不认 yuva，挂在镜头中间会被自动
    /// 插一个格式转换把透明边直接刷成不透明。背景本来就是一张糊图，多它一刀看不出差别。
    /// 透视挂在补帧之后：母带是 gdigrab 出来的准 VFR，perspective 表达式里的 on 得是定帧率下的帧号。
    /// </summary>
    public static string[] BuildMatteZoomArgs(string input, string backdrop, string plate, string mask,
        string output, FrameLayout layout, string cameraFilter, string tiltFilter, string sharpenFilter,
        int fps, double durationSec, ZoomPathPlanner.CursorLayer? cursor = null)
    {
        var (curInputs, curPrefix, curPad) = cursor is { Any: true }
            ? CursorStage(cursor.Value, "[card0]", 4, fps)
            : ([], "", "[card0]");
        return new[]
        {
            "-loop", "1", "-framerate", fps.ToString(), "-i", backdrop,
            "-i", input,
            "-loop", "1", "-framerate", fps.ToString(), "-i", plate,
            "-loop", "1", "-framerate", fps.ToString(), "-i", mask,
        }.Concat(curInputs).Concat(new[]
        {
            "-filter_complex",
            $"[1:v]scale={layout.ContentW}:{layout.ContentH}:flags=lanczos,format=yuv420p[vc];"
            + $"[3:v]format=gray[m];"
            + $"[vc][m]alphamerge[cut];"
            + $"[2:v]format=yuva420p[pl];"
            + $"[pl][cut]overlay={layout.Pad}:{layout.Pad}:shortest=1[card0];"
            + curPrefix
            + $"{curPad}{(tiltFilter.Length == 0 ? "null" : $"fps={fps},{tiltFilter}")}[tiltc];"
            + $"[tiltc]pad={layout.CanvasW}:{layout.CanvasH}:{layout.X - layout.Pad}:{layout.Y - layout.Pad}"
            + ":color=black@0[lay];"
            + $"[lay]{(cameraFilter.Length == 0 ? "null" : cameraFilter)}[camz];"
            + $"[0:v]format=yuv420p[bg];"
            + $"[bg][camz]overlay=0:0:shortest=1{(sharpenFilter.Length == 0 ? "" : "," + sharpenFilter)}[vout]",
            "-map", "[vout]", "-map", "1:a?", "-c:a", "copy",
            // 成片这一遍同样按「放大后还能不能看清」来定档，理由和数字见 BuildZoomArgs 的注释。
            "-c:v", "libx264", "-preset", "medium", "-crf", "14", "-pix_fmt", "yuv420p",
            // 三张 -loop 1 的图是无限流，overlay 的 shortest 在随包这版 ffmpeg 上没能收住口
            // （本机实测：3 秒的母带合出了 128MB 还在长）。时长是已知量，直接钉死输出长度。
            "-t", durationSec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "-movflags", "+faststart",
            output,
        }).ToArray();
    }

    // ================= 规划 =================

    /// <summary>一次镜头规划的产出：关键帧（窗口坐标系）+ 三段滤镜。不贴边框时只有 <see cref="Camera"/>。</summary>
    public readonly record struct FilterPlan(
        List<ZoomPathPlanner.Keyframe> Keys, string Camera, string Tilt, string Sharpen, int Clusters,
        ZoomPathPlanner.CursorLayer? Cursor = null);

    /// <summary>
    /// 把输入事件规划成滤镜串，长度收敛到装得进命令行（Windows 上限 32767）为止。
    /// 动作很密的长录屏超了就砍放大窗口数量重来一遍（ZoomPathPlanner 保留的是最忙的几处），
    /// 而不是整个功能直接放弃——观众看到「该放大的地方放大了」比「一处都没放大」有用得多。
    /// <paramref name="matte"/> 非空 = 窗口成片：镜头改成在贴好边框的<b>画布</b>上走，
    /// 透视单独拆出来挂到<b>卡片自己</b>的坐标系上（背景静止、只有卡片在动，见 <see cref="BuildMatteZoomArgs"/>）。
    /// 事件仍按窗口坐标规划——倍率、簇心这些是「相对录到的那块画面」的量，跟画布多大无关。
    /// <paramref name="renderScale"/> = 4K 导出那一档，只在没有画布可贴的那一路（全屏/区域）用得上：
    /// 镜头改在「整幅放大 N 倍」的坐标系里走，关键帧的像素坐标同倍搬，倍率与构图一个都不动，
    /// 于是取景、透视、锐化全都发生在多一份像素的域里。<b>贴了边框的那一路不用管</b>——
    /// 画布尺寸已经翻倍在 <see cref="FrameLayout"/> 里了，再乘一次就是乘两遍。
    /// 这是唯一的规划入口：录制流程和离线复算都走这里，两边不会有第二套坐标换算。
    /// </summary>
    public static FilterPlan PlanFilters(IReadOnlyList<InputEvent> events, double duration,
        int winW, int winH, int fps, ZoomOptions opt, FrameLayout? matte, ILog? log = null, int renderScale = 1,
        IReadOnlyList<ZoomPathPlanner.PointerPoint>? pointer = null, bool drawPointer = true)
    {
        var cap = opt.MaxClusters;
        // 光标层的表达式和镜头抢同一份命令行预算：一条长轨迹能把整条命令撑爆，
        // 所以把它一起算进下面那个 24000 的门槛，超了就先砍放大窗口数量。
        // 有边框时它要搬到卡片那一层（在运镜和透视之前、圆角遮罩之后，见 BuildMatteZoomArgs 的③）：
        // 那一层的原点比画布早一个 Pad，所以偏移量是 Pad 而不是 X/Y。
        var cursor = BuildCursorLayer(events, pointer, drawPointer,
            matte is { } cm ? cm.Scale : 1, matte?.Pad ?? 0, matte?.Pad ?? 0);
        var cursorLen = (cursor.PointerX?.Length ?? 0) + (cursor.PointerY?.Length ?? 0)
                        + (cursor.HaloX?.Length ?? 0) + (cursor.HaloY?.Length ?? 0)
                        + (cursor.HaloEnable?.Length ?? 0);
        while (true)
        {
            var keys = ZoomPathPlanner.Plan(events, duration, winW, winH, opt with { MaxClusters = cap });
            var (camera, tilt, sharpen) = matte is { } m
                ? (ZoomPathPlanner.BuildCameraFilter(ToCanvas(keys, m), m.CanvasW, m.CanvasH, fps, opt),
                   // 透视的基准是<b>卡片层自己那一帧</b>：这一层比卡片大一圈阴影边，perspective 的四个
                   // 角说的就是这一帧的四角，拿内容尺寸去算会给整帧加一个恒定缩放（见 BuildMatteZoomArgs）。
                   // 收边量按同一个比例放大，否则「8%」收的就不是卡片对边比的 8%。
                   ZoomPathPlanner.BuildTiltFilter(ToCard(keys, m), m.CardW, m.CardH, fps,
                       opt with { TiltPx = Math.Round(opt.TiltPx * m.Scale) }, destination: true),
                   ZoomPathPlanner.BuildSharpenFilter(ToCanvas(keys, m),
                       opt with { SharpenRenderScale = m.RenderScale }))
                // 倾角的单位是「画面高度的像素」，而设置给的是百分比：画布翻倍后分母跟着翻，
                // 收边比例会自己掉一半，所以这个量也按同一倍率放大（母带那一档乘 1，等于不变）。
                : (ZoomPathPlanner.BuildZoomFilter(ToRender(keys, renderScale),
                       winW * renderScale, winH * renderScale, fps,
                       opt with { TiltPx = Math.Round(opt.TiltPx * renderScale), SharpenRenderScale = renderScale }),
                   "", "");
            var len = camera.Length + tilt.Length + sharpen.Length + cursorLen;
            if (len <= 24000 || cap <= 2)
            {
                if (len > 24000) log?.Warn($"缩放滤镜仍长 {len} 字符");
                else if (cap < opt.MaxClusters) log?.Info($"放大窗口按命令行长度收敛到 {cap} 个（{len} 字符）");
                // 砍到最少窗口还是塞不下，就再扔连续指针：高亮环是「这里点了一下」的硬信息，
                // 轨迹只是好看，两者不该同生同死。
                var final = len <= 24000 || !cursor.HasPointer
                    ? cursor
                    : cursor with { PointerX = null, PointerY = null };
                if (final.PointerX is null && cursor.PointerX is not null)
                    log?.Info($"指针轨迹 {cursorLen} 字符放不下，这一遍只贴点击高亮");
                return new FilterPlan(keys, camera, tilt, sharpen, cap, final);
            }
            cap /= 2;
        }
    }

    /// <summary>
    /// 光标层的表达式：每次点击一个高亮环，外加（GDI 画不出指针的那台机器上）一条连续的指针轨迹。
    /// 轨迹剪枝到 3px 容差，仍超过 180 个折点就不要连续指针——那条路要走的路径太碎，
    /// 表达式会把命令行吃掉，而观众只需要知道手在哪儿点。
    /// <paramref name="scale"/>/<paramref name="offX"/> 把母带像素搬到表达式所在的那一层：
    /// 窗口成片时是<b>卡片那一层</b>（遮罩之后、透视之前，见 <see cref="BuildMatteZoomArgs"/> 的③）。
    /// </summary>
    private static ZoomPathPlanner.CursorLayer BuildCursorLayer(IReadOnlyList<InputEvent> events,
        IReadOnlyList<ZoomPathPlanner.PointerPoint>? track, bool drawPointer,
        double scale, double offX, double offY)
    {
        var baseLayer = new ZoomPathPlanner.CursorLayer(null, null, null, null, null);
        if (drawPointer && track is { Count: > 1 })
        {
            var sprite = CursorLayerComposer.Pointer;
            baseLayer = ZoomPathPlanner.BuildPointerLayer(track, sprite.HotX, sprite.HotY, baseLayer,
                    scale: scale, offX: offX, offY: offY)
                        ?? baseLayer;
        }
        return ZoomPathPlanner.BuildHaloLayer(ZoomPathPlanner.ClickPoints(events),
            CursorLayerComposer.HaloRadius, baseLayer: baseLayer, scale: scale, offX: offX, offY: offY);
    }

    /// <summary>关键帧列表整体搬到画布上。</summary>
    private static List<ZoomPathPlanner.Keyframe> ToCanvas(
        List<ZoomPathPlanner.Keyframe> keys, FrameLayout m) => keys.ConvertAll(m.OnCanvas);

    /// <summary>关键帧列表整体搬到卡片自己的坐标系上（透视要看的是「镜头停在窗口的哪儿」）。</summary>
    private static List<ZoomPathPlanner.Keyframe> ToCard(
        List<ZoomPathPlanner.Keyframe> keys, FrameLayout m) => keys.ConvertAll(m.OnCard);

    /// <summary>
    /// 关键帧列表整体搬到渲染坐标系（4K 导出：像素坐标翻倍，倍率不动——它是相对当前画面的量）。
    /// </summary>
    private static List<ZoomPathPlanner.Keyframe> ToRender(
        List<ZoomPathPlanner.Keyframe> keys, int renderScale) =>
        renderScale == 1 ? keys
            : keys.ConvertAll(k => k with { CenterX = k.CenterX * renderScale, CenterY = k.CenterY * renderScale });

    // ================= 执行 =================

    /// <summary>
    /// 枚举 dshow 的音频输入设备名（麦克风选择用）。
    /// 这条命令的有用信息全在 stderr，而且它一定以非 0 退出（因为 "dummy" 不是真设备），所以不看退出码。
    /// </summary>
    public List<string> ListAudioDevices()
    {
        var exe = Detect();
        if (exe is null) return [];
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                // ffmpeg 重定向到管道时吐的是 UTF-8。不设这项，.NET 会按系统 ANSI(936) 解，
                // 「麦克风」就变成「妤癸箑」，再传给 ffmpeg 就成了对不上的设备名（I/O error）。
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { "-hide_banner", "-nostdin", "-f", "dshow", "-list_devices", "true", "-i", "dummy" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return [];
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return ParseDshowAudioDevices(err);
        }
        catch (Exception ex)
        {
            _log.Debug($"枚举音频设备失败: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// 验收判据要读「真正跑过的那一条滤镜链」，而不是在仓库里照原样重拼一遍。日志里的命令行只留
    /// 前 12 个参数（用户的诊断文档不该被两三万字符的表达式灌满），而窗口档的 <c>-vf</c> 恰好排在
    /// 那之后，抠不出来。所以只有设了 <c>QIANG_DUMP_VF</c> 的验收环境才把原串一次一行落到该目录：
    /// <c>tools/tilt-smoothness.py</c> 按它逐帧求值，判 3D 档还抽不抽搐。
    /// </summary>
    private static void DumpFilterChain(IReadOnlyList<string> args)
    {
        var dir = Environment.GetEnvironmentVariable("QIANG_DUMP_VF");
        if (string.IsNullOrEmpty(dir)) return;
        var i = 0;
        while (i < args.Count && args[i] != "-vf" && args[i] != "-filter_complex") i++;
        if (i == args.Count) return;
        Directory.CreateDirectory(dir);
        File.AppendAllText(Path.Combine(dir, "vf.log"), args[i + 1] + "\n");
    }

    /// <summary>运行一次 ffmpeg。解析 time= 输出进度。返回 stderr 尾部用于错误提示。</summary>
    public async Task<(bool ok, string stderrTail)> RunAsync(
        string[] args, double? totalSeconds, IProgress<ToolProgress>? progress, CancellationToken ct, bool enableStdin = false)
    {
        var exe = Detect() ?? throw new InvalidOperationException("没有检测到 FFmpeg，请先在设置中配置 FFmpeg 路径。");
        var all = new List<string> { "-hide_banner", "-y" };
        if (!enableStdin) all.Add("-nostdin");
        all.AddRange(args);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = enableStdin,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in all) psi.ArgumentList.Add(a);

        _log.Info($"ffmpeg {string.Join(' ', args.Take(12))}...");
        DumpFilterChain(args);
        using var p = new Process { StartInfo = psi };
        p.Start();

        var errTail = new StringBuilder();
        _ = Task.Run(async () =>
        {
            try
            {
                while (await p.StandardError.ReadLineAsync(ct) is { } line)
                {
                    if (errTail.Length > 4000) errTail.Remove(0, 2000);
                    errTail.AppendLine(line);
                    var m = TimeRx().Match(line);
                    if (m.Success && totalSeconds is { } total && total > 0)
                    {
                        var sec = TimeSpan.Parse(m.Groups[1].Value).TotalSeconds;
                        progress?.Report(new ToolProgress { Percent = Math.Clamp(sec / total * 100, 0, 100), Message = $"已处理 {TimeSpan.FromSeconds(sec):mm\\:ss} / {TimeSpan.FromSeconds(total):mm\\:ss}" });
                    }
                }
            }
            catch { /* 取消或退出 */ }
        });

        try
        {
            await p.WaitForExitAsync(ct);
        }
        finally
        {
            if (!p.HasExited)
            {
                try
                {
                    p.Kill(true);
                    p.WaitForExit(5000); // 等到真死透：否则下面读 ExitCode/输出文件时进程还在写
                }
                catch { }
            }
        }

        var tail = errTail.ToString();
        if (p.ExitCode == 0) return (true, "");
        _log.Error($"ffmpeg 退出码 {p.ExitCode}: {tail}");
        return (false, tail.Length > 600 ? tail[^600..] : tail);
    }

    [GeneratedRegex(@"time=(\d+:\d+:\d+\.\d+)")]
    private static partial Regex TimeRx();
}

/// <summary>FFmpeg gdigrab 录屏，实现 IRecorder。</summary>
public sealed class FFmpegRecorder : IRecorder, IDisposable
{
    private const int DefaultFps = 60;

    private readonly FFmpegService _ffmpeg;
    private readonly Func<RectI> _screenRect;
    private readonly ILog _log;
    private readonly AppSettings? _settings;
    private readonly IRecordingChrome? _chrome;
    private Process? _proc;
    private string? _file;
    private string? _lastFile;
    private RectI _rect;
    private RectI _canvas;
    private InputEventSampler? _sampler;
    private readonly List<string> _stderrTail = new();

    public FFmpegRecorder(FFmpegService ffmpeg, Func<RectI> screenRect, ILog log, AppSettings? settings = null,
        IRecordingChrome? chrome = null)
    {
        _ffmpeg = ffmpeg;
        _screenRect = screenRect;
        _log = log;
        _settings = settings;
        _chrome = chrome;
    }

    public bool IsRecording => _proc is { HasExited: false };
    public string? CurrentFile => _file;
    public string? LastZoomFile { get; private set; }
    /// <summary>带背景边框的那一份出在哪里。缩放那一步会顺手把它贴出来，所以只有这里知道它存不存在。</summary>
    private string? _framedFile;
    public bool ZoomPending => _pending is not null;

    /// <summary>当前（或最近一次）录制的取景参数。停止之后还要靠它判断出不出带边框的成片。</summary>
    public RecordOptions Options => _options;
    private RecordOptions _options = new();

    private (string Input, IReadOnlyList<InputEvent> Events, double Duration,
        IReadOnlyList<ZoomPathPlanner.PointerPoint> Track, bool DrawPointer)? _pending;

    /// <summary>这一趟要不要由我们自己在成片里画指针（gdigrab 画不出来的那台机器上是 1）。</summary>
    private bool _composePointer;

    /// <summary>动态缩放开关跟着设置走，用户在设置里改了不用重启。</summary>
    private bool ZoomEnabled => _settings?.RecordingZoom ?? true;

    /// <summary>采集与成片的帧率，同样实时读设置（改了下一条就生效）。24~60 之间，屏幕本来 60Hz，再高就是假帧。</summary>
    private int Fps => Math.Clamp(_settings?.RecordingFps ?? DefaultFps, 24, 60);

    /// <summary>
    /// 录完之后那两遍离线加工（<c>_缩放</c> / <c>_成片</c>）的渲染倍率：开了 4K 导出就是 2，否则 1。
    /// <b>母带不参与</b>——4K 采集实测否掉了（糊的是色度密度，见 HANDOFF 3.50），而这一遍是离线重压，
    /// 画布翻倍等于同样的构图多出 4 倍的色度采样，锐化也跟着挪到多一份像素的域里做。
    /// </summary>
    private int RenderScale => (_settings?.RecordingExport4K ?? false) ? 2 : 1;

    /// <summary>
    /// 录屏落盘目录：设置里可以改到别处，留空走默认的「视频\QiangAssistant」。
    /// 目录建不出来（选了只读位置、U 盘拔了、路径打错）就退回默认目录并记一行——
    /// 用户已经点了开始录制，这时候抛异常等于把他的屏幕内容丢掉。
    /// </summary>
    private string RecordingsDir()
    {
        var custom = _settings?.RecordingOutputDir;
        if (string.IsNullOrWhiteSpace(custom)) return Paths.RecordingsDir;
        try
        {
            Directory.CreateDirectory(custom);
            return custom;
        }
        catch (Exception ex)
        {
            _log.Info($"录屏目录不可用，已退回默认目录：{custom}（{ex.GetType().Name}）");
            return Paths.RecordingsDir;
        }
    }

    public string Start(RecordOptions options)
    {
        if (IsRecording) return _file!;
        if (!_ffmpeg.IsAvailable) throw new InvalidOperationException("没有检测到 FFmpeg，无法录屏。请在设置中配置 FFmpeg。");
        _options = options;
        _file = Path.Combine(RecordingsDir(), $"录屏_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        LastZoomFile = null;
        _framedFile = null;
        _pending = null;
        lock (_stderrTail) _stderrTail.Clear();
        _canvas = _screenRect();
        _rect = options.Rect.IsEmpty ? _canvas : options.Rect;
        var mic = options.Microphone ? ResolveMic(options.MicDevice) : null;
        // 先藏桌面再开进程：反过来就会把"任务栏消失"那一下录进开头几帧。
        _chrome?.Apply(options.HideDesktopIcons, options.HideTaskbar);
        var psi = new ProcessStartInfo
        {
            FileName = _ffmpeg.Detect()!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        // gdigrab 的 -draw_mouse 在 paint_mouse_pointer() 第一行就判 GetCursorInfo().flags，
        // 本机恒为 0（指针由 DWM 合成，GDI 那份状态看不见它），于是母带里一个光标像素都没有——
        // 「点了边角却完全录不到点击」就是这么来的。GDI 真能画光标的机器维持原样，不贴自己的箭头，
        // 免得屏幕上出现两个光标；高亮环两种情况都贴，它标的是「这一下点在哪」，不是光标本身。
        _composePointer = !CursorLayerComposer.GdiWillDrawPointer();
        foreach (var a in FFmpegService.BuildRecorderGlobalArgs()
                     .Concat(FFmpegService.BuildRecordingArgs(_file, _rect, Fps, mic,
                         drawMouse: !_composePointer)))
            psi.ArgumentList.Add(a);
        // 采样器要在进程起来之前就位，否则会漏掉启动窗口里的动作。
        var sampler = ZoomEnabled ? new InputEventSampler(_rect.X, _rect.Y) : null;
        _sampler = sampler;
        try
        {
            _proc = Process.Start(psi);
        }
        catch
        {
            // ffmpeg 起不来（设备被占、路径变了）时桌面还停在"已隐藏"的状态，必须立刻还原。
            _chrome?.Restore();
            throw;
        }
        // 持续排空 stdout/stderr：防 ffmpeg 输出缓冲写满卡死，也避免继承管道挂住调用方
        var proc = _proc;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await proc!.StandardError.ReadLineAsync() is { } line)
                {
                    // 只留尾部几十行：ffmpeg 一跑起来每秒几十行，全存下来没意义。
                    lock (_stderrTail)
                    {
                        _stderrTail.Add(line);
                        if (_stderrTail.Count > 80) _stderrTail.RemoveAt(0);
                    }
                }
            }
            catch { /* 进程退出 */ }
        });
        _ = Task.Run(async () =>
        {
            try
            {
                while (await proc!.StandardOutput.ReadLineAsync() is { } l)
                    if (sampler is not null && IsFirstFrameLine(l)) sampler.MarkZero();
            }
            catch { /* 进程退出 */ }
        });
        _log.Info($"开始录屏: {_file}（{_options.ModeKey} {_rect.Width}x{_rect.Height}"
                  + (mic is null ? "" : $"，麦克风：{mic}") + "）");
        return _file;
    }

    /// <summary>
    /// 选一个能用的 dshow 麦克风名。指定过的名字在当前设备列表里找不到就退回第一个并记一行——
    /// 用户拔了耳机换内置麦克风，不该因此录不成。一个设备都没有时返回 null（等于不收声）并说清楚。
    /// </summary>
    private string? ResolveMic(string? wanted)
    {
        var devices = _ffmpeg.ListAudioDevices();
        if (devices.Count == 0)
        {
            _log.Warn("勾选了收声但没枚举到任何音频输入设备，本次只录画面");
            return null;
        }
        if (!string.IsNullOrWhiteSpace(wanted))
        {
            var hit = devices.Find(d => string.Equals(d, wanted, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
            _log.Info($"指定的麦克风「{wanted}」当前不在，改用「{devices[0]}」");
        }
        return devices[0];
    }

    /// <summary>progress 里的 <c>frame=   1</c> 那种行，且帧号已经不是 0。</summary>
    private static bool IsFirstFrameLine(string line) =>
        line.StartsWith("frame=", StringComparison.Ordinal)
        && int.TryParse(line.AsSpan(6).Trim(), out var n) && n >= 1;

    public string Stop()
    {
        if (_proc is null) throw new InvalidOperationException("当前没有在录屏。");
        var file = _file!;
        var sampler = _sampler;
        _sampler = null;
        try
        {
            // ffmpeg 已经自己退出时（多半是设备打不开），这根管道一写就抛「管道正在被关闭」——
            // 那句话既不是原因也不该给用户看，真正的原因在 stderr 尾巴里，下面统一补判。
            try
            {
                _proc.StandardInput.WriteLine('q');
                _proc.StandardInput.Flush();
            }
            catch (Exception ex) { _log.Debug($"通知 ffmpeg 收尾失败（进程大概已退出）: {ex.Message}"); }
            if (!_proc.WaitForExit(6000))
            {
                _proc.Kill(true);
                _log.Warn("录屏进程未响应 q，已强制结束");
            }
        }
        finally
        {
            _proc.Dispose();
            _proc = null;
            _file = null;
            // 反过来（先还原再退出）会把"任务栏弹回来"那一下留在最后几帧里。
            _chrome?.Restore();
        }
        if (!File.Exists(file) || new FileInfo(file).Length < 1024)
        {
            if (File.Exists(file)) { try { File.Delete(file); } catch { } }
            throw new InvalidOperationException(EmptyRecordingHint());
        }
        _lastFile = file;
        if (sampler is not null)
        {
            var (events, track) = sampler.Finish();
            var duration = sampler.ElapsedSeconds;
            sampler.Dispose();
            if (events.Count > 0) _pending = (file, events, duration, track, _composePointer);
        }
        _log.Info($"停止录屏: {file}");
        return file;
    }

    /// <summary>
    /// 一帧没录到时的说法。ffmpeg 真正的报错在 stderr 里，但那些是英文的一行输入输出错误，
    /// 直接甩给用户等于没解释，所以挑出最能定位问题的那条，再补一句下一步怎么办。
    /// </summary>
    private string EmptyRecordingHint()
    {
        string[] tail;
        lock (_stderrTail) tail = _stderrTail.ToArray();
        var found = tail.LastOrDefault(l =>
            l.Contains("Could not", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("Error opening", StringComparison.OrdinalIgnoreCase));
        var why = found is null ? "" : StripLogPrefix(found);
        if (found is not null) _log.Warn($"录屏进程报错: {why}\n" + string.Join("\n", tail));
        // 编码器拒收参数时报的是 "Could not open encoder"，这时候让用户去查 FFmpeg 路径是引到死路。
        var next = found is not null && found.Contains("encoder", StringComparison.OrdinalIgnoreCase)
            ? " 采集尺寸没被编码器接受（宽高必须是偶数），换一块正常大小的区域再录。"
            : _options.Microphone
                ? " 请取消勾选「收麦克风声音」再录一次。"
                : " 请到设置里确认 FFmpeg 路径可用。";
        return (why.Length == 0 ? "录屏没能开始：ffmpeg 一帧都没采到。" : $"录屏没能开始：{why}。") + next;
    }

    /// <summary>ffmpeg 每行前面都挂着 "[in#1 @ 000002...] "，对用户是纯噪音。</summary>
    private static string StripLogPrefix(string line)
    {
        var t = line.Trim();
        if (!t.StartsWith('[')) return t;
        var close = t.IndexOf(']');
        return close > 0 ? t[(close + 1)..].Trim() : t;
    }

    /// <summary>
    /// 把录制期间的点击/打字/框选变成「微微放大」，另存一份 _缩放.mp4；原片一个字都不动。
    /// 窗口取景时这一步顺手把背景边框也贴上、直接出 _成片.mp4：边框必须在运镜<b>之前</b>贴好，
    /// 镜头推到边角时那一点余量才落在背景上，而不是把内容挤出画面（见 <see cref="PrepareMatte"/>）。
    /// 返回 null 表示没有可放大的动作或转码失败（失败只记日志，不影响原片交付）。
    /// </summary>
    public Task<string?> BuildZoomAsync(IProgress<ToolProgress>? progress, CancellationToken ct) =>
        BuildZoomAsync(progress, ct, null);

    private async Task<string?> BuildZoomAsync(IProgress<ToolProgress>? progress, CancellationToken ct,
        FinalizeSnapshot? snap)
    {
        // 后台合成只读快照；前台调用（工具同步路径）维持原样读实例字段。
        var pending = snap?.Pending ?? _pending;
        if (snap is null) _pending = null;
        if (pending is null) return null;
        var (input, events, duration, track, drawPointer) = pending.Value;
        if (!File.Exists(input)) return null;

        var rect = snap?.Rect ?? _rect;
        var matte = PrepareMatte(snap);
        var opt = ZoomOptions.FromSettings(_settings, rect.Width, rect.Height);
        var plan = PlanToFit(events, duration, opt, matte?.Layout, track, drawPointer, rect);
        var filterLen = plan.Camera.Length + plan.Tilt.Length + plan.Sharpen.Length
                        + (plan.Cursor?.ExprLength ?? 0);
        if (plan.Keys.Count < 2 || filterLen > 24000)
        {
            if (plan.Keys.Count >= 2) _log.Warn($"缩放滤镜过长（{filterLen} 字符），放弃动态缩放");
            DeleteMatte(matte);
            return null;
        }

        var framed = matte is not null;
        var output = Path.ChangeExtension(input, null) + (framed ? "_成片.mp4" : "_缩放.mp4");
        // 两条链路都要按<b>母带真实长度</b>钉死输出：贴了边框有三张无限流图，带光标层又多了两路，
        // overlay 不会自己收口（本机实测：3 秒的窗口录制合出了 128MB 还在长）。
        // 采样器算出来的 duration 只当兜底——它是从「出第一帧」开始计的，和容器里的长度不是一回事。
        var cap = _ffmpeg.GetDuration(input) ?? duration;
        // 两张贴图只在合成这一刻被 ffmpeg 读，出片即删，和背景那三张 PNG 同一个待遇。
        var (cursor, pngs) = PrepareCursor(plan.Cursor);
        bool ok;
        string err;
        try
        {
            var args = framed
                ? FFmpegService.BuildMatteZoomArgs(input, matte!.Value.Backdrop, matte.Value.Plate, matte.Value.Mask,
                    output, matte.Value.Layout, plan.Camera, plan.Tilt, plan.Sharpen, Fps, cap, cursor)
                : FFmpegService.BuildZoomArgs(input, output, plan.Camera, cursor, Fps, cap);
            (ok, err) = await _ffmpeg.RunAsync(args, cap, progress, ct);
        }
        finally
        {
            foreach (var p in pngs)
            {
                try { File.Delete(p); } catch { }
            }
        }
        if (!ok || !File.Exists(output) || new FileInfo(output).Length < 1024)
        {
            _log.Warn($"动态缩放失败: {err}");
            try { if (File.Exists(output)) File.Delete(output); } catch { }
            return null;
        }
        if (framed) _framedFile = output;
        else LastZoomFile = output;
        // 关键帧数 + 倍率 + 2D/3D + 滤镜长度 + 渲染倍率：出问题时第一条要看的就是这几样（验收也读这行）。
        var room = matte is { } mt
            ? $"，窗口 {rect.Width}x{rect.Height} 放大成 {mt.Layout.ContentW}x{mt.Layout.ContentH}"
              + $"（{mt.Layout.Scale:0.##} 倍）贴在 {mt.Layout.CanvasW}x{mt.Layout.CanvasH} 上，"
              + $"左右各余 {mt.Layout.X}px、上下各余 {mt.Layout.Y}px"
            : $"，{rect.Width * RenderScale}x{rect.Height * RenderScale}";
        _log.Info($"动态缩放: {output}（{plan.Keys.Count} 个关键帧，{opt.MaxZoom:0.##} 倍，"
                  + $"{(opt.TiltPx > 0 ? "3D" : "2D")}，提前 {opt.LeadSec:0.##}s，"
                  + $"渲染 {RenderScale}x{RenderScale}，光标 {CursorState(plan.Cursor)}"
                  + $"，滤镜 {plan.Camera.Length}+{plan.Tilt.Length}+{plan.Sharpen.Length} 字符{room}）");
        return output;
    }

    /// <summary>这一遍到底贴了什么：GDI 能画指针时只贴高亮环，画不出时才有轨迹。验收按这行判。</summary>
    private static string CursorState(ZoomPathPlanner.CursorLayer? c)
    {
        if (c is null) return "无";
        var v = c.Value;
        return (v.HasPointer, v.HasHalo) switch
        {
            (true, true) => "指针+高亮",
            (true, false) => "仅指针",
            (false, true) => "仅高亮",
            _ => "无",
        };
    }

    /// <summary>按本次录制的坐标系调 <see cref="FFmpegService.PlanFilters"/>（唯一的规划入口，不在这里做第二套换算）。</summary>
    private FFmpegService.FilterPlan PlanToFit(IReadOnlyList<InputEvent> events, double duration, ZoomOptions opt,
        FFmpegService.FrameLayout? matte, IReadOnlyList<ZoomPathPlanner.PointerPoint>? track, bool drawPointer,
        RectI rect) =>
        FFmpegService.PlanFilters(events, duration, rect.Width, rect.Height, Fps, opt, matte, _log, RenderScale,
            track, drawPointer);

    /// <summary>
    /// 光标层要真贴图才有两张 PNG：生成到临时目录，返回带上文件路径的层和待删清单。
    /// 生成失败（拿不到 WPF 渲染、写盘被拒）就退成 null——镜头照旧，只是这一遍不画光标，
    /// 不值得为此放弃整条动态缩放。
    /// </summary>
    private (ZoomPathPlanner.CursorLayer? Plan, List<string> Files) PrepareCursor(
        ZoomPathPlanner.CursorLayer? plan)
    {
        if (plan is null) return (null, []);
        var layer = plan.Value;
        if (!layer.HasPointer && !layer.HasHalo) return (null, []);
        var files = new List<string>();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var layered = layer;
        if (layer.HasPointer)
        {
            var p = Path.Combine(Path.GetTempPath(), $"qiang-cursor-{stamp}.png");
            files.Add(p);
            layered = layered with { PointerPng = p };
        }
        if (layer.HasHalo)
        {
            var p = Path.Combine(Path.GetTempPath(), $"qiang-halo-{stamp}.png");
            files.Add(p);
            layered = layered with { HaloPng = p };
        }
        if (!CursorLayerComposer.TryBuild(layered.PointerPng, layered.HaloPng, _log))
        {
            foreach (var f in files) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
            return (null, []);
        }
        return (layered, files);
    }

    /// <summary>
    /// 这条要不要贴背景边框、贴成什么样：算好版式，把三张静止 PNG（背景、卡片底板、圆角遮罩）
    /// 生成到临时目录。null = 不贴（全屏/区域取景、设置里选了「不出成片」、素材生成失败）。
    /// 背景模糊一次算完，ffmpeg 那边零成本，所以每次出片现生成也不贵，用完即删。
    /// </summary>
    private (string Backdrop, string Plate, string Mask, FFmpegService.FrameLayout Layout)? PrepareMatte(
        FinalizeSnapshot? snap = null)
    {
        var options = snap?.Options ?? _options;
        if (!options.WantsFramedOutput) return null;
        if ((_settings?.RecordingFrameStyle ?? "blur") == "none") return null;
        var master = snap?.Master ?? _lastFile;
        if (master is null || !File.Exists(master)) return null;
        var rect = snap?.Rect ?? _rect;
        var canvas = snap?.Canvas ?? _canvas;
        // 传的是<b>屏幕真实尺寸</b>；4K 导出那一路由 Fit 把画布整幅翻倍，版式比例不变。
        var layout = FFmpegService.FrameLayout.Fit(rect.Width, rect.Height, canvas.Width, canvas.Height,
            renderScale: RenderScale);
        if (layout.ContentW <= 0 || layout.ContentH <= 0) return null;
        Directory.CreateDirectory(Paths.TempDir);
        var stamp = Path.GetFileNameWithoutExtension(master);
        var backdrop = Path.Combine(Paths.TempDir, $"frame-bg-{stamp}.png");
        var plate = Path.Combine(Paths.TempDir, $"frame-plate-{stamp}.png");
        var mask = Path.Combine(Paths.TempDir, $"frame-mask-{stamp}.png");
        if (!WindowFrameComposer.TryBuild(backdrop, plate, mask, _settings?.RecordingFrameStyle ?? "blur",
            layout, _log))
            return null;
        return (backdrop, plate, mask, layout);
    }

    private static void DeleteMatte((string Backdrop, string Plate, string Mask, FFmpegService.FrameLayout Layout)? matte)
    {
        if (matte is null) return;
        foreach (var p in new[] { matte.Value.Backdrop, matte.Value.Plate, matte.Value.Mask })
            try { if (File.Exists(p)) File.Delete(p); } catch { }
    }

    /// <summary>
    /// 窗口取景时另存一份「贴在背景上、带圆角边框阴影」的成片。
    /// 有动态缩放时这一步已经在 <see cref="BuildZoomAsync"/> 里顺手做完了（边框得先贴，镜头才有余量），
    /// 这里直接交出那一份；没有可放大的动作时才在这里单独合成一遍。
    /// 母带保持纯窗口画面，这样换了边框样式还能重出，不必重录。
    /// </summary>
    public Task<string?> BuildFramedAsync(IProgress<ToolProgress>? progress, CancellationToken ct) =>
        BuildFramedAsync(progress, ct, null);

    private async Task<string?> BuildFramedAsync(IProgress<ToolProgress>? progress, CancellationToken ct,
        FinalizeSnapshot? snap)
    {
        // 后台路径用快照：不查 _framedFile 缓存（那是上一次的），母带/取景也只读快照。
        if (snap is null && _framedFile is { } done && File.Exists(done)) return done;
        var master = snap?.Master ?? _lastFile;
        if (master is null || !File.Exists(master)) return null;
        var matte = PrepareMatte(snap);
        if (matte is null) return null;
        // 无限流的背景图必须有长度收口；探不到宁可不出成片，也不能让 ffmpeg 一直往磁盘上写。
        var duration = _ffmpeg.GetDuration(master) ?? 0;
        if (duration <= 0)
        {
            _log.Warn("背景边框成片跳过：读不到母带时长");
            DeleteMatte(matte);
            return null;
        }
        var output = Path.ChangeExtension(master, null) + "_成片.mp4";
        try
        {
            progress?.Report(new ToolProgress { Percent = 60, Message = "正在合成带背景边框的成片…" });
            var (ok, err) = await _ffmpeg.RunAsync(FFmpegService.BuildFrameArgs(master, matte.Value.Backdrop,
                matte.Value.Plate, matte.Value.Mask, output, matte.Value.Layout, Fps, duration),
                duration, progress, ct);
            if (!ok || !File.Exists(output) || new FileInfo(output).Length < 1024)
            {
                _log.Warn($"背景边框成片失败: {err}");
                try { if (File.Exists(output)) File.Delete(output); } catch { }
                return null;
            }
            _framedFile = output;
            var l = matte.Value.Layout;
            var rect = snap?.Rect ?? _rect;
            _log.Info($"背景边框成片: {output}（{_settings?.RecordingFrameStyle ?? "blur"}，"
                      + $"{rect.Width}x{rect.Height} 贴在 {l.CanvasW}x{l.CanvasH}）");
            return output;
        }
        finally
        {
            DeleteMatte(matte);
        }
    }

    /// <summary>
    /// 一次后台合成所需的全部状态。Stop() 之后立刻抓快照，整个合成链路只读它，
    /// 于是用户紧接着再录一段（Start 改实例字段）也不会串进来。
    /// </summary>
    private sealed record FinalizeSnapshot(
        (string Input, IReadOnlyList<InputEvent> Events, double Duration,
         IReadOnlyList<ZoomPathPlanner.PointerPoint> Track, bool DrawPointer)? Pending,
        RectI Rect, RectI Canvas, RecordOptions Options, string? Master);

    /// <summary>
    /// 停止录屏后立即调用：母带已经落盘，缩放版/成片版的整段重压改在后台跑，不再挡着用户拿文件。
    /// 先抓快照再清空 _pending——否则紧接着的 Start() 会把状态覆盖掉，后台任务就找不到素材。
    /// 用独立的 CTS（不看工具的看门狗），完成后回调通知 UI 追加一颗「增强版已生成」的气泡。
    /// </summary>
    public bool BeginBackgroundFinalize(Action<string, IReadOnlyList<string>>? onDone)
    {
        var pending = _pending;
        _pending = null;
        var snap = new FinalizeSnapshot(pending, _rect, _canvas, _options, _lastFile);
        bool wantsZoom = pending is not null;
        bool wantsFramed = snap.Options.WantsFramedOutput && (_settings?.RecordingFrameStyle ?? "blur") != "none";
        if (!wantsZoom && !wantsFramed) return false;

        _ = Task.Run(async () =>
        {
            var outputs = new List<string>();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            try
            {
                string? zoom = null, framed = null;
                if (wantsZoom) zoom = await BuildZoomAsync(null, cts.Token, snap);
                if (wantsFramed) framed = await BuildFramedAsync(null, cts.Token, snap);
                foreach (var f in new[] { zoom, framed })
                    if (f is not null && !outputs.Contains(f)) outputs.Add(f);
                var text = framed is not null && framed == zoom
                    ? "录屏成片（含动态缩放）已生成。"
                    : outputs.Count > 1
                        ? "录屏的缩放版与成片已生成。"
                        : outputs.Count == 1 ? "录屏增强版已生成。" : "";
                if (text.Length > 0) onDone?.Invoke(text, outputs);
            }
            catch (OperationCanceledException) { _log.Warn("后台合成录屏增强版超时，母带不受影响。"); }
            catch (Exception ex) { _log.Error("后台合成录屏增强版失败", ex); }
        });
        return true;
    }

    public void Dispose()
    {
        if (IsRecording) try { Stop(); } catch { }
        _chrome?.Restore();
        _sampler?.Dispose();
        _sampler = null;
        _pending = null;
        _proc?.Dispose();
    }
}
