using System.IO;
using System.Linq;
using System.Text.Json;
using QiangAssistant.Tools.Media;
using SkiaSharp;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 成片里的光标层。它存在的全部理由是「gdigrab 在这台机器上一个光标像素都拍不到」，
/// 所以判据只有两条：贴图本身画得对不对（环的中心必须就是点击点），
/// 以及坐标是否真的落在<b>母带</b>域里（贴错域＝环跟着画面乱飘，比没有更糟）。
/// 第二条看表达式看不出来，所以最后一个用例把真命令连同期望落点 dump 到 %TEMP%，
/// 交给 tools/cursor-render-check.py 用 ffmpeg 实渲一遍、量出橙色像素的质心。
/// </summary>
public class CursorLayerTests
{
    private const int Mw = 1280, Mh = 800;   // 母带（录到的那块窗口）
    private const int Cw = 1920, Ch = 1080;  // 屏幕画布
    private const int Half = CursorLayerComposer.HaloRadius;

    private static InputEvent Click(double t, int x, int y) => new(t, InputEventKind.Click, x, y);
    private static ZoomPathPlanner.PointerPoint P(double t, int x, int y) => new(t, x, y);

    /// <summary>不放大、不锐化、不透视：让断言盯在光标层本身，也方便实渲核对落在哪儿。</summary>
    private static readonly ZoomOptions Flat = new()
    {
        MaxZoom = 1.0, MotionBlurSamples = 0, SharpenAmount = 0, TiltPx = 0,
    };

    private static ZoomPathPlanner.CursorLayer Plan(IReadOnlyList<InputEvent> events,
        IReadOnlyList<ZoomPathPlanner.PointerPoint>? track = null, bool drawPointer = true,
        FFmpegService.FrameLayout? matte = null) =>
        FFmpegService.PlanFilters(events, 6.0, Mw, Mh, 60, Flat, matte,
            pointer: track, drawPointer: drawPointer).Cursor!.Value;

