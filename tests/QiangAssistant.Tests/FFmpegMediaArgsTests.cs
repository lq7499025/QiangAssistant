using QiangAssistant.Core;
using QiangAssistant.Tools.Media;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 阶段 2 的 ffmpeg 命令构建：全部是纯函数，这里锁住「转义、码率换算、滤镜表达式」这些一旦写错就静默出坏成品的地方。
/// </summary>
public class FFmpegMediaArgsTests
{
    private static string Join(string[] args) => string.Join(' ', args);

    [Theory]
    [InlineData("mp3", "libmp3lame")]
    [InlineData(".MP3", "libmp3lame")]
    [InlineData("m4a", "aac")]
    [InlineData("aac", "aac")]
    [InlineData("wav", "pcm_s16le")]
    [InlineData("flac", "flac")]
    [InlineData("ogg", "libvorbis")]
    [InlineData("opus", "libopus")]
    public void 音频编码器按容器选(string format, string codec) =>
        Assert.Equal(codec, FFmpegService.AudioCodecFor(format));

    [Fact]
    public void 不认识的音频格式直接抛错而不是硬编()
    {
        Assert.Throws<ArgumentException>(() => FFmpegService.AudioCodecFor("wma"));
    }

    [Fact]
    public void 提取音频_源已是目标编码就直拷不重编()
    {
        // mp4 里的 AAC 抽成 M4A：这是最常见的一条路，重编码纯属白白掉音质
        Assert.Equal(["-i", "in.mp4", "-vn", "-c:a", "copy", "out.m4a"],
            FFmpegService.BuildExtractAudioArgs("in.mp4", "out.m4a", 0, "aac"));
        Assert.Equal("-i in.mp4 -vn -c:a copy out.mp3",
            Join(FFmpegService.BuildExtractAudioArgs("in.mp4", "out.mp3", 0, "mp3")));
    }

    [Fact]
    public void 提取音频_需要转码时默认192k且探不到编码就走转码()
    {
        // 没装 ffprobe / 探不到 → 保守当需要转码，绝不擅自 copy 出一个可能打不开的文件
        Assert.Equal(["-i", "in.mp4", "-vn", "-c:a", "aac", "-b:a", "192k", "out.m4a"],
            FFmpegService.BuildExtractAudioArgs("in.mp4", "out.m4a"));
        Assert.Equal("-i in.mp4 -vn -c:a libmp3lame -b:a 192k out.mp3",
            Join(FFmpegService.BuildExtractAudioArgs("in.mp4", "out.mp3", 0, "aac")));
        // 无损编码不吃码率
        Assert.DoesNotContain("-b:a", Join(FFmpegService.BuildExtractAudioArgs("in.mp4", "out.flac", 0, "aac")));
    }

    [Theory]
    [InlineData("in.mp4", "out.mp3", "mp3", 128)]
    [InlineData("in.mp3", "out.wav", "wav", null)]
    public void 音频转码_源编码不匹配时按目标编码转码(string input, string output, string format, int? bitrate)
    {
        var args = Join(FFmpegService.BuildAudioConvertArgs(input, output, format, bitrate, "aac"));
        Assert.DoesNotContain("copy", args);
        Assert.Contains(FFmpegService.AudioCodecFor(format), args);
    }

    [Fact]
    public void 音频转码_源已匹配则直拷且忽略码率()
    {
        Assert.Equal("-vn -i in.mp3 -c:a copy out.mp3",
            Join(FFmpegService.BuildAudioConvertArgs("in.mp3", "out.mp3", "mp3", 128, "mp3")));
        Assert.False(FFmpegService.AudioCanCopy(null, "mp3"));
        Assert.False(FFmpegService.AudioCanCopy("aac", "mp3"));
    }

