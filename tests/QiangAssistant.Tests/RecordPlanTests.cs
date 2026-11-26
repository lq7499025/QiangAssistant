using QiangAssistant.Core;
using QiangAssistant.Tools.Media;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 「开始录屏」向导选的东西要一路走到 ffmpeg 命令行，中间过两道易碎的地方：
/// 一是向导→工具之间那张可能被序列化的参数表（布尔会变成字符串、缺项要退回默认），
/// 二是录音这一路输入（勾了才有第二路输入，没勾时命令的形状必须和以前一字不差）。
/// 背景边框那张合成图同理：布局算错就把小窗放大成糊的一坨。
/// </summary>
public class RecordPlanTests
{
    private static readonly RectI Screen = new(0, 0, 1920, 1080);

    private static string? Flag(IReadOnlyList<string> args, string name)
    {
        for (int i = 0; i < args.Count - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private static string After(IReadOnlyList<string> args, string name) => Flag(args, name)!;

    [Fact]
    public void 向导参数过一遍参数表_选择原样回来()
    {
        var opt = new RecordOptions
        {
            Mode = RecordMode.Region,
            Rect = new RectI(-1280, 60, 800, 500),   // 副屏在左边，X 是负的
            Microphone = true,
            MicDevice = "麦克风 (USB Audio)",
            HideDesktopIcons = true,
        };
        var back = RecordOptions.FromParameters(opt.ToParameters(), Screen);
        Assert.Equal(RecordMode.Region, back.Mode);
        Assert.Equal(opt.Rect, back.Rect);
        Assert.True(back.Microphone);
        Assert.Equal("麦克风 (USB Audio)", back.MicDevice);
        Assert.True(back.HideDesktopIcons);
        Assert.False(back.HideTaskbar);
    }

    [Fact]
    public void 参数表被序列化成字符串_布尔照样认得()
    {
        // 工具参数经 CLI/JSON 一路传过来时，true 会变成 "true"，数字变成字符串。
        var p = new Dictionary<string, object?>
        {
            ["rec_mode"] = "window",
            ["rec_x"] = "100", ["rec_y"] = "200", ["rec_w"] = "640", ["rec_h"] = "480",
            ["rec_mic"] = "1",
            ["rec_hide_taskbar"] = "true",
        };
        var back = RecordOptions.FromParameters(p, Screen);
        Assert.Equal(RecordMode.Window, back.Mode);
        Assert.Equal(new RectI(100, 200, 640, 480), back.Rect);
        Assert.True(back.Microphone);
        Assert.True(back.HideTaskbar);
        Assert.Null(back.MicDevice);   // 空设备名 = 自动挑第一个，不是「设备叫空」
    }

    [Fact]
    public void 一个参数都没给_默认整屏不收声()
    {
        var back = RecordOptions.FromParameters(new(), Screen);
        Assert.Equal(RecordMode.Fullscreen, back.Mode);
        Assert.Equal(Screen, back.Rect);
        Assert.False(back.Microphone);
        Assert.False(back.HideDesktopIcons);
        Assert.False(back.HideTaskbar);
    }

    [Fact]
    public void 区域缺尺寸_退回整屏而不是录一个零宽高()
    {
        var back = RecordOptions.FromParameters(new() { ["rec_mode"] = "region" }, Screen);
        Assert.Equal(Screen, back.Rect);
    }

    /// 真机踩坑：DWM 给的窗口矩形可以是 1322x801，而 x264 的 yuv420p 要求宽高都能被 2 整除。
    /// 奇数高度会让 ffmpeg 在写出第一帧之前就退出，用户只看到一句"录屏没能开始"。
    [Fact]
    public void 采集矩形宽高收敛到偶数()
    {
        var opt = new RecordOptions { Mode = RecordMode.Window, Rect = new RectI(12, 34, 1322, 801) };
        Assert.Equal(new RectI(12, 34, 1322, 800), opt.Rect);
        var back = RecordOptions.FromParameters(opt.ToParameters(), Screen);
        Assert.Equal(800, back.Rect.Height);
        Assert.Equal("1322x800", Flag(FFmpegService.BuildRecordingArgs("o.mp4", back.Rect, 60), "-video_size"));
    }

    [Fact]
    public void 只有窗口模式才出带边框的成片()
    {
        Assert.True(new RecordOptions { Mode = RecordMode.Window }.WantsFramedOutput);
        Assert.False(new RecordOptions { Mode = RecordMode.Fullscreen }.WantsFramedOutput);
        Assert.False(new RecordOptions { Mode = RecordMode.Region }.WantsFramedOutput);
    }

    [Fact]
    public void 不收声时录音相关参数一个都不出现()
    {
        // 这条锁的是「默认不收声」没有改变老命令：一个字的差别都可能让某台机器的 gdigrab 起不来。
        var args = FFmpegService.BuildRecordingArgs("o.mp4", Screen);
        Assert.DoesNotContain("dshow", args);
        Assert.DoesNotContain("-map", args);
        Assert.DoesNotContain("-c:a", args);
        Assert.Equal("desktop", After(args, "-i"));
    }

    [Fact]
    public void 收声时麦克风是第二路输入且显式分流()
    {
        var args = FFmpegService.BuildRecordingArgs("o.mp4", Screen, 60, "麦克风 (USB Audio)");
        Assert.Equal("desktop", After(args, "-i"));                       // 第一路仍是屏幕
        Assert.Equal("gdigrab", Flag(args, "-f"));                        // 第二个 -f 才是音频设备
        Assert.Contains("dshow", args);
        Assert.Contains("audio=麦克风 (USB Audio)", args);
        Assert.Contains("-ar", args);
        Assert.Equal("aac", Flag(args, "-c:a"));
        // 视音频分别指定：不写 map 时 ffmpeg 会自己挑，挑中音频流当视频就整段废掉。
        Assert.Equal(2, args.Count(a => a == "-map"));
    }

    [Fact]
    public void 区域采集把偏移和尺寸一起交出去()
    {
        var args = FFmpegService.BuildRecordingArgs("o.mp4", new RectI(320, 240, 1000, 700));
        Assert.Equal("320", Flag(args, "-offset_x"));
        Assert.Equal("240", Flag(args, "-offset_y"));
        Assert.Equal("1000x700", Flag(args, "-video_size"));
    }

    [Fact]
    public void gdigrab自己的选项排在输入之前()
    {
        // 挂在 -i 后面会被当成「下一个输入」的选项：只有一个输入时静默失效，
        // 加了麦克风就撞上 dshow，报 Option draw_mouse not found，整段录不成（本机实测）。
        var args = FFmpegService.BuildRecordingArgs("o.mp4", Screen, 60, "麦克风 (USB Audio)");
        Assert.True(Array.IndexOf(args, "-draw_mouse") < Array.IndexOf(args, "-i"));
    }

    [Fact]
    public void 枚举音频设备只要真名字()
    {
        // 本机实测的 dshow 列表形状：设备名后面带 " (audio)"，别名行不带。
        var stderr = """
            [in#0 @ 00000200] Could not enumerate video devices (or none found).
            [in#0 @ 00000200] "麦克风 (USB Audio)" (audio)
            [in#0 @ 00000200]   Alternative name "@device_cm_{33D9A762-90C8-11D0-BD43-00A0C911CE86}\\wave_{59576BE4}"
            [in#0 @ 00000200] "立体声混音 (Realtek(R) Audio)" (audio)
            [in#0 @ 00000200] "摄像头 (USB Video)" (video)
            """;
        var devices = FFmpegService.ParseDshowAudioDevices(stderr);
        Assert.Equal(["麦克风 (USB Audio)", "立体声混音 (Realtek(R) Audio)"], devices);
    }

    [Fact]
    public void 边框布局给卡片留出阴影和倾角转的余地()
    {
        // 静止时卡片占画幅 ~80%，四周留 7% 的边。两个理由都要这圈边：
        // ① 透视挂在「卡片＋阴影」那一层，底板必须比卡片大一圈才装得下阴影；
        // ② 镜头推到边角时取景框要能在卡片外面那一圈里走，那圈阴影和背景就是「点击还在画面里」的余量。
        // 上一版按 3% 留边（卡片 1678x1016、上下各 32px），用户：「这个背景也不好看，
        // 好像还不如上一个版本的好看」——边框窄到只剩一条时，成片看着像没做边框。
        var small = FFmpegService.FrameLayout.Fit(640, 480, 1920, 1080);
        Assert.Equal(1.6, small.Scale);              // 放大上限，防止把 480p 拉成马赛克
        Assert.Equal(1024, small.ContentW);
        Assert.Equal(768, small.ContentH);
        Assert.Equal((1920 - 1024) / 2, small.X);
        Assert.Equal((1080 - 768) / 2, small.Y);

        var big = FFmpegService.FrameLayout.Fit(3840, 2160, 1920, 1080);
        Assert.True(big.Scale < 1.0, "超采样尺寸的源必须缩到画布内");
        Assert.True(big.ContentW < 1920, "四周要留出血边");
        Assert.Equal(0, big.ContentW % 2);           // x264 + yuv420p 只收偶数宽高
        Assert.Equal(0, big.ContentH % 2);

        // 1322x800 的窗口：卡片仍要吃掉画布宽度的 78% 以上（太小就看不出"贴在背景上"），
        // 但四周各要留出 48px，够底板那圈阴影和倾斜的收边落进去。
        var win = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080);
        Assert.True(win.ContentW / 1920.0 >= 0.78, $"卡片只占画布宽的 {win.ContentW / 1920.0:0.##}");
        Assert.True(win.X >= 48 && win.Y >= 48, $"留白太窄：X={win.X} Y={win.Y}");
        // 底板那一圈边必须留在画布内：贴回画布时左上角在 (X-Pad, Y-Pad)。
        Assert.True(win.Pad <= Math.Min(win.X, win.Y), "底板会出界");
        Assert.True(win.CardW <= win.CanvasW && win.CardH <= win.CanvasH, "底板比画布还大");

        Assert.Equal(default, FFmpegService.FrameLayout.Fit(0, 480, 1920, 1080));
    }

    [Fact]
    public void 边框成片靠遮罩贴图且保住音轨()
    {
        var layout = FFmpegService.FrameLayout.Fit(800, 600, 1920, 1080);
        var args = FFmpegService.BuildFrameArgs("in.mp4", "bg.png", "plate.png", "mask.png", "out.mp4", layout, 60, 12.5);
        Assert.Equal("60", Flag(args, "-framerate"));   // 背景按帧率循环，否则一帧就 EOF 断链
        Assert.Equal("12.5", Flag(args, "-t"));         // 三张 -loop 1 的图是无限流，长度必须钉死
        var filter = After(args, "-filter_complex");
        Assert.Contains($"scale={layout.ContentW}:{layout.ContentH}", filter);
        Assert.Contains("alphamerge", filter);
        // 视频贴在<b>底板自己</b>的那圈阴影边里，不是贴在画布的卡片位置上——底板是卡片层尺寸的。
        Assert.Contains($"overlay={layout.Pad}:{layout.Pad}:shortest=1[card0]", filter);
        Assert.Contains($"pad={layout.CanvasW}:{layout.CanvasH}:{layout.X - layout.Pad}:{layout.Y - layout.Pad}", filter);
        // 没有镜头也没有倾角时那两步原样通过，版式与运镜路径共用一条命令。
        Assert.Contains("[card0]null[tiltc]", filter);
        Assert.Contains("[lay]null[camz]", filter);
        Assert.Contains("1:a?", args);                  // 没录音的母带不该让命令失败
        Assert.Equal("copy", Flag(args, "-c:a"));
        Assert.Equal("out.mp4", args[^1]);
    }

    /// <summary>
    /// 装机验收里用户报的「点边缘就出画」根因在这两处：镜头是在<b>窗口</b>坐标系里规划的，
    /// 搬到画布上必须连着放大倍率一起换算；透视挂在<b>卡片自己</b>的坐标系上，
    /// 才知道镜头停在卡片的哪个位置、该往哪一边收。
    /// </summary>
    [Fact]
    public void 边框先贴_镜头才走得进背景余量()
    {
        var layout = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080);
        var corner = new ZoomPathPlanner.Keyframe(1.0, 1.6, 1322, 800);   // 窗口右下角那一下点击
        var on = layout.OnCanvas(corner);

        Assert.Equal(layout.X + 1322 * layout.Scale, on.CenterX, 3);
        Assert.Equal(layout.Y + 800 * layout.Scale, on.CenterY, 3);
        Assert.Equal(corner.Zoom, on.Zoom, 3);           // 倍率是"相对当前画面"的量，搬家不该改它
        // 镜头想看的宽度越过卡片自己的右沿，那一段由静止背景来填——这就是留给缩放的"一点点空间"。
        Assert.True(on.CenterX + layout.CanvasW / corner.Zoom / 2 > layout.X + layout.ContentW);

        // 透视读的是卡片层坐标：原点在那圈阴影边的外沿，所以内容坐标要再加一个 Pad。
        Assert.Equal(1322 * layout.Scale + layout.Pad, layout.OnCard(corner).CenterX, 3);
        Assert.Equal(800 * layout.Scale + layout.Pad, layout.OnCard(corner).CenterY, 3);
    }