    [Fact]
    public void 高亮环贴图_中心正好是半径()
    {
        var dir = NewDir();
        try
        {
            var pointer = Path.Combine(dir, "p.png");
            var halo = Path.Combine(dir, "h.png");
            Assert.True(CursorLayerComposer.TryBuild(pointer, halo));

            var s = CursorLayerComposer.Pointer;
            using var p = SKBitmap.Decode(File.ReadAllBytes(pointer));
            using var h = SKBitmap.Decode(File.ReadAllBytes(halo));
            Assert.Equal(s.Width, p.Width);
            Assert.Equal(s.Height, p.Height);
            Assert.Equal(2 * Half, h.Width);
            Assert.Equal(2 * Half, h.Height);

            // 环的质心必须落在贴图正中：规划那边是按「坐标减半径」摆它的，
            // 差几像素就等于每一次点击的高亮都偏在一边。
            var (cx, cy) = AlphaCentroid(h);
            Assert.Equal(Half, cx, 0.6);
            Assert.Equal(Half, cy, 0.6);

            // 箭头尖（热点）那一带必须真的有色：否则摆好之后是「空白指着点击点」。
            Assert.True(p.GetPixel(s.HotX, s.HotY).Alpha > 200, "箭头尖是空的");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 只贴高亮时不必生成箭头()
    {
        var dir = NewDir();
        try
        {
            var halo = Path.Combine(dir, "h.png");
            Assert.True(CursorLayerComposer.TryBuild(null, halo));
            Assert.True(File.Exists(halo));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 一次点击_环摆在那一刻的那点上并且只亮半秒多()
    {
        var layer = Plan([Click(2.0, 640, 400)]);
        Assert.False(layer.HasPointer);
        Assert.True(layer.HasHalo);
        // overlay 的 x/y 是贴图左上角，减掉半径才是点击点。
        Assert.Equal((640 - Half).ToString(), layer.HaloX);
        Assert.Equal((400 - Half).ToString(), layer.HaloY);
        Assert.Contains("between(t,2,2.55)", layer.HaloEnable);
    }

    [Fact]
    public void 没有点击也没有轨迹时整层为空()
    {
        var layer = Plan([new InputEvent(1, InputEventKind.Key, 5, 5)], [P(0, 1, 1), P(1, 1, 1)],
            drawPointer: false);
        Assert.False(layer.HasHalo);
        Assert.False(layer.Any);
    }

    /// <summary>
    /// 两次点击的阶梯：<b>第一下的高亮窗口内必须还是第一下的位置</b>。
    /// 实渲核对抓到过一次整体前移一位（第一下长在第二下的位置上），就是这里差一个下标。
    /// </summary>
    [Fact]
    public void 多次点击_每一段都待在自己那一下的位置上()
    {
        var layer = Plan([Click(2.0, 640, 400), Click(4.0, 100, 700)]);
        Assert.Equal("if(lt(t,2.55),594,54)", layer.HaloX);   // 640-46 / 100-46
        Assert.Equal("if(lt(t,2.55),354,654)", layer.HaloY);  // 400-46 / 700-46
        Assert.Equal("between(t,2,2.55)+between(t,4,4.55)", layer.HaloEnable);
    }

    [Fact]
    public void 指针轨迹_剪成几段线性插值而且减掉热点()
    {
        // 手从左上甩到右下再停下：中间那些点全在同一条直线上，只该留折点。
        var track = new List<ZoomPathPlanner.PointerPoint>();
        for (var i = 0; i <= 60; i++) track.Add(P(i * 0.033, 40 + i * 12, 30 + i * 8));
        for (var i = 0; i <= 20; i++) track.Add(P(2.0 + i * 0.033, 760, 510));
        var layer = Plan([Click(2.4, 760, 510)], track);
        Assert.True(layer.HasPointer);
        Assert.Contains("if(lt(t,", layer.PointerX!);
        Assert.Contains((760 - CursorLayerComposer.Pointer.HotX).ToString(), layer.PointerX!);
        Assert.True(layer.ExprLength < 4000, $"轨迹表达式过长：{layer.ExprLength} 字符");
    }

    [Fact]
    public void 轨迹折点太多_宁可不画连续指针也要保住高亮()
    {
        var track = new List<ZoomPathPlanner.PointerPoint>();
        for (var i = 0; i < 3000; i++)
            track.Add(P(i * 0.033, 100 + 6 * i % 900, 400 + (i % 7)));
        var layer = Plan([Click(1.0, 300, 300)], track);
        Assert.False(layer.HasPointer);
        Assert.True(layer.HasHalo);
    }

    [Fact]
    public void 有光标层时改用_filter_complex_并且贴在运镜之前()
    {
        var layer = Plan([Click(2.0, 640, 400)], [P(0, 10, 10), P(2, 640, 400)])
            with { PointerPng = "p.png", HaloPng = "h.png" };
        var args = FFmpegService.BuildZoomArgs("in.mp4", "out.mp4", "fps=60,crop=100:100:0:0", layer, 60, 6.0);
        Assert.Contains("-filter_complex", args);
        Assert.DoesNotContain("-vf", args);
        // -loop 1 的贴图是无限流，不给 -t 就会一直往磁盘上写（实渲核对第一次跑撞上过）。
        Assert.Contains("-t", args);
        var fc = args[Array.IndexOf(args, "-filter_complex") + 1];
        // 环要喂给镜头，不是镜头喂给环：先 overlay 再 scale/crop，光标才跟内容一起被推近。
        Assert.StartsWith("[0:v][1:v]overlay=", fc);
        Assert.Contains("[ch]fps=60,crop=100:100:0:0[vout]", fc);
    }

    [Fact]
    public void 窗口成片把光标贴在卡片上_跟着透视一起翻()
    {
        var layout = FFmpegService.FrameLayout.Fit(Mw, Mh, Cw, Ch);
        var layer = Plan([Click(2.0, 640, 400)], [P(0, 10, 10), P(2, 640, 400)], matte: layout)
            with { PointerPng = "p.png", HaloPng = "h.png" };
        var args = FFmpegService.BuildMatteZoomArgs("in.mp4", "bg.png", "plate.png", "mask.png",
            "out.mp4", layout, "crop=100:100:0:0", "", "", 60, 6.0, layer);
        // 五路输入：背景、母带、底板、遮罩，再加箭头和环。
        Assert.Equal(6, args.Count(a => a == "-i"));
        var fc = args[Array.IndexOf(args, "-filter_complex") + 1];
        // 贴在拼好底板、还没翻透视的那一张卡片上：圆角遮罩削不到它，3D 档翻透视时它跟着卡片走。
        // 挂在补过画布的 [lay] 上时它是贴纸、卡片是斜的——装机验收量到环飘离角 190px。
        Assert.StartsWith("[1:v]scale=", fc);
        Assert.Contains("[card0][4:v]overlay=", fc);
        Assert.Contains("[ch]null[tiltc]", fc);
        Assert.Contains("[lay]crop=100:100:0:0[camz]", fc);
        Assert.Contains("-t", args);
        // 坐标域跟着换到卡片那一层：它的原点在 (Pad,Pad)，不是画布的 (X,Y)。
        var plain = Plan([Click(2.0, 640, 400)], [P(0, 10, 10), P(2, 640, 400)])
            .HaloX!;
        Assert.Equal($"{640 * layout.Scale + layout.Pad - Half:0.###}", layer.HaloX);
        Assert.NotEqual(plain, layer.HaloX);
    }

    /// <summary>
    /// 把两条链路的真命令连同期望落点写到 %TEMP%\qiang-cursor-render，交给 Python 实渲核对。
    /// 只在 QIANG_CURSOR_DUMP=1 时跑，普通单测不往磁盘上写东西。
    /// </summary>
    [Fact]
    public void 导出实渲核对用的命令()
    {
        if (Environment.GetEnvironmentVariable("QIANG_CURSOR_DUMP") != "1") return;
        var clicks = new InputEvent[]
        {
            Click(1.0, 60, 60), Click(2.0, Mw - 61, 60), Click(3.0, 60, Mh - 61),
            Click(4.0, Mw - 61, Mh - 61), Click(5.2, 6, 6), Click(5.7, Mw - 7, Mh - 7),
        };
        var track = new List<ZoomPathPlanner.PointerPoint>();
        for (var i = 0; i < 170; i++) track.Add(P(i * 0.033, 6 + i * 7, 6 + i * 5));

        var dir = Path.Combine(Path.GetTempPath(), "qiang-cursor-render");
        Directory.CreateDirectory(dir);
        var pointer = Path.Combine(dir, "pointer.png");
        var halo = Path.Combine(dir, "halo.png");
        Assert.True(CursorLayerComposer.TryBuild(pointer, halo));

        var plain = Plan(clicks, track) with { PointerPng = pointer, HaloPng = halo };
        var layout = FFmpegService.FrameLayout.Fit(Mw, Mh, Cw, Ch);
        var bg = Path.Combine(dir, "bg.png");
        var plate = Path.Combine(dir, "plate.png");
        var mask = Path.Combine(dir, "mask.png");
        Assert.True(WindowFrameComposer.TryBuild(bg, plate, mask, "blur", layout));
        var framed = Plan(clicks, track, matte: layout) with { PointerPng = pointer, HaloPng = halo };

        var cases = new List<object>
        {
            new
            {
                name = "plain",
                args = FFmpegService.BuildZoomArgs("master.mp4", "out-plain.mp4", "", plain, 60, 6.0),
                scale = 1.0, offX = 0.0, offY = 0.0, canvasW = Mw, canvasH = Mh,
            },
            new
            {
                name = "framed",
                args = FFmpegService.BuildMatteZoomArgs("master.mp4", bg, plate, mask, "out-framed.mp4",
                    layout, "", "", "", 60, 6.0, framed),
                scale = (double)layout.ContentW / Mw, offX = (double)layout.X, offY = (double)layout.Y,
                canvasW = layout.CanvasW, canvasH = layout.CanvasH,
            },
        };
        File.WriteAllText(Path.Combine(dir, "cases.json"), JsonSerializer.Serialize(new
        {
            dir, fps = 60, masterW = Mw, masterH = Mh, haloRadius = Half,
            clicks = new[]
            {
                new { t = 1.2, x = 60, y = 60 }, new { t = 2.2, x = Mw - 61, y = 60 },
                new { t = 3.2, x = 60, y = Mh - 61 }, new { t = 4.2, x = Mw - 61, y = Mh - 61 },
                new { t = 5.4, x = 6, y = 6 }, new { t = 5.8, x = Mw - 7, y = Mh - 7 },
            },
            cases,
        }));
    }

    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qiang-cur-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>不透明度加权质心。半透明的填充会把质心拉向正中，那正是要检查的那一点。</summary>
    private static (double X, double Y) AlphaCentroid(SKBitmap b)
    {
        double sx = 0, sy = 0, sw = 0;
        for (var y = 0; y < b.Height; y++)
            for (var x = 0; x < b.Width; x++)
            {
                var a = b.GetPixel(x, y).Alpha;
                if (a == 0) continue;
                sx += x * a;
                sy += y * a;
                sw += a;
            }
        return (sx / sw, sy / sw);
    }
}