    [Theory]
    [InlineData("h264", "mkv", true)]
    [InlineData("h264", "mp4", true)]
    [InlineData("hevc", "mp4", true)]
    [InlineData("h264", "avi", false)]   // 老容器不赌
    [InlineData("vp9", "mp4", false)]
    [InlineData("vp9", "webm", true)]
    [InlineData("", "mp4", true)]        // 没有视频流 = 没有要编的
    [InlineData(null, "mp4", false)]     // 探不到 = 不赌
    public void 视频封装兼容性(string? codec, string format, bool expected) =>
        Assert.Equal(expected, FFmpegService.CanMuxVideo(codec, format));

    [Theory]
    [InlineData("aac", "mp4", true)]
    [InlineData("aac", "mkv", true)]
    [InlineData("mp3", "mp4", false)]
    [InlineData("opus", "webm", true)]
    [InlineData("aac", "webm", false)]
    [InlineData("", "mp4", true)]
    [InlineData(null, "mp4", false)]
    public void 音频封装兼容性(string? codec, string format, bool expected) =>
        Assert.Equal(expected, FFmpegService.CanMuxAudio(codec, format));

    [Fact]
    public void 转格式_编码兼容时整条流直拷()
    {
        // 用户踩过的坑：mp4→mkv 被重编码成 crf23，体积凭空少一半。这里锁死必须走 -c copy。
        Assert.Equal(["-i", "in.mp4", "-c", "copy", "out.mkv"],
            FFmpegService.BuildConvertArgs("in.mp4", "out.mkv", "mkv", "h264", "aac"));
        Assert.True(FFmpegService.ConvertsLosslessly("mkv", "h264", "aac"));
        // mp4/mov 补 faststart，边下边播
        Assert.Equal(["-i", "in.mkv", "-c", "copy", "-movflags", "+faststart", "out.mp4"],
            FFmpegService.BuildConvertArgs("in.mkv", "out.mp4", "mp4", "h264", "aac"));
    }

    [Fact]
    public void 转格式_只有一条流不兼容时只重编那一条()
    {
        var args = Join(FFmpegService.BuildConvertArgs("in.mkv", "out.mp4", "mp4", "h264", "vorbis"));
        Assert.Contains("-c:v copy", args);
        Assert.Contains("-c:a aac", args);
        Assert.DoesNotContain(" -c copy", args);
    }

    [Fact]
    public void 转格式_必须重编码时走高画质档()
    {
        // mpeg1video 装不进 mp4、mp3 也不是 mp4 的常用音轨 → 两条流都得重编
        var args = Join(FFmpegService.BuildConvertArgs("in.mpg", "out.mp4", "mp4", "mpeg1video", "mp3"));
        Assert.Contains("-crf 18", args);
        Assert.Contains("-c:a aac", args);
        Assert.DoesNotContain("copy", args);
        Assert.False(FFmpegService.ConvertsLosslessly("mp4", "mpeg1video", "mp3"));
    }

    [Fact]
    public void 转格式_没探到编码时保持重编码()
    {
        var args = Join(FFmpegService.BuildConvertArgs("in.mp4", "out.mkv", "mkv"));
        Assert.Contains("-c:v libx264", args);
        Assert.DoesNotContain(" -c copy", args);
    }

    [Fact]
    public void 探测编码_解析ffprobe的JSON()
    {
        const string json = """
            {"streams":[
              {"codec_type":"attachment","codec_name":"mjpeg"},
              {"codec_type":"video","codec_name":"h264"},
              {"codec_type":"audio","codec_name":"aac"}
            ]}
            """;
        Assert.Equal(("h264", "aac"), FFmpegService.ParseCodecs(json));
        Assert.Equal(("", "mp3"), FFmpegService.ParseCodecs("""{"streams":[{"codec_type":"audio","codec_name":"mp3"}]}"""));
        Assert.Equal((null, null), FFmpegService.ParseCodecs("不是 JSON"));
        Assert.Equal((null, null), FFmpegService.ParseCodecs("""{"format":{}}"""));
    }