    [Fact]
    public void 透视只作用在卡片层_排在镜头之前()
    {
        var layout = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080);
        // 角点取在卡片之内（destination 侧）：卡片的四个角真的转起来，转出去的那一片由 alpha 镂空。
        var tilt = "perspective=x0='40':x1='1638':interpolation=cubic:eval=frame:sense=destination";
        var zoom = "fps=120,scale=w='1678*1.6':h=-2:flags=lanczos:eval=frame,crop=1678:1016:x='720':y='0'";
        var filter = After(FFmpegService.BuildMatteZoomArgs(
            "in.mp4", "bg.png", "plate.png", "mask.png", "out.mp4", layout, zoom, tilt, "", 60, 12.5), "-filter_complex");

        // 六段链条的先后就是数据的流向：贴卡片 → 倾 → 补回画布 → 推 → 叠背景 → 出片。
        Assert.True(filter.IndexOf("overlay=" + layout.Pad + ":" + layout.Pad, StringComparison.Ordinal)
                    < filter.IndexOf("[tiltc]", StringComparison.Ordinal));
        Assert.True(filter.IndexOf("[tiltc]", StringComparison.Ordinal)
                    < filter.IndexOf("[camz]", StringComparison.Ordinal));
        Assert.True(filter.IndexOf("[camz]", StringComparison.Ordinal)
                    < filter.IndexOf("[vout]", StringComparison.Ordinal));
        // 补帧率排在透视前面：母带是 gdigrab 出来的准 VFR，perspective 里的 on 得是定帧率下的帧号。
        Assert.Contains("[card0]fps=60,perspective", filter);
        // 倾斜发生在补回画布<b>之前</b>：透视的四个角只能是卡片层自己的角，不是画布的角。
        Assert.True(filter.IndexOf("perspective", StringComparison.Ordinal)
                    < filter.IndexOf($"pad={layout.CanvasW}:{layout.CanvasH}", StringComparison.Ordinal));
        // 背景那一路绝不能跟着卡片一起缩：从 [bg] 往后一个字都不该有 perspective。
        Assert.DoesNotContain("perspective", filter[filter.IndexOf("[0:v]", StringComparison.Ordinal)..]);
        Assert.Contains("[bg][camz]overlay=0:0:shortest=1[vout]", filter);
        Assert.Equal("12.5", Flag(FFmpegService.BuildMatteZoomArgs(
            "in.mp4", "bg.png", "plate.png", "mask.png", "out.mp4", layout, zoom, tilt, "", 60, 12.5), "-t"));
    }

    [Fact]
    public void 锐化挂在最终画面上()
    {
        var layout = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080);
        // unsharp 不认 yuva：挂在卡片那一路（全程带 alpha）会被自动插一个格式转换，把透明边直接刷成不透明。
        var filter = After(FFmpegService.BuildMatteZoomArgs(
            "in.mp4", "bg.png", "plate.png", "mask.png", "out.mp4", layout, "", "", "unsharp=5:5:0.15:0:0", 60, 3),
            "-filter_complex");
        Assert.EndsWith("[bg][camz]overlay=0:0:shortest=1,unsharp=5:5:0.15:0:0[vout]", filter);
    }

    /// <summary>
    /// 规划只有一个入口，窗口成片和全屏录制在这里分岔：贴了边框的片子必须把镜头放在<b>画布</b>坐标上、
    /// 透视单独拆出来放在<b>卡片</b>坐标上（sense=destination，轮廓真的转起来），
    /// 全屏那一路语义一字不改（透视仍在源侧，把梯形拉满整帧，否则四周会填黑）。
    /// </summary>
    [Fact]
    public void 规划入口按画布与卡片分两套坐标()
    {
        var events = new List<InputEvent>
        {
            new(2.0, InputEventKind.Click, 1300, 780),   // 窗口右下角——装机验收里报的那一下
            new(6.0, InputEventKind.Key, 40, 30),        // 左上角打字
        };
        var opt = new ZoomOptions { TiltPx = Math.Round(800 * 0.08) };
        var layout = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080);
        var matte = FFmpegService.PlanFilters(events, 10, 1322, 800, 60, opt, layout);
        var plain = FFmpegService.PlanFilters(events, 10, 1322, 800, 60, opt, null);

        Assert.True(matte.Keys.Count >= 2, "两个边角动作就该规划出镜头");
        // 卡片那一路：镜头只管推拉，倾角和锐化是另外两段。
        Assert.DoesNotContain("perspective", matte.Camera);
        Assert.DoesNotContain("unsharp", matte.Camera);
        Assert.Contains("sense=destination", matte.Tilt);
        Assert.StartsWith("unsharp", matte.Sharpen);
        // 镜头走的是画布：取景框裁出 1920x1080，而不是窗口自己的 1322x800。
        Assert.Contains("crop=1920:1080:", matte.Camera);
        // <b>透视的角点基准必须是它所在那一帧的尺寸</b>。perspective 的四个角说的就是它处理的
        // 那一帧的四角：曾经把卡片内容尺寸（1678）写在画布尺寸（1920）的流上，于是零倾角时
        // 也带着一个恒定的 13% 缩放，enable 门一开画面立刻缩一下、一关又弹回来——
        // 用户看到的「斜角抽拉的变形」和「返回全屏时抽搐」全是这一下。
        Assert.Contains($"{layout.CardW}-", matte.Tilt);
        Assert.DoesNotContain($"{layout.CanvasW}-", matte.Tilt);

        // 全屏：三段合成一条挂在一个滤镜链上，透视读源侧。
        Assert.Contains("perspective", plain.Camera);
        Assert.Contains("unsharp", plain.Camera);
        Assert.DoesNotContain("sense=destination", plain.Camera);
        Assert.Equal("", plain.Tilt);
        Assert.Equal("", plain.Sharpen);
        Assert.Contains("crop=1322:800:", plain.Camera);
    }

    /// <summary>
    /// 「4K 导出」这一档只把录完之后那两遍离线加工的画布翻倍，版式比例一个字都不许改：
    /// 实测糊的是**色度密度**而不是分辨率（推到最深处 y 53.0dB 而 u/v 只有 46.5/47.2dB，
    /// 母带 crf12→crf8 色度只动 0.04dB，也就是买不到），而 4:2:0 的色度格子跟着画布一起翻倍。
    /// 反过来，如果只翻倍画布而不翻倍放大上限，卡片就从占画幅 80% 掉到 55%——
    /// 用户会先看到「窗口变小了」而不是「更清楚了」。
    /// </summary>
    [Fact]
    public void 四K导出把画布翻倍而版式比例不变()
    {
        var one = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080);
        var two = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080, renderScale: 2);

        Assert.Equal(3840, two.CanvasW);
        Assert.Equal(2160, two.CanvasH);
        Assert.Equal(2 * one.ContentW, two.ContentW);
        Assert.Equal(2 * one.ContentH, two.ContentH);
        Assert.Equal(2 * one.X, two.X);
        Assert.Equal(2 * one.Y, two.Y);
        Assert.True(Math.Abs(two.Scale - 2 * one.Scale) < 0.01, $"放大上限没跟着翻倍：{two.Scale}");
        // 阴影那圈边是按 1080p 定的像素数，同理要一起放大，否则 4K 下边框细一半。
        Assert.Equal(2 * one.Pad, two.Pad);
        Assert.Equal(0, two.ContentW % 2);            // x264 + yuv420p 只收偶数宽高
        Assert.Equal(0, two.ContentH % 2);
        Assert.True(two.CardW <= two.CanvasW && two.CardH <= two.CanvasH, "底板比画布还大");
    }

    /// <summary>
    /// 贴了边框那一路：翻倍的画布就在 <see cref="FFmpegService.FrameLayout"/> 里，
    /// 规划器不必再乘一次（乘两遍就成了 8K）。关键帧仍按母带坐标产出——
    /// <b>倍率的封顶是按母带宽度算的</b>，画布多大与它无关，这条就是钉住这一点。
    /// </summary>
    [Fact]
    public void 四K成片的镜头走在翻倍的画布上而计划不变()
    {
        var events = new List<InputEvent>
        {
            new(2.0, InputEventKind.Click, 1300, 780),
            new(6.0, InputEventKind.Key, 40, 30),
        };
        var opt = new ZoomOptions();
        var one = FFmpegService.PlanFilters(events, 10, 1322, 800, 60, opt,
            FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080));
        var two = FFmpegService.PlanFilters(events, 10, 1322, 800, 60, opt,
            FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080, renderScale: 2));

        Assert.Contains("crop=1920:1080:", one.Camera);
        Assert.Contains("crop=3840:2160:", two.Camera);
        Assert.Equal(one.Keys.Select(k => (k.Time, k.Zoom, k.CenterX, k.CenterY)),
            two.Keys.Select(k => (k.Time, k.Zoom, k.CenterX, k.CenterY)));

        var layout = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080, renderScale: 2);
        Assert.Equal(3068, layout.ContentW);          // 1080 那一路是 1534x928，这里正是它的两倍
        Assert.Equal(1856, layout.ContentH);
        var filter = After(FFmpegService.BuildFrameArgs("in.mp4", "bg.png", "plate.png", "mask.png", "out.mp4",
            layout, 60, 12.5), "-filter_complex");
        Assert.Contains($"scale={layout.ContentW}:{layout.ContentH}:flags=lanczos", filter);
        Assert.Contains($"pad={layout.CanvasW}:{layout.CanvasH}:{layout.X - layout.Pad}:{layout.Y - layout.Pad}",
            filter);
    }

    /// <summary>
    /// 没有画布可贴的那一路（全屏/区域）：镜头改在「整幅放大 N 倍」的坐标系里走，
    /// 关键帧的像素坐标同倍搬、倍率与时间不动，于是取景、锐化全都发生在多一份像素的域里。
    /// </summary>
    [Fact]
    public void 四K导出在全屏那一路只是把同一套镜头放大一倍()
    {
        var events = new List<InputEvent>
        {
            new(2.0, InputEventKind.Click, 960, 540),
            new(5.0, InputEventKind.Key, 300, 200),
        };
        var opt = new ZoomOptions();
        var one = FFmpegService.PlanFilters(events, 10, 1920, 1080, 60, opt, null);
        var two = FFmpegService.PlanFilters(events, 10, 1920, 1080, 60, opt, null, renderScale: 2);

        Assert.Contains("crop=1920:1080:", one.Camera);
        Assert.Contains("crop=3840:2160:", two.Camera);
        // 计划本身一字不改（它始终活在母带坐标系里），只有落到滤镜上的数字翻倍。
        Assert.Equal(one.Keys.Select(k => (k.Time, k.Zoom, k.CenterX, k.CenterY)),
            two.Keys.Select(k => (k.Time, k.Zoom, k.CenterX, k.CenterY)));
    }

    /// <summary>
    /// 倾角的单位是「画面高度的像素」，而设置给的是百分比：画布翻倍后收边比例会自己掉一半，
    /// 所以 tiltPx 必须和宽高一起翻。这条直接量收边像素，绕开表达式字符串。
    /// </summary>
    [Fact]
    public void 倾角随画布一起翻倍()
    {
        var keys = ZoomPathPlanner.Plan([new InputEvent(2.0, InputEventKind.Click, 1500, 400)], 8, 1920, 1080);
        var one = ZoomPathPlanner.LeanSegments(keys, 1920, 1080, 60, 86);
        var two = ZoomPathPlanner.LeanSegments(keys, 3840, 2160, 60, 172);
        Assert.NotEmpty(one.Pitch);
        Assert.Equal(one.Pitch.Count, two.Pitch.Count);
        for (var i = 0; i < one.Pitch.Count; i++)
        {
            // 收边量按整像素取整，所以允许 1px 的舍入差。
            Assert.True(Math.Abs(two.Pitch[i].AmpFrom - 2 * one.Pitch[i].AmpFrom) <= 1,
                $"第 {i} 段起点收边 {one.Pitch[i].AmpFrom} → {two.Pitch[i].AmpFrom}");
            Assert.True(Math.Abs(two.Pitch[i].AmpTo - 2 * one.Pitch[i].AmpTo) <= 1,
                $"第 {i} 段终点收边 {one.Pitch[i].AmpTo} → {two.Pitch[i].AmpTo}");
        }
    }

    /// <summary>
    /// 锐化核不跟着画布翻倍，4K 档缩回 1080 看反而比 1080 档还软（本机拿真实母带量过：
    /// 显示尺寸的平均梯度 14.29 对 15.83，连"什么都不做"的 15.35 都不如）——
    /// 同一个 5×5 核在 4K 上覆盖的空间频率只有一半，再被 2:1 降采样平均掉。
    /// 倍率 2 那一档因此换成 11:11 与 0.3；倍率 1 那一档一个字都不许动，
    /// 0.05 是用户嫌「过度锐化」从 0.15 降下来的，动它就是动他已经点过头的东西。
    /// </summary>
    [Fact]
    public void 锐化核随画布翻倍而母带档一字不变()
    {
        var events = new List<InputEvent>
        {
            new(2.0, InputEventKind.Click, 960, 540),
            new(5.0, InputEventKind.Key, 300, 200),
        };
        var one = FFmpegService.PlanFilters(events, 10, 1920, 1080, 60, new ZoomOptions(), null);
        var two = FFmpegService.PlanFilters(events, 10, 1920, 1080, 60, new ZoomOptions(), null, renderScale: 2);

        Assert.Contains("unsharp=5:5:0.05:5:5:0.0", one.Camera);
        Assert.DoesNotContain("unsharp=5:5", two.Camera);
        Assert.Contains("unsharp=11:11:0.3:11:11:0.0", two.Camera);

        // 贴边框那一路的锐化挂在最终画面上，同样要跟着画布翻倍
        var matte = FFmpegService.PlanFilters(events, 10, 1322, 800, 60, new ZoomOptions(),
            FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080, renderScale: 2));
        Assert.Contains("unsharp=11:11:0.3", matte.Sharpen);
    }
}
