using System.Globalization;
using QiangAssistant.Core;
using QiangAssistant.Tools.Media;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 录屏动态缩放的路径规划。放大这件事本身没有「正确答案」，但节奏和边界写错了会静默产出
/// 抖动的、越界的、或者 ffmpeg 直接拒绝的成品，所以这里锁住：什么时候不放大、什么时候合并、
/// 窗口不能跑出画面、滤镜串必须落在命令行装得下的长度里。
/// </summary>
public class ZoomPathTests
{
    private const double W = 1920, H = 1080;

    private static InputEvent Click(double t, int x, int y) => new(t, InputEventKind.Click, x, y);
    private static InputEvent Key(double t, int x, int y) => new(t, InputEventKind.Key, x, y);
    private static InputEvent Select(double t, int l, int top, int r, int b) =>
        new(t, InputEventKind.Selection, l, top, r, b);

    private static List<ZoomPathPlanner.Keyframe> Plan(
        IReadOnlyList<InputEvent> events, double duration, ZoomOptions? opt = null) =>
        ZoomPathPlanner.Plan(events, duration, W, H, opt);

    /// <summary>关掉时域超采样，让断言盯在 30fps 那条链本身，不用把 90fps 的串拆一遍。</summary>
    private static readonly ZoomOptions NoBlur = new() { MotionBlurSamples = 0 };

    [Fact]
    public void 全程没有动作_不出缩放版()
    {
        Assert.Empty(Plan(Array.Empty<InputEvent>(), 30));
    }

    /// <summary>
    /// 真机踩坑：只录了一块区域，而所有点击都发生在区域外面，关键帧一个都没有，
    /// 「停止录屏」直接回一句 Index was out of range。空列表不能往下走到分段插值。
    /// </summary>
    [Fact]
    public void 没有关键帧时滤镜串是空的_不抛异常()
    {
        Assert.Equal("", ZoomPathPlanner.BuildZoomFilter(new List<ZoomPathPlanner.Keyframe>(), W, H, 60, NoBlur));
        Assert.Equal("", ZoomPathPlanner.BuildZoomFilter(new List<ZoomPathPlanner.Keyframe>(), W, H, 60,
            new ZoomOptions { TiltPx = 120 }));
    }

    [Fact]
    public void 动作全在录制区域外_规划不出关键帧也出得了空串()
    {
        // 区域 600x500，点击落在区域外面
        var keys = ZoomPathPlanner.Plan([Click(3, 900, 600)], 10, 600, 500);
        Assert.Empty(keys);
        Assert.Equal("", ZoomPathPlanner.BuildZoomFilter(keys, 600, 500, 60, NoBlur));
    }

    [Fact]
    public void 录屏太短_不值得放大()
    {
        Assert.Empty(Plan([Click(0.3, 500, 400)], 0.8));
    }

    [Fact]
    public void 一次点击_推进放大停住再退回全景()
    {
        var keys = Plan([Click(3, 600, 400)], 20);
        Assert.Equal(0, keys[0].Time);
        Assert.Equal(1.0, keys[0].Zoom);
        // 提前 LeadSec(0.75) 起推、推进也用 RampInSec(0.75)，所以推进正好在点击那一刻到位——
        // 观众先看到镜头移过去，再看到那一下点击。
        Assert.Equal(2.25, keys.First(k => k.Time > 2.0 && k.Zoom == 1.0).Time, 3);   // 起推时刻
        Assert.Equal(3.00, keys.First(k => k.Zoom > 1.01).Time, 3);                   // 到位时刻 == 点击
        Assert.Contains(keys, k => k.Zoom > 1.25 && Math.Abs(k.CenterX - 600) < 1 && Math.Abs(k.CenterY - 400) < 1);
        // 到位之后挂住 HoldSec(1.35) 才开始收，收势用 RampOutSec(0.80)：这两个时长是「丝滑」的实体，
        // 参考片单次镜头动作 0.7~2.2 秒、镜头挂在放大态占全片 88~97%，一键就弹回全景就是「来回抽」。
        Assert.Equal(4.35, keys.First(k => k.Time > 3.0 && k.Zoom > 1.25).Time, 3);   // 停留结束
        Assert.Equal(5.15, keys.First(k => k.Time > 4.4 && k.Zoom == 1.0).Time, 3);   // 退回全景
        Assert.Equal(1.0, keys[^1].Zoom);
        Assert.Equal(20, keys[^1].Time, 3);
    }

    [Fact]
    public void 提前量关掉就是老行为_点击那一刻才开始推()
    {
        var keys = Plan([Click(3, 600, 400)], 20, new ZoomOptions { LeadSec = 0 });
        Assert.Equal(3.00, keys.First(k => k.Time > 2.9 && k.Zoom == 1.0).Time, 3);
        Assert.Equal(3.75, keys.First(k => k.Zoom > 1.01).Time, 3);   // 提前量只挪起点，推进仍然走满 RampInSec
    }

    [Fact]
    public void 提前量不能把镜头推到录制开始之前()
    {
        // 片头那一下点击没有"提前"的余地：起点夹在 0，但到位仍然跟着点击走，不能倒着排时间。
        var keys = Plan([Click(0.1, 600, 400)], 20);
        Assert.All(keys, k => Assert.True(k.Time >= 0));
        for (var i = 1; i < keys.Count; i++) Assert.True(keys[i].Time > keys[i - 1].Time);
        Assert.Equal(1.0, keys[0].Zoom);
        Assert.Contains(keys, k => k.Zoom > 1.01);
    }

    [Fact]
    public void 平移也提前_下一击到来时镜头已经停在那里()
    {
        var keys = Plan([Click(3, 300, 300), Click(5, 1500, 800)], 20);
        // 平移提前<b>整个 PanSec(0.90)</b> 起、用 0.90 秒走完：镜头在这一下点击之前就已经停稳，
        // 而不是像原来那样「0.45 秒走完 0.40 秒的提前量」——到位比点击晚 0.05 秒，
        // 于是每一击都正好发生在画面滑得最快的一瞬，那正是「点边角那一下被甩出去」的读法。
        Assert.Equal(4.10, keys.First(k => Math.Abs(k.Time - 4.10) < 0.001).Time, 3);   // 平移起点
        var arrived = keys.First(k => Math.Abs(k.Time - 5.0) < 0.001);
        Assert.True(Math.Abs(arrived.CenterX - 1500) < 1, "平移该在点击那一刻到位");
    }