    [Fact]
    public void 转码_带码率且带vn去封面()
    {
        var args = FFmpegService.BuildAudioConvertArgs("in.wav", "out.mp3", "mp3", 128);
        Assert.Equal("-vn -i in.wav -c:a libmp3lame -b:a 128k out.mp3", Join(args));
    }

    [Fact]
    public void 转码_wav不吃码率()
    {
        var args = Join(FFmpegService.BuildAudioConvertArgs("in.mp3", "out.wav", "wav", 320));
        Assert.DoesNotContain("-b:a", args);
        Assert.Contains("pcm_s16le", args);
    }

    [Theory]
    [InlineData(300, 60, 41)]    // 300KB / 60s → 300×8.192/60 ≈ 41k
    [InlineData(1, 60, 24)]      // 算到 0.14k 以下：钳到 24k，由调用方回报实际大小
    [InlineData(50, 1, 320)]     // 短音频算出天文数字：钳到 320k
    public void 目标体积反推码率(double targetKB, double seconds, int expected) =>
        Assert.Equal(expected, FFmpegService.AudioBitrateForTarget(targetKB, seconds));

    [Fact]
    public void 目标体积为0时抛错而不是算出0码率() =>
        Assert.Throws<ArgumentException>(() => FFmpegService.AudioBitrateForTarget(0, 30));

    [Fact]
    public void 截取_默认流复制不动音质()
    {
        // 逐元素断言：Join 之后 "-c:a copy" 和 ["-c:a","copy"] 长得一样，而 ffmpeg 只认后者
        Assert.Equal(["-ss", "5", "-i", "in.mp3", "-t", "10", "-c:a", "copy", "out.mp3"],
            FFmpegService.BuildAudioTrimArgs("in.mp3", "out.mp3", 5, 10));
    }

    [Fact]
    public void 参数对不会被塞进同一个argv元素()
    {
        var builders = new[]
        {
            FFmpegService.BuildAudioConvertArgs("in.wav", "out.mp3", "mp3", 128),
            FFmpegService.BuildAudioCompressArgs("in.mp3", "out.mp3", 300, 60),
            FFmpegService.BuildAudioTrimArgs("in.mp3", "out.mp3", 5, 10),
            FFmpegService.BuildAudioTrimArgs("in.mp3", "out.mp3", 5, 10, fadeInSec: 1),
            FFmpegService.BuildAudioVolumeArgs("in.mp3", "out.mp3", -3, true),
            FFmpegService.BuildAudioSpeedArgs("in.mp3", "out.mp3", 3),
            FFmpegService.BuildFrameArgs("in.mp4", "out.jpg", 2.5),
            FFmpegService.BuildVideoResizeArgs("in.mp4", "out.mp4", 720, null),
            FFmpegService.BuildVideoRatioArgs("in.mp4", "out.mp4", 1.0),
            FFmpegService.BuildVideoSpeedArgs("in.mp4", "out.mp4", 2),
            FFmpegService.BuildGifArgs("in.mp4", "out.gif", 12, 320, 1, 3),
            FFmpegService.BuildWatermarkArgs("in.mp4", "out.mp4", "t.txt"),
            FFmpegService.BuildProbeInfoArgs("in.mp3"),
        };
        Assert.All(builders.SelectMany(a => a), item => Assert.DoesNotMatch(@"^-\S+ -", item));
    }

    [Fact]
    public void 截取_淡入淡出必须重编码否则afade无效()
    {
        var args = Join(FFmpegService.BuildAudioTrimArgs("in.mp3", "out.mp3", 0, 10, fadeInSec: 1, fadeOutSec: 2));
        Assert.DoesNotContain("-c:a copy", args);
        Assert.Contains("-af afade=t=in:st=0:d=1,afade=t=out:st=8:d=2", args);
    }

    [Fact]
    public void 截取_时长未知时不写淡出以免负数起点()
    {
        var args = Join(FFmpegService.BuildAudioTrimArgs("in.mp3", "out.mp3", 0, null, fadeOutSec: 2));
        Assert.DoesNotContain("afade=t=out", args);
    }

    [Fact]
    public void 截取_起点为负直接拒绝() =>
        Assert.Throws<ArgumentException>(() => FFmpegService.BuildAudioTrimArgs("in.mp3", "out.mp3", -1, 5));

    [Theory]
    [InlineData(1.0, "atempo=1")]
    [InlineData(2.0, "atempo=2")]
    [InlineData(3.0, "atempo=2,atempo=1.5")]
    [InlineData(0.25, "atempo=0.5,atempo=0.5")]
    [InlineData(4.0, "atempo=2,atempo=2")]
    public void 倍速链拆成atempo允许范围(double speed, string filter) =>
        Assert.Equal(filter, FFmpegService.AudioSpeedFilter(speed));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void 倍速为0或负数时拒绝(double speed) =>
        Assert.Throws<ArgumentException>(() => FFmpegService.AudioSpeedFilter(speed));

    [Fact]
    public void 音量_响度归一与增益可叠加()
    {
        var args = Join(FFmpegService.BuildAudioVolumeArgs("in.mp3", "out.mp3", gainDb: -3, normalize: true));
        Assert.Contains("-af loudnorm=I=-16:TP=-1.5:LRA=11,volume=-3dB", args);
    }

    [Fact]
    public void 音量_什么都不填时拒绝而不是产出原样文件() =>
        Assert.Throws<ArgumentException>(() => FFmpegService.BuildAudioVolumeArgs("in.mp3", "out.mp3"));

    [Fact]
    public void 改比例_滤镜表达式里逗号不能被反斜杠转义()
    {
        // 单引号已经保护了逗号；再写 \, 会让 ffmpeg 表达式解析器看到字面反斜杠，整条命令报错
        var crop = FFmpegService.BuildVideoRatioFilter(16.0 / 9.0);
        Assert.StartsWith("crop='if(gt(iw/ih,1.778),ih*1.778,iw)'", crop);
        Assert.DoesNotContain("\\,", crop);
        Assert.Contains("scale=trunc(iw/2)*2:trunc(ih/2)*2", crop); // x264 要求偶数边长
    }

    [Fact]
    public void 改比例_补白模式带背景色()
    {
        var pad = FFmpegService.BuildVideoRatioFilter(9.0 / 16.0, "pad", "white");
        Assert.StartsWith("pad='if(gt(iw/ih,0.563),iw,ih*0.563)'", pad);
        Assert.Contains(":color=white,", pad);
    }

    [Fact]
    public void 改比例_非法比例拒绝() =>
        Assert.Throws<ArgumentException>(() => FFmpegService.BuildVideoRatioFilter(0));

    [Theory]
    [InlineData("br", "x=w-tw-20:y=h-th-20")]
    [InlineData("tl", "x=20:y=20")]
    [InlineData("tr", "x=w-tw-20:y=20")]
    [InlineData("center", "x=(w-tw)/2:y=(h-th)/2")]
    public void 水印位置映射到drawtext坐标(string position, string expected)
    {
        var args = Join(FFmpegService.BuildWatermarkArgs("in.mp4", "out.mp4", "t.txt", position));
        Assert.Contains(expected, args);
    }

    [Fact]
    public void 水印文本走textfile_用户文字不进滤镜串()
    {
        var args = Join(FFmpegService.BuildWatermarkArgs("in.mp4", "out.mp4", @"C:\tmp\水印 文字.txt", "br", 28, null, "white", 60));
        Assert.Contains("textfile='C\\:/tmp/水印 文字.txt'", args);
        Assert.Contains("fontsize=28", args);
        Assert.Contains("@0.6", args);
        Assert.Contains("-c:a copy", args); // 只叠字幕级水印，音轨原样复制
    }