    [Fact]
    public void 关键帧时间只能往前走()
    {
        var keys = Plan([Click(1, 100, 100), Click(1.02, 1800, 900), Click(9.9, 900, 500)], 10);
        for (var i = 1; i < keys.Count; i++) Assert.True(keys[i].Time > keys[i - 1].Time, $"第 {i} 帧时间没有递增");
        Assert.All(keys, k => Assert.True(k.Time <= 10.0001));
    }

    [Fact]
    public void 连着打字算一段操作_只放大一次()
    {
        var keys = Plan(Enumerable.Range(0, 12).Select(i => Key(2.0 + i * 0.12, 700, 300)).ToList(), 30);
        Assert.Single(keys.Where(k => k.Zoom > 1.25).Select(k => Math.Round(k.CenterX)).Distinct());
        Assert.Equal(700, keys.First(k => k.Zoom > 1.25).CenterX, 0);
    }

    [Fact]
    public void 隔得远的两次操作_各自放大一次()
    {
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        var peaks = keys.Where(k => k.Zoom > 1.25).ToList();
        Assert.Contains(peaks, k => Math.Abs(k.CenterX - 300) < 1);
        Assert.Contains(peaks, k => Math.Abs(k.CenterX - 1500) < 1);
        // 两段之间退回过全景：第一击 2 秒 +1.35 停留 +0.80 收势 = 4.15 缩回；
        // 第二击提前 RampInSec(0.75) 起推，所以 11.25 就重新推上去了
        var flat = keys.Where(k => k.Zoom == 1.0).Select(k => k.Time).ToList();
        Assert.Contains(flat, t => t > 4.1 && t < 4.2);
        Assert.Contains(flat, t => t > 11.2 && t < 11.3);
        Assert.Contains(keys, k => k.Zoom > 1.25 && Math.Abs(k.Time - 12) < 0.001);   // 到位正好落在这一击
    }

    [Fact]
    public void 相邻两次点击不弹回全景_镜头直接平移过去()
    {
        // 用户抱怨的正是这个：点一下放大、退回全屏、再点一下又放大。
        // 空档 2 秒 < SessionGapSec(5.0)，属于同一段操作，中间一帧都不该回到全景。
        // （阈值从 2.5 放宽到 5.0 是量出来的：参考片把镜头挂在放大态占全片 88~97%，我们只有 48%。）
        var keys = Plan([Click(3, 300, 300), Click(5, 1500, 800)], 20);
        Assert.DoesNotContain(keys, k => k.Zoom <= 1.001 && k.Time > 3.01 && k.Time < 6.3);
        // 平移提前整个 PanSec 起，到位那一刻正好落在第二击上（镜头在点击时已经停稳），起点仍是上一个点
        var from = keys.First(k => Math.Abs(k.Time - 4.10) < 0.001);
        var to = keys.First(k => Math.Abs(k.Time - 5.0) < 0.001);
        Assert.True(Math.Abs(from.CenterX - 300) < 1, "平移起点该留在上一次的位置");
        Assert.True(Math.Abs(to.CenterX - 1500) < 1, "平移终点该是这次点击的位置");
        Assert.True(from.Zoom > 1.25 && to.Zoom > 1.25, "平移全程保持放大");
    }

    [Fact]
    public void 空档超过会话阈值才退回全景()
    {
        var near = Plan([Click(3, 300, 300), Click(7.4, 1500, 800)], 20);     // 间隔 4.4 < 5.0
        var far = Plan([Click(3, 300, 300), Click(8.6, 1500, 800)], 20);      // 间隔 5.6 > 5.0
        // 参考片里两次镜头动作之间最长的空档是 3.6 秒，镜头仍然挂在放大态；放宽到 5 秒是照着这个读的。
        Assert.DoesNotContain(near, k => k.Zoom <= 1.001 && k.Time > 3.01 && k.Time < 8.7);
        Assert.Contains(near, k => k.Zoom > 1.25 && Math.Abs(k.CenterX - 1500) < 1);   // 平移到位后不用再推近
        Assert.Contains(far, k => k.Zoom <= 1.001 && k.Time > 3.01 && k.Time < 7.8);   // 5.15 退回全景
        Assert.Contains(far, k => k.Zoom > 1.25 && Math.Abs(k.CenterX - 300) < 1);     // 各自进一次
        Assert.Contains(far, k => k.Zoom > 1.25 && Math.Abs(k.CenterX - 1500) < 1);
    }

    [Fact]
    public void 会话里只在最后一击之后退一次()
    {
        var keys = Plan([Click(3, 300, 300), Click(5, 900, 500), Click(7, 1500, 800)], 20);
        // 三段放大窗合成一段：退出只发生一次，落在 7 + HoldSec 之后
        Assert.Single(ZoomPathPlanner.ZoomedWindows(keys)!.Split('+'));
        var end = double.Parse(ZoomPathPlanner.ZoomedWindows(keys)!.Split('+')[0]
            .Replace("between(t,", "").TrimEnd(')').Split(',')[1], CultureInfo.InvariantCulture);
        // 最后一击在 7 秒：7 + HoldSec(1.35) + RampOutSec(0.80)
        Assert.Equal(9.15, end, 2);
    }

    [Fact]
    public void 放大窗口不会跑出画面()
    {
        foreach (var (x, y) in new[] { (0, 0), (1919, 1079), (0, 1079), (1919, 0), (960, 540) })
        {
            var keys = Plan([Click(2, x, y)], 10);
            foreach (var k in keys.Where(k => k.Zoom > 1.01))
            {
                var vw = W / k.Zoom;
                Assert.InRange(ZoomPathPlanner.ViewportX(k.CenterX, k.Zoom, W), 0, W - vw + 0.001);
                Assert.InRange(ZoomPathPlanner.ViewportY(k.CenterY, k.Zoom, H), 0, H - H / k.Zoom + 0.001);
            }
        }
    }

    [Fact]
    public void 全景段的窗口左上角恒为原点_所以看不见平移()
    {
        Assert.Equal(0, ZoomPathPlanner.ViewportX(1500, 1.0, W), 6);
        Assert.Equal(0, ZoomPathPlanner.ViewportY(37, 1.0, H), 6);
    }