    [Theory]
    [InlineData(@"C:\a b\t.txt", @"C\:/a b/t.txt")]
    [InlineData("/tmp/t.txt", "/tmp/t.txt")]
    public void 滤镜里的路径要换斜杠并转义盘符冒号(string path, string expected) =>
        Assert.Equal(expected, FFmpegService.FilterPath(path));

    [Fact]
    public void 用户乱填的颜色回落到白色而不是拼进滤镜()
    {
        var args = Join(FFmpegService.BuildWatermarkArgs("in.mp4", "out.mp4", "t.txt", color: "red'; system(\"calc\")"));
        Assert.Contains("fontcolor=white@", args);
        Assert.DoesNotContain("calc", args);
    }

    [Fact]
    public void GIF_一条命令内联调色板并无限循环()
    {
        var args = Join(FFmpegService.BuildGifArgs("in.mp4", "out.gif", 12, 320, 1, 3));
        Assert.Contains("-ss 1 -i in.mp4 -t 3", args);
        Assert.Contains("palettegen[p];[b][p]paletteuse", args);
        Assert.Contains("scale=320:-1", args);
        Assert.Contains("-loop 0", args);
    }

    [Fact]
    public void 抽帧_只出一帧且存JPG时收敛像素格式()
    {
        Assert.Contains("-frames:v 1 -pix_fmt yuvj420p out.jpg", Join(FFmpegService.BuildFrameArgs("in.mp4", "out.jpg", 2.5)));
        Assert.DoesNotContain("-pix_fmt", Join(FFmpegService.BuildFrameArgs("in.mp4", "out.png", null)));
    }

    [Fact]
    public void 改尺寸_给高时宽自动取偶数()
    {
        var args = Join(FFmpegService.BuildVideoResizeArgs("in.mp4", "out.mp4", 720, null));
        Assert.Contains("-vf scale=-2:720", args);
        Assert.Contains("libx264", args);
    }

    [Fact]
    public void 改尺寸_两边都没给时拒绝() =>
        Assert.Throws<ArgumentException>(() => FFmpegService.BuildVideoResizeArgs("in.mp4", "out.mp4", null, null));

    [Fact]
    public void 视频倍速_音画同步处理且可静音()
    {
        var args = Join(FFmpegService.BuildVideoSpeedArgs("in.mp4", "out.mp4", 2));
        Assert.Contains("-vf setpts=PTS/2", args);
        Assert.Contains("-af atempo=2", args);

        var mute = Join(FFmpegService.BuildVideoSpeedArgs("in.mp4", "out.mp4", 2, keepAudio: false));
        Assert.Contains("-an", mute);
        Assert.DoesNotContain("-af", mute);
    }

    [Fact]
    public void 探测信息用json输出()
    {
        Assert.Equal("-v error -show_format -show_streams -of json in.mp3",
            Join(FFmpegService.BuildProbeInfoArgs("in.mp3")));
    }

    /// <summary>
    /// 只过音频滤镜的那条链（降噪/音量/响度）以前写死 -c:a aac，输出到 .mp3 时 mp3 muxer 直接退回
    /// 「Exactly one MP3 audio stream is required」，用户看到的是一句跟编码器无关的废话。
    /// </summary>
    [Fact]
    public void 音频滤镜按输出容器挑编码器()
    {
        Assert.Contains("-c:a libmp3lame", Join(FFmpegService.BuildAudioFilterArgs("in.mp3", "out.mp3", "afftdn=nf=-25")));
        Assert.Contains("-c:a aac", Join(FFmpegService.BuildAudioFilterArgs("in.mp4", "out.mp4", "afftdn=nf=-25")));
        Assert.Contains("-c:a libopus", Join(FFmpegService.BuildAudioFilterArgs("in.webm", "out.webm", "loudnorm")));
        // wav 是裸 PCM：给它 -b:a 会被 ffmpeg 忽略甚至报错
        var wav = Join(FFmpegService.BuildAudioFilterArgs("in.wav", "out.wav", "afftdn=nf=-25"));
        Assert.Contains("-c:a pcm_s16le", wav);
        Assert.DoesNotContain("-b:a", wav);
        Assert.Contains("-c:v copy", Join(FFmpegService.BuildAudioFilterArgs("in.mp4", "out.mp4", "volume=6dB")));
    }

    [Fact]
    public void 只有纯音频容器才在AudioCodecFor里回答()
    {
        Assert.Equal("flac", FFmpegService.AudioCodecOrNullFor(".flac"));
        Assert.Null(FFmpegService.AudioCodecOrNullFor("mp4"));
        Assert.Throws<ArgumentException>(() => FFmpegService.AudioCodecFor("mp4"));
    }

    /// <summary>
    /// 录屏的事件时钟钉在「ffmpeg 报出第一帧」那一刻。而 x264 要先攒满 rc-lookahead 才吐第一帧、
    /// progress 又默认 0.5 秒才打一行：本机 1080p60/veryfast 实测那一刻比母带真正的第 0 帧晚 1.046 秒，
    /// 症状就是用户说的"鼠标还没点，画面先放大了"。这两个参数删掉不会报任何错，所以在这里钉住。
    /// </summary>
    [Fact]
    public void 录制命令带着钉住零点的两个参数()
    {
        Assert.Contains("-tune zerolatency",
            Join(FFmpegService.BuildRecordingArgs("out.mp4", new RectI(0, 0, 1920, 1080), 60)));
        var all = Join(FFmpegService.BuildRecorderGlobalArgs()
                          .Concat(FFmpegService.BuildRecordingArgs("out.mp4", new RectI(0, 0, 1920, 1080), 60)).ToArray());
        Assert.Contains("-stats_period 0.02", all);
        // 全局参数只能排在 -i 前面：写在后面 ffmpeg 会把输出文件名当输入去开（实测 Error opening input）
        Assert.True(all.IndexOf("-progress", StringComparison.Ordinal) < all.IndexOf(" -i ", StringComparison.Ordinal),
            $"-progress 必须排在 -i 之前：{all}");
    }
}

/// <summary>
/// FFmpeg 的 stderr 不能原样端给用户：历史上「Illegal byte sequence」出现了三次，
/// 用户只知道"压缩/提取坏了"，而实际下一步是改个文件名。
/// </summary>
public class FFmpegErrorSummaryTests
{
    [Theory]
    [InlineData("[in#0] Error opening input files: Illegal byte sequence", "FFmpeg 读不了")]
    [InlineData("[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] Invalid data found when processing input", "不像有效的音视频")]
    [InlineData("avio_open2 error.: No such file or directory", "文件不存在")]
    [InlineData("moov atom not found\n[videotool] does not contain any stream", "没有可用的流")]
    public void 英文报错翻成可照做的中文(string tail, string expectContains)
    {
        var text = QiangAssistant.Tools.Tools.VideoCompressTool.SummarizeFfmpegError(tail);
        Assert.DoesNotContain("Illegal byte sequence", text);
        Assert.DoesNotContain("Invalid data found", text);
        Assert.DoesNotContain("No such file", text);
        Assert.Contains(expectContains, text);
    }

    [Fact]
    public void 无音频轨的提取有专门一句()
    {
        var text = QiangAssistant.Tools.Tools.VideoCompressTool.SummarizeFfmpegError(
            "Stream map '0:a:0' matches no streams\ndoes not contain any stream", context: "audio");
        Assert.Equal("该视频没有音频轨，无法提取音频。", text);
    }

    [Fact]
    public void 认不出的错误也要留原文而不是空()
    {
        var text = QiangAssistant.Tools.Tools.VideoCompressTool.SummarizeFfmpegError(
            "some brand new failure: encoder not found");
        Assert.False(string.IsNullOrWhiteSpace(text));
    }
}