    [Fact]
    public void 副屏上的动作不算在本画面里()
    {
        // 录制区域是主屏；鼠标在右边那块屏上点，不该把主屏画面拽过去。
        Assert.Empty(Plan([Click(2, 2400, 400), Click(4, -300, 100)], 10));
    }

    [Fact]
    public void 动作太密时留下最忙的几处而不是最早的几处()
    {
        var events = new List<InputEvent>();
        for (var c = 0; c < 30; c++)                       // 30 个簇，越往后每簇动作越多
            for (var i = 0; i < 1 + c / 4; i++)
                events.Add(Click(2 + c * 3.0 + i * 0.1, 100 + c * 20, 400));
        var keys = Plan(events, 120, new ZoomOptions { MaxClusters = 6 });
        var centers = keys.Where(k => k.Zoom > 1.25).Select(k => (int)Math.Round(k.CenterX)).Distinct().Count();
        Assert.True(centers <= 6, $"只该留 6 个簇，实际 {centers}");
        Assert.Contains(keys, k => k.CenterX > 600);        // 后面那些更忙的没被前面的挤掉
    }

    [Fact]
    public void 滤镜串长度受命令行上限约束()
    {
        var events = new List<InputEvent>();
        // 间隔 6 秒 > SessionGapSec(5.0)：这才叫「十几个各自进出的放大窗口」，是最长的那种串。
        for (var i = 0; i < 30; i++) events.Add(Click(1 + i * 6.0, 200 + (i * 37) % 1500, 300 + (i * 53) % 600));
        var keys = Plan(events, 200);
        Assert.True(keys.Count > 60, "这个用例本该撑出十几个放大窗口");
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30);
        Assert.True(filter.Length < 24000, $"滤镜串 {filter.Length} 字符，Windows 命令行会被截断");
    }

    [Fact]
    public void 表达式里不出现除零()
    {
        var keys = Plan([Click(1, 100, 100), Click(1.0001, 100, 100)], 10);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30);
        Assert.DoesNotContain(")/0.0000", filter);
        Assert.DoesNotContain("/0)", filter);
    }

    [Fact]
    public void 关键帧绝不越过片长_来得及就退回全景()
    {
        var tight = Plan([Click(9.6, 800, 500)], 10);   // 只剩 0.4 秒，退不回去也绝不能写出 t>10 的帧
        Assert.All(tight, k => Assert.True(k.Time <= 10.0001));
        var room = Plan([Click(9.6, 800, 500)], 14);
        Assert.Equal(1.0, room[^1].Zoom);
        Assert.Equal(14, room[^1].Time, 3);
    }

    private static string Flag(string[] args, string flag) => args[Array.IndexOf(args, flag) + 1];

    [Fact]
    public void 滤镜先补定帧率_否则丢帧会把镜头越拖越前()
    {
        // 表达式一律按帧号/fps 当时间用。gdigrab 一丢帧，帧号就比真实时钟慢，
        // 实测 55.7 秒的母带丢了 75 帧，不补的话片尾的放大比动作早 2.5 秒，整片还被压成 53.2 秒。
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30, NoBlur);
        Assert.StartsWith("fps=30,scale=", filter);
        // 独立成段的 fps 只许出现一次；crop 后面那个 fps=30 才是回落帧率的地方。
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(filter, @"(^|,)fps=30(,|$)").Count);
    }

    [Fact]
    public void 动态模糊靠时域超采样_不是给tmix挂门控()
    {
        // tmix 一挂 enable 就串色（实测 R15/G177/B8，门内门外一样坏），所以整条链按 3 倍帧率渲染，
        // 平均完再落回 30fps。镜头停住的段落相邻子帧本来就一模一样，平均后仍是原帧——
        // 模糊因此天然只出现在推近/退回的那零点几秒，用不着门控。
        var keys = Plan([Click(2, 300, 300)], 20);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30);
        Assert.StartsWith("fps=90,scale=", filter);
        Assert.Contains(",tmix=frames=3,fps=30", filter);
        Assert.DoesNotContain("tmix", ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30, NoBlur));
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(filter, @"(^|,)fps=30(,|$)").Count);
        // 时间按超采样后的帧号换算，否则整条路径会被拉慢三倍、镜头和动作彻底错开
        Assert.Contains("lt(n/90,", filter);
        Assert.DoesNotContain("lt(n/30,", filter);
    }

    [Fact]
    public void 框选按区域大小定倍率_整块都要装得下()
    {
        // 框住 1400x800 这么一大块：1.3 倍装不下，必须自己算出更小的倍率，否则等于把观众要看的东西切掉。
        var keys = Plan([Select(5, 300, 100, 1700, 900)], 20);
        var peaks = keys.Where(k => k.Zoom > 1.01).ToList();
        Assert.NotEmpty(peaks);
        Assert.All(peaks, k => Assert.True(k.Zoom < 1.29, $"区域这么大，不该顶到最大倍率（{k.Zoom}）"));
        Assert.Equal(1000, peaks[0].CenterX, 0);
        Assert.Equal(500, peaks[0].CenterY, 0);
        foreach (var k in peaks)
        {
            var x = ZoomPathPlanner.ViewportX(k.CenterX, k.Zoom, W);
            var y = ZoomPathPlanner.ViewportY(k.CenterY, k.Zoom, H);
            Assert.True(x <= 299 && y <= 99, "框选左上角被推出了窗口");
            Assert.True(x + W / k.Zoom >= 1701 && y + H / k.Zoom >= 901, "框选右下角没被窗口包住");
        }
    }

    [Fact]
    public void 只框几个字_封顶在最大倍率不贴到脸上()
    {
        var keys = Plan([Select(5, 800, 500, 860, 520)], 20);
        Assert.Equal(1.30, keys.Max(k => k.Zoom), 3);
    }

    [Fact]
    public void 横着框一行字_高度为零也算一次框选()
    {
        var rect = ZoomPathPlanner.SelectionRect(Select(1, 400, 300, 1200, 300), W, H);
        Assert.NotNull(rect);
        Assert.Equal(300, rect!.Value.T);
        Assert.Equal(300, rect.Value.B);
        Assert.NotEmpty(Plan([Select(1, 400, 300, 1200, 300)], 20));
    }

    [Fact]
    public void 框住整屏其实是全选_不该硬放大()
    {
        Assert.Empty(Plan([Select(5, 10, 10, 1900, 1060)], 20));
    }

    [Fact]
    public void 框选跨过屏幕边界时夹回本画面()
    {
        var keys = Plan([Select(5, 1500, 400, 2600, 700)], 20);
        var peak = keys.First(k => k.Zoom > 1.01);
        Assert.True(peak.CenterX < W, "中心还留在副屏上");
        Assert.InRange(ZoomPathPlanner.ViewportX(peak.CenterX, peak.Zoom, W), 0, W - W / peak.Zoom + 0.001);
    }

    [Fact]
    public void 整块框在副屏上不参与规划()
    {
        Assert.Empty(Plan([Select(5, 2400, 400, 2800, 600)], 20));
    }

    [Fact]
    public void 三条通道都用五次缓动不是匀速插值()
    {
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30);
        // 每一段、每一条通道（放大后的宽 / 取景框 x / y）都是 6u⁵-15u⁴+10u³，两端一阶二阶导数全为 0，
        // 段与段接起来才不会「匀速冲进急停」。少一个就说明有一段退化成了匀速直线。
        // 取值没变的段落直接写常数更省命令行长度，所以基准是「真正变化的段数」，不是段数上限。
        var ramps = CountRamps(keys.Select(k => W * k.Zoom))
            + CountRamps(keys.Select(k => ZoomPathPlanner.ViewportX(k.CenterX, k.Zoom, W) * k.Zoom))
            + CountRamps(keys.Select(k => ZoomPathPlanner.ViewportY(k.CenterY, k.Zoom, H) * k.Zoom));
        Assert.True(ramps >= 6, $"这个用例本该撑出多个缓动段，只有 {ramps} 个");
        Assert.Equal(ramps, System.Text.RegularExpressions.Regex.Matches(filter, @"st\(0,").Count);
        // u 只许写一遍：st 存进变量、后面全用 ld 取，原样抄五遍的话 16 个簇直接把命令行撑爆。
        Assert.Equal(ramps, System.Text.RegularExpressions.Regex.Matches(filter, @"pow\(ld\(0\),2\)").Count);
        Assert.Equal(ramps * 3, System.Text.RegularExpressions.Regex.Matches(filter, @"ld\(0\)").Count);
        Assert.DoesNotContain("cos(PI*", filter);
    }

    [Fact]
    public void 放大走lanczos不用zoompan_全景段一个像素都不动()
    {
        // zoompan 内部的重采样写死双线性也不暴露 flags，1.3 倍时比 lanczos 软 4~11%（实测）。
        // 换成「整帧按倍率放大 + 定尺寸 crop」之后，倍率 1 的那一段就是 scale=原尺寸 + crop 落在原点。
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30);
        Assert.DoesNotContain("zoompan", filter);
        Assert.Contains(":h=-2:flags=lanczos:eval=frame,crop=1920:1080:", filter);
        // 全景段的倍率必须是 1，且此时取景框恒为 0：这两条不成立，成片里静止的画面就会自己发抖。
        Assert.Equal(1.0, keys.First(k => k.Time == 0).Zoom);
        Assert.Contains("if(lt(n/90,1.25),1920,", filter);   // 起推（点击前 0.75 秒）之前：宽度就是原宽
        Assert.Contains("if(lt(n/90,1.25),0,", filter);      // 取景框落在原点
    }

    private static int CountRamps(IEnumerable<double> vals)
    {
        var arr = vals.ToList();
        var n = 0;
        for (var i = 1; i < arr.Count; i++) if (arr[i] != arr[i - 1]) n++;
        return n;
    }

    [Fact]
    public void 只有放大段才锐化全景段保持原样()
    {
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        var gate = ZoomPathPlanner.ZoomedWindows(keys)!;
        Assert.Contains("between(t,", gate);
        // 两段放大窗，中间的全景间隙不能被覆盖
        Assert.Equal(2, gate.Split('+').Length);
        var windows = gate.Split('+')
            .Select(s => s.Replace("between(t,", "").TrimEnd(')').Split(','))
            .Select(p => (From: double.Parse(p[0], CultureInfo.InvariantCulture),
                          To: double.Parse(p[1], CultureInfo.InvariantCulture))).ToList();
        // 第一击 2 秒：起推 1.25，停到 3.35，0.80 秒收势 → 窗到 4.15；第二击提前 0.75 → 窗从 11.25 起。
        Assert.Equal(4.15, windows[0].To, 2);
        Assert.Equal(11.25, windows[1].From, 2);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30);
        Assert.Contains($",unsharp=5:5:0.05:5:5:0.0:enable='{gate}'", filter);
        Assert.DoesNotContain("unsharp",
            ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30, new ZoomOptions { SharpenAmount = 0 }));
    }

    [Fact]
    public void 缩放命令走内联滤镜_不用被新版ffmpeg拒收的脚本参数()
    {
        var args = FFmpegService.BuildZoomArgs("in.mp4", "out.mp4", "scale=w='1920*1.3':h=-2,crop=1920:1080:0:0");
        Assert.Contains("-vf", args);
        Assert.DoesNotContain(args, a => a.Contains("filter_script", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("-an", args);   // 勾了麦克风母带就有音轨，二压必须带过去
        Assert.Contains("0:a?", args);       // 没收声时母带无音轨，带 ? 才不会因缺流而失败
        Assert.Equal("out.mp4", args[^1]);
        Assert.Contains("libx264", args);
        // 放大是把压缩痕迹一起放大，离线这一遍得比母带更舍得给码率
        Assert.Equal("medium", Flag(args, "-preset"));
        // 14 这一档是拿用户自己那条真实滤镜串离线跑两遍、对同一条链的 -qp 0 渲染量 PSNR 测的：
        // crf18 = 47.25dB/6.6MB → crf14 = 50.68dB/9.2MB(+39%)，crf10 只到 54.12dB 但要 12.4MB(+87%)，拐点在 14。
        Assert.Equal("14", Flag(args, "-crf"));
    }

    [Fact]
    public void 母带走实时档preset_但帧率和码率按画质需要给()
    {
        // preset 只能 veryfast：实时采集跑不动就丢帧，丢帧比码率难看多了（而且丢帧会让镜头一路滞后）。
        // 帧率 30→60、crf 23→20→16→12 都是同一个理由：母带要拿去放大（边框成片静止档就 1.16 倍），压缩痕迹会被一起放大。
        // 12 这一档同样是「一次采集多路编码」测的：对无损参考 16 = 50.84dB、12 = 54.31dB（264 帧），
        // 体积 +31%、编码耗时 +2%（1.566 → 1.593 秒），离掉帧还差得远。
        var args = FFmpegService.BuildRecordingArgs("out.mp4", new RectI(0, 0, 1920, 1080));
        Assert.Equal("gdigrab", args[1]);
        Assert.Equal("60", Flag(args, "-framerate"));
        Assert.Equal("veryfast", Flag(args, "-preset"));
        Assert.Equal("12", Flag(args, "-crf"));
        Assert.Equal("1920x1080", Flag(args, "-video_size"));
        // 设置里填多少就用多少，别让调用方算完又被写死的常数覆盖回去。
        Assert.Equal("30", Flag(FFmpegService.BuildRecordingArgs("o.mp4", new RectI(0, 0, 1920, 1080), 30), "-framerate"));
    }

    // ---- 设置 → 节奏参数 ----

    [Fact]
    public void 没设置时用默认节奏()
    {
        var o = ZoomOptions.FromSettings(null, W, H);
        Assert.Equal(new ZoomOptions().MaxZoom, o.MaxZoom, 3);
        Assert.Equal(0, o.TiltPx, 3);          // 3D 是显式选项，默认纯平面
        Assert.Equal(3, o.MotionBlurSamples);
    }

    [Fact]
    public void 倍率按录制分辨率封顶()
    {
        // 放大是从母带上裁一块再撑回去：源只有 1080p 时填 3 倍只会得到一坨糊的。
        Assert.Equal(2.0, ZoomOptions.FromSettings(new AppSettings { RecordingZoomLevel = 3 }, W, H).MaxZoom, 3);
        Assert.Equal(2.2, ZoomOptions.FromSettings(new AppSettings { RecordingZoomLevel = 3 }, 2560, 1440).MaxZoom, 3);
        Assert.Equal(3.0, ZoomOptions.FromSettings(new AppSettings { RecordingZoomLevel = 3 }, 3840, 2160).MaxZoom, 3);
        Assert.Equal(1.5, ZoomOptions.FromSettings(new AppSettings { RecordingZoomLevel = 1.5 }, W, H).MaxZoom, 3);
        // 滑块拖到底也不许出现「比原图还小」这种荒谬值
        Assert.Equal(1.05, ZoomOptions.FromSettings(new AppSettings { RecordingZoomLevel = 0.3 }, W, H).MaxZoom, 3);
    }

    [Fact]
    public void 提前量不能大过合并阈值的一半()
    {
        // 会话里下一次平移起点 = 下一次动作 - 提前量；提前量一超过 MergeGapSec/2，
        // 就会撞到上一段的「到位」关键帧上，Push 被迫把时间往后挪 1ms，镜头变成瞬移。
        var o = ZoomOptions.FromSettings(new AppSettings { RecordingLeadSec = 5 }, W, H);
        Assert.Equal(0.75, o.LeadSec, 3);
        Assert.Equal(0, ZoomOptions.FromSettings(new AppSettings { RecordingLeadSec = -1 }, W, H).LeadSec, 3);
        Assert.Equal(0.40, ZoomOptions.FromSettings(new AppSettings { RecordingLeadSec = 0.4 }, W, H).LeadSec, 3);
        // 推进时长跟着提前量走（同一件事的两个说法：镜头要在点击那一刻停稳），但地板是 0.55 秒——
        // 参考片最快的单次镜头动作也有 0.7 秒上下，再快就不是缓动而是弹一下。
        Assert.Equal(0.75, o.RampInSec, 3);
        Assert.Equal(0.55, ZoomOptions.FromSettings(new AppSettings { RecordingLeadSec = 0.4 }, W, H).RampInSec, 3);
        Assert.Equal(0.55, ZoomOptions.FromSettings(new AppSettings { RecordingLeadSec = 0 }, W, H).RampInSec, 3);
    }

    /// <summary>
    /// 节奏下限。这组数字是拿 tools/motion-profile.py（逐帧配准，已过合成片自检）把五部 FocuSee 参考片
    /// 切成一次次镜头动作量出来的：单次动作 0.7~2.2 秒、中位 0.85~1.3 秒，镜头挂在放大态的时间占全片
    /// 88~97%，两次动作之间最长的空档 3.6 秒仍然挂着。我们当时的读数是单次 0.33~0.57 秒、峰加速度最高
    /// 169（参考片 ≤53）、只挂 48% —— 用户说的「抽搐」「不够丝滑」「好像还回退了」全在这三个数上。
    /// 所以这里把下限钉住：谁再把节奏调快，先过这条线。
    /// </summary>
    [Fact]
    public void 节奏不低于参考片量到的区间()
    {
        var o = new ZoomOptions();
        Assert.True(o.RampInSec >= 0.70, $"推进太快会读成弹一下：{o.RampInSec}");
        Assert.True(o.RampOutSec >= 0.70, $"收势太快同样抖：{o.RampOutSec}");
        Assert.True(o.PanSec >= 0.70, $"跨半屏平移必须慢得下来：{o.PanSec}");
        Assert.True(o.LeadSec == o.RampInSec, "镜头要在点击那一刻停稳，提前量就得等于推进时长");
        Assert.True(o.HoldSec >= 1.0, $"停在目标点上时间太短，观众还没看清就走了：{o.HoldSec}");
        Assert.True(o.SessionGapSec >= 5.0, $"会话保持太短就会来回弹：{o.SessionGapSec}");
        Assert.True(o.MergeGapSec <= o.SessionGapSec, "合并阈值不该宽过会话阈值");
    }

    [Fact]
    public void 透视档的倾角按画面高度等比()
    {
        // 18px 那一版被用户判成「设了 3D 录出来还是 2D」：1080p 下顶边只收窄 0.94% 宽，肉眼没有。
        // 默认 8% 高度（1080p 下 86px），并且强度交给设置里的滑块，不再写死。
        Assert.Equal(86, ZoomOptions.FromSettings(new AppSettings { RecordingZoomStyle = "3d" }, W, H).TiltPx, 3);
        Assert.Equal(173, ZoomOptions.FromSettings(new AppSettings { RecordingZoomStyle = "3d" }, 3840, 2160).TiltPx, 3);
        Assert.Equal(0, ZoomOptions.FromSettings(new AppSettings { RecordingZoomStyle = "2d" }, W, H).TiltPx, 3);
        Assert.Equal(0, ZoomOptions.FromSettings(
            new AppSettings { RecordingZoomStyle = "3d", RecordingTiltPercent = 0 }, W, H).TiltPx, 3);
        Assert.Equal(43, ZoomOptions.FromSettings(
            new AppSettings { RecordingZoomStyle = "3d", RecordingTiltPercent = 4 }, W, H).TiltPx, 3);
        // 手改 settings.json 拖出界也要收住：倾角是按高度算的，太大就是把画面折成平行四边形。
        Assert.Equal(216, ZoomOptions.FromSettings(
            new AppSettings { RecordingZoomStyle = "3d", RecordingTiltPercent = 999 }, W, H).TiltPx, 3);
        Assert.Equal(0, ZoomOptions.FromSettings(
            new AppSettings { RecordingZoomStyle = "3d", RecordingTiltPercent = -5 }, W, H).TiltPx, 3);
        // 模糊是超采样算出来的，关掉就把整条链的帧率也降回去——那才是省时间的地方。
        Assert.Equal(0, ZoomOptions.FromSettings(new AppSettings { RecordingMotionBlur = false }, W, H)
            .MotionBlurSamples);
    }

    [Fact]
    public void 高帧率母带的超采样跟着降下来()
    {
        // 拖影要凑满一帧快门：60fps 下 2 倍超采样就已经是 1/60 秒了，照抄 3 倍只是白白按 180fps 渲染。
        Assert.Equal(2, ZoomOptions.FromSettings(new AppSettings { RecordingFps = 60 }, W, H).MotionBlurSamples);
        Assert.Equal(3, ZoomOptions.FromSettings(new AppSettings { RecordingFps = 30 }, W, H).MotionBlurSamples);
        // 成片帧率跟着母带走，否则 60fps 的母带被滤镜串压回 30，前面的提前量就白算
        var keys = Plan([Click(2, 300, 300)], 20);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 60,
            ZoomOptions.FromSettings(new AppSettings { RecordingFps = 60 }, W, H));
        Assert.StartsWith("fps=120,scale=", filter);
        Assert.Contains(",tmix=frames=2,fps=60", filter);
    }

    [Fact]
    public void 平面档的滤镜链里一个perspective都没有()
    {
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        Assert.DoesNotContain("perspective", ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30));
        // 顺序不能反：perspective 得排时域平均之后（否则拖影被它重新拉变形）、锐化之前（先形变再提边）。
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30, new ZoomOptions { TiltPx = 18 });
        Assert.True(filter.IndexOf("perspective", StringComparison.Ordinal) > filter.IndexOf("tmix", StringComparison.Ordinal));
        Assert.True(filter.IndexOf("perspective", StringComparison.Ordinal) < filter.IndexOf("unsharp", StringComparison.Ordinal));
    }

    [Fact]
    public void 倾角跟着放大程度连续起伏而全景段严格为0()
    {
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        var (pitch, left, right) = ZoomPathPlanner.LeanSegments(keys, W, H, 30, 86);
        var all = pitch.Concat(left).Concat(right).ToList();
        Assert.NotEmpty(all);
        // 满幅就是设置值本身，不再对折。收顶边换算成宽度像素是 86×1920/1080=153，于是顶边比底边短
        // 2×86/1080=16%；偏航满幅 86 → 左右边比同样 0.84。参考片停在目标点上量到的是 0.831 和 0.79~0.84，
        // 上一版对折之后只有 43px（比值 0.92）——"呆"就是这一倍的差距。
        Assert.Equal(153, pitch.Max(s => Math.Max(s.AmpFrom, s.AmpTo)), 3);
        Assert.Equal(86, left.Concat(right).Max(s => Math.Max(s.AmpFrom, s.AmpTo)), 3);
        // 停留窗里倾角<b>挂住</b>不变：参考片在 2.0~3.3 那 1.3 秒里整个四边形是冻住的，不是掠一下。
        var flat = pitch.Where(s => s.AmpFrom == s.AmpTo && s.AmpFrom > 0).ToList();
        Assert.Equal(2, flat.Count);
        Assert.All(flat, s => Assert.True(s.To - s.From >= 1.3, $"停留窗太短，倾角挂不住：{s}"));
        // 段与段首尾同值：接缝处既不台阶也不折。
        for (var i = 1; i < pitch.Count; i++)
            Assert.Equal(pitch[i - 1].AmpTo, pitch[i].AmpFrom, 3);
        // 幅值为 0 只许因为倍率回到了全景；全景帧上不许挂任何非零倾角。
        foreach (var s in all)
            foreach (var (t, amp) in new[] { (s.From, s.AmpFrom), (s.To, s.AmpTo) })
            {
                var k = keys.First(x => Math.Abs(x.Time - t) < 1e-6);
                if (k.Zoom <= 1.001) Assert.Equal(0, amp, 3);
            }
        // 两簇之间的全景间隙（8 秒处）：静止的整屏折一下再摊平，就是不丝滑的全部原因。
        Assert.All(all, s => Assert.False(s.From < 8 && s.To > 8, $"全景间隙被折了一下 {s}"));
    }

    [Fact]
    public void 偏航跟着水平瞄准走而俯仰从不反向()
    {
        // 停在左上角：取景框中心偏左 ⇒ 左边是近边 ⇒ 收右边，而且满幅（偏移按该倍率下的最大可偏量归一）。
        var corner = new[]
        {
            new ZoomPathPlanner.Keyframe(0, 1.3, 20, 20),
            new ZoomPathPlanner.Keyframe(1.5, 1.3, 20, 20),
        };
        var (p0, l0, r0) = ZoomPathPlanner.LeanSegments(corner, W, H, 30, 86);
        Assert.Empty(l0);
        Assert.Single(r0);
        Assert.Equal(86, r0[0].AmpFrom, 3);
        // 俯仰从不反向：不管停在哪个角，远边都是顶边（参考片的顶/底边比从没低于过 1.0）。
        Assert.Single(p0);
        Assert.Equal(153, p0[0].AmpFrom, 3);
        var other = new[]
        {
            new ZoomPathPlanner.Keyframe(0, 1.3, 1900, 1060),
            new ZoomPathPlanner.Keyframe(1.5, 1.3, 1900, 1060),
        };
        var (p1, l1, r1) = ZoomPathPlanner.LeanSegments(other, W, H, 30, 86);
        Assert.Empty(r1);
        Assert.Single(l1);
        Assert.Equal(p0[0].AmpFrom, p1[0].AmpFrom, 3);
        // 正中央：水平瞄准不偏，偏航一格都不挂，只留俯仰——上一版在这里靠"中性方向"特判，现在不需要。
        var centre = new[]
        {
            new ZoomPathPlanner.Keyframe(0, 1.0, 960, 540),
            new ZoomPathPlanner.Keyframe(0.4, 1.3, 960, 540),
            new ZoomPathPlanner.Keyframe(2.0, 1.3, 960, 540),
            new ZoomPathPlanner.Keyframe(2.6, 1.0, 960, 540),
        };
        var (p2, l2, r2) = ZoomPathPlanner.LeanSegments(centre, W, H, 30, 86);
        Assert.Empty(l2);
        Assert.Empty(r2);
        Assert.Equal(3, p2.Count);
    }

    [Fact]
    public void 平移跨过中线时倾角过零而拆给左右两个节点()
    {
        // 一次从左扫到右的平移，中间没有落在中线上的关键帧：倾角必须在段内连续过零。
        var sweep = new[]
        {
            new ZoomPathPlanner.Keyframe(0, 1.3, 0, 540),
            new ZoomPathPlanner.Keyframe(1.0, 1.3, 1920, 540),
        };
        var (pitch, left, right) = ZoomPathPlanner.LeanSegments(sweep, W, H, 30, 86);
        Assert.Single(pitch);                       // 倍率没变，俯仰是平段
        Assert.Single(right);
        Assert.Single(left);
        Assert.Equal(86, right[0].AmpFrom, 3);
        Assert.Equal(0, right[0].AmpTo, 3);
        Assert.Equal(0, left[0].AmpFrom, 3);
        Assert.Equal(86, left[0].AmpTo, 3);
        // 两半严格接得上：过零那一帧左右两个节点都是 0，所以画面是"平着转过去"，不是折一下。
        Assert.Equal(right[0].To, left[0].From, 3);
        Assert.Equal(right[0].OnTo, left[0].OnFrom, 3);
        Assert.Equal(0.5, right[0].To, 3);
    }

    /// <summary>按顶层逗号切滤镜链。表达式里的逗号是参数的一部分，只有单引号外的才算分隔符。</summary>
    private static List<string> SplitFilters(string filter)
    {
        var parts = new List<string>();
        var cur = "";
        var quoted = false;
        foreach (var ch in filter)
        {
            if (ch == '\'') quoted = !quoted;
            if (ch == ',' && !quoted) { parts.Add(cur); cur = ""; continue; }
            cur += ch;
        }
        parts.Add(cur);
        return parts;
    }

    [Fact]
    public void 一个方向一条perspective并且逐帧算角点()
    {
        var keys = Plan([Click(2, 300, 300), Click(12, 1500, 800)], 30);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 30, NoBlur with { TiltPx = 86 });
        var nodes = SplitFilters(filter).Where(s => s.StartsWith("perspective=")).ToList();
        // 三个方向撑死三条：收顶边 + 收左边 + 收右边。收底边在参考片里一次都没出现过，
        // 挂上去只是白占命令行。上一版是「每段运动两条」，二十几段就挂四十多个节点。
        Assert.InRange(nodes.Count, 1, 3);
        foreach (var n in nodes)
        {
            // 没有 eval=frame 的话表达式只算一次，等于回到「整段扣死一个梯形」
            Assert.Contains("eval=frame", n);
            // 收窄量必须成对互补（另一条边 = 边长 - 同一条表达式），于是那一边永远对称收窄、永不出界。
            var corners = n["perspective=".Length..].Split(':')
                .Where(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^[xy]\d='")).ToList();
            Assert.Equal(2, corners.Count);
            var a = corners[0][(corners[0].IndexOf('=') + 1)..].Trim('\'');
            var b = corners[1][(corners[1].IndexOf('=') + 1)..].Trim('\'');
            Assert.True(b == $"{W:0}-{a}" || b == $"{H:0}-{a}", $"两条边不成对：{a} / {b}");
            // perspective 的 sense 默认 source：角一旦出界，那一片直接填黑，「微微倾斜」变成画面角上的黑三角。
            var amps = System.Text.RegularExpressions.Regex.Matches(a, @"(\d+(?:\.\d+)?)[*-]")
                .Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            Assert.NotEmpty(amps);
            Assert.All(amps, v => Assert.InRange(v, 0, 153));
        }
    }

    [Fact]
    public void 倾角的帧号时钟跟着成片帧率走()
    {
        // perspective 挂在 tmix,fps=60 之后，它数到的 on 是 60fps 的帧号。拿超采样的 120 去换帧号，
        // 倾角会在镜头早就停住之后才慢慢收回来——那又是一种抽搐。
        var keys = Plan([Click(2, 300, 300)], 30);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 60, new ZoomOptions { TiltPx = 86 });
        var (pitch, left, right) = ZoomPathPlanner.LeanSegments(keys, W, H, 60, 86);
        Assert.NotEmpty(pitch);
        Assert.Empty(left);
        Assert.Contains(",tmix=frames=3,fps=60,", filter);
        foreach (var s in pitch.Concat(right))
            Assert.Contains($"between(on,{(long)s.OnFrom},{(long)s.OnTo})", filter);
        // enable 罩住整扇放大窗（一开一关会让接缝处硬跳一帧），但全景段必须在门外。
        var nodes = SplitFilters(filter).Where(s => s.StartsWith("perspective=")).ToList();
        Assert.Equal(2, nodes.Count);
        Assert.All(nodes, n => Assert.Contains(":enable='between(t,1.25,4.15)'", n));
    }

    [Fact]
    public void 开了透视档滤镜串仍然装得下命令行()
    {
        var events = new List<InputEvent>();
        // 同样按 6 秒间隔排开，逼出最多的独立放大窗口——透视串最吃长度的那种场景。
        for (var i = 0; i < 30; i++) events.Add(Click(1 + i * 6.0, 200 + (i * 37) % 1500, 300 + (i * 53) % 600));
        var keys = Plan(events, 200);
        var filter = ZoomPathPlanner.BuildZoomFilter(keys, W, H, 60, new ZoomOptions { TiltPx = 86 });
        // 三个方向最多三条，段数由关键帧决定：16 簇 × 每簇两三段，每段一条五次缓动，全挂在三条链里。
        Assert.InRange(SplitFilters(filter).Count(s => s.StartsWith("perspective=")), 1, 3);
        Assert.True(filter.Length < 24000, $"滤镜串 {filter.Length} 字符，Windows 命令行会被截断");
    }

    /// <summary>
    /// 四个角上的点击必须<b>留在画面里</b>。上一版把取景框夹在卡片内容那块矩形里，画布的放大余量
    /// 全部作废：1322×800 的窗口贴到 1920×1080 的画布上，内容宽 1534 而 1.3 倍的取景框宽 1477，
    /// 能走的位置只剩 57px —— 实测四个角的目标点离成片边线只剩 8~23px，3D 档的收边带有 86px，
    /// 那一下点击直接被顶出画面（用户原话「点击边角之后完全捕捉不到鼠标点边角的画面」）。
    /// 现在取景框在整幅画布上走，并给目标留 <see cref="ZoomOptions.EdgeMarginRatio"/> 的边距：
    /// 最坏的一角也还剩百分之几的画幅，多出来的是卡片自己的阴影和一圈背景。
    /// </summary>
    [Theory]
    [InlineData(1.20)]
    [InlineData(1.30)]
    [InlineData(1.60)]
    public void 边角点击必须留在画面里(double zoom)
    {
        const double canvasW = 1920, canvasH = 1080;
        var layout = FFmpegService.FrameLayout.Fit(1322, 800, 1920, 1080);
        var opt = new ZoomOptions();
        var cropW = canvasW / zoom;
        var cropH = canvasH / zoom;
        // 卡片内容矩形的四个角（窗口坐标 → 画布坐标），这就是用户会点到的极端位置
        (double, double)[] corners = [(0, 0), (1321, 0), (0, 799), (1321, 799)];
        foreach (var (wx, wy) in corners)
        {
            var k = layout.OnCanvas(new ZoomPathPlanner.Keyframe(1, zoom, wx, wy));
            var vx = ZoomPathPlanner.ViewportX(k.CenterX, zoom, canvasW, opt.EdgeMarginRatio * cropW);
            var vy = ZoomPathPlanner.ViewportY(k.CenterY, zoom, canvasH, opt.EdgeMarginRatio * cropH);
            // 目标点在成片里的位置（输出像素）
            var ox = (k.CenterX - vx) / cropW * canvasW;
            var oy = (k.CenterY - vy) / cropH * canvasH;
            Assert.InRange(ox, 40, canvasW - 40);
            Assert.InRange(oy, 40, canvasH - 40);
            // 取景框不许出画布（crop 滤镜自己也会这么夹，两边口径要一致）
            Assert.InRange(vx, 0, canvasW - cropW + 0.001);
            Assert.InRange(vy, 0, canvasH - cropH + 0.001);
        }

        // 全屏那一路同样成立：目标离屏幕边只剩几十像素时，镜头贴到屏幕边就是极限，
        // 但绝不能再把目标顶到成片外面去。
        var edge = ZoomPathPlanner.ViewportX(1914, zoom, canvasW, opt.EdgeMarginRatio * cropW);
        Assert.True(edge <= canvasW - cropW + 0.001);
        Assert.True(1914 - edge >= 0);
    }

    /// <summary>
    /// 边距只是"尽量"：目标在画面正中时镜头仍然正对它，不能被边距规则挤出居中位。
    /// </summary>
    [Fact]
    public void 居中目标不受边距影响()
    {
        const double zoom = 1.3, canvas = 1920;
        var margin = new ZoomOptions().EdgeMarginRatio * canvas / zoom;
        Assert.Equal(ZoomPathPlanner.ViewportX(canvas / 2, zoom, canvas),
                     ZoomPathPlanner.ViewportX(canvas / 2, zoom, canvas, margin), 6);
        // 倍率为 1 时取景框就是整幅画面，一个像素都不能挪（透视的 slack 也按这个口径归一）
        Assert.Equal(0, ZoomPathPlanner.ViewportX(1500, 1.0, canvas, margin), 6);
    }

    /// <summary>
    /// 倾角为 0 时 <c>perspective</c> 必须是<b>恒等</b>：角点正好落在它所处理的那一帧的四角上。
    /// 只要角点基准写成了别的尺寸（例如把卡片内容尺寸写在画布尺寸的流上），零倾角也会带一个
    /// 恒定的缩放/位移，而 <c>enable</c> 的门一开一关就是一次硬跳——装机验收里用户报的
    /// 「斜角抽拉的变形」+「返回全屏时抽搐」就是这么来的（3.48）。
    /// </summary>
    [Fact]
    public void 零倾角时透视必须是恒等()
    {
        var flat = new List<ZoomPathPlanner.Keyframe> { new(0.0, 1.0, 900, 500), new(2.0, 1.0, 900, 500) };
        // 全程不放大 → 三个方向一个节点都不挂，滤镜串为空 = 字面意义上的恒等。
        Assert.Equal("", ZoomPathPlanner.BuildTiltFilter(flat, 1686, 1080, 60,
            new ZoomOptions { TiltPx = 64 }, destination: true));

        var zoomed = new List<ZoomPathPlanner.Keyframe>
        {
            new(0.0, 1.0, 900, 500), new(2.0, 1.3, 1500, 900), new(4.0, 1.0, 900, 500),
        };
        var tilt = ZoomPathPlanner.BuildTiltFilter(zoomed, 1686, 1080, 60,
            new ZoomOptions { TiltPx = 64 }, destination: true);
        Assert.Contains("sense=destination", tilt);
        // 跨度用的是<b>传进去的那一帧</b>的边长：调用方给谁，角点就落在谁的四角上。
        Assert.Contains("1686-", tilt);
        Assert.DoesNotContain("1920", tilt);
    }
}
