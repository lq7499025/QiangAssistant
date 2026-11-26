namespace QiangAssistant.Tools.Media;

using QiangAssistant.Core;

public enum InputEventKind
{
    /// <summary>鼠标按下（左/右/中键）。</summary>
    Click,
    /// <summary>键盘按下（会打字的那些键）。</summary>
    Key,
    /// <summary>按住左键拖出来的一次框选。观众要看的是被圈住的那块区域，不是一个点。</summary>
    Selection,
}

/// <summary>
/// 录制期间的一次用户动作。Time 是录制开始后的秒数，X/Y 是【画面内】像素
/// （已经减掉录制区域左上角，多屏时原点可能不在 0,0）。
/// Selection 时 X/Y 与 X2/Y2 是拖出的矩形两个对角，顺序不定，也可能超出录制区域。
/// </summary>
public readonly record struct InputEvent(
    double Time, InputEventKind Kind, int X, int Y, int X2 = 0, int Y2 = 0);

/// <summary>动态缩放的节奏参数。</summary>
public sealed record ZoomOptions
{
    public double MaxZoom { get; init; } = 1.30;
    /// <summary>
    /// 从全景推到放大的时间。<b>0.75 是量出来的，不是拍的</b>：拿同一把尺子（tools/motion-profile.py
    /// 的逐帧配准，已过合成片自检）把五部 FocuSee 参考片切成「一次次镜头动作」，每次动作的时长是
    /// 0.7~2.2 秒、中位 0.9~1.3 秒；我们当时是 0.33~0.57 秒、峰加速度最高 169（参考片 ≤53）。
    /// 推进比参考片快一倍就是「抽一下」的主要来源。上限受 LeadSec 的夹子（MergeGapSec/2）约束。
    /// </summary>
    public double RampInSec { get; init; } = 0.75;
    /// <summary>
    /// 镜头比动作**早多少秒开始移动**。默认等于 <see cref="RampInSec"/>，于是推进刚好在动作那一刻到位——
    /// 观众先看到镜头移过去、再看到那一下点击，这才是"注意力在那里"的自然读法。
    /// Planning 是录完之后跑的，目标点早就知道了，提前动不需要预测。
    /// 设 0 退回旧行为（动作那一刻才开始推，永远滞后一截）。
    /// 不能大于 MergeGapSec 的一半左右，否则同一会话里两下的平移会撞在上一段的到位时刻上。
    /// </summary>
    public double LeadSec { get; init; } = 0.75;
    /// <summary>一段操作里最后一个动作之后再停留多久开始缩回。</summary>
    public double HoldSec { get; init; } = 1.35;
    /// <summary>退回全景的时间。和推进同量级（参考片退出来也要一秒上下），比推进略快是收势该干脆。</summary>
    public double RampOutSec { get; init; } = 0.80;
    /// <summary>两个动作间隔小于此值算同一段操作，合成一个放大窗口。</summary>
    public double MergeGapSec { get; init; } = 1.50;
    /// <summary>
    /// 空档不超过这个长度的两簇算同一段操作：镜头停在放大态直接平移过去，不退回全景。
    /// 每次点击都「推近—退回—再推近」就是不丝滑的全部原因，主流实现一律是 hold 住再 pan。
    /// 比 MergeGapSec 宽，因为合并决定的是「看同一个地方」，而这个决定的是「观众还在这段操作里」。
    /// <b>2.5 放宽到 5.0 也是量出来的</b>：参考片把镜头挂在放大态的时长占全片 88~97%，我们只有 48%
    /// ——差的那一半全花在退回全景再推上来上。参考片里两次镜头动作之间最长的空档是 3.6 秒，仍然挂着。
    /// </summary>
    public double SessionGapSec { get; init; } = 5.00;
    /// <summary>
    /// 保持放大时，镜头从一个点到下一个点的平移时间。
    /// 0.45 的时候一次跨半屏的平移量出峰速 208px/步、峰加速 146（参考片同类动作 ≤85 / ≤53），
    /// 也就是「点边角那一下」最容易被甩出去的那一段走得最猛。放慢到 0.9 秒后落回参考片区间。
    /// </summary>
    public double PanSec { get; init; } = 0.90;
    /// <summary>放大窗口上限。ffmpeg 的滤镜串整条挂在命令行上，超过 3 万字会直接被系统截断。</summary>
    public int MaxClusters { get; init; } = 16;
    /// <summary>短于此长度的录屏不值得折腾。</summary>
    public double MinDurationSec { get; init; } = 1.0;
    /// <summary>
    /// 放大段的锐化强度。0 表示不锐化。
    /// <b>从 0.15 降到 0.05 是用户看着"过度锐化"改的</b>：边框成片里总放大倍率是 1.16（卡片贴画布）×1.6（镜头）
    /// ＝ 1.86 倍，1:1 以上的像素全是插值来的，unsharp 救不回细节，只会把插值振铃和母带压缩环一起抠硬。
    /// 同一段文字按真实链路放大 1.86 倍对比，0.15 与 0 的差别本来就很小，代价却是笔画发硬发亮。
    /// </summary>
    public double SharpenAmount { get; init; } = 0.05;
    /// <summary>
    /// 渲染倍率（4K 导出 = 2）：锐化的<b>核尺寸和强度都要跟着画布翻倍</b>，否则等于没锐化。
    /// 拿真实母带在显示尺寸上量过（4K 档缩回 1080 再比，亮度/色度 = 平均梯度）：
    /// 无损放大参考 15.35 / 0.343，1080 档 <c>5:5:0.05</c> 是 15.83 / 0.167，
    /// 4K 档沿用 <c>5:5:0.05</c> 只有 <b>14.29</b> / 0.281 —— 色度确实实打实翻倍了，
    /// 但亮度比"什么都不做"还软：同一个 5×5 核在 4K 上覆盖的空间频率只有 1080 那一档的一半，
    /// 播放时再被 2:1 降采样平均掉。改成 <c>11:11:0.30</c> 后亮度 15.91（追平 1080 档）而色度不掉。
    /// </summary>
    public int SharpenRenderScale { get; init; } = 1;
    /// <summary>
    /// 框选区域四周留的边距（画面像素）。贴着边放大看起来像是在裁切。
    /// </summary>
    public double SelectionPaddingPx { get; init; } = 48;
    /// <summary>
    /// 动态模糊的时域采样数：整条链按 fps×该值 渲染，再平均回 fps，相当于把快门开满一整帧。
    /// 实测 3（90fps）是连续的拖影，2 太淡看不出来，5 会把推近途中的小字彻底抹掉。小于 2 即不做模糊。
    /// </summary>
    public int MotionBlurSamples { get; init; } = 3;
    /// <summary>
    /// 目标点离取景框边线的最小距离（占取景框边长的比例）。
    /// <b>这个量是「点击边角却整个没录到」的根因</b>：取景框只能夹在画面里，目标贴着边时
    /// 镜头能做到最好的就是把目标顶在取景框的边线上——差一两个像素，再被 3D 透视的收边一带，
    /// 那一下点击就彻底在画外（本机实测：卡片的四个角各方向只剩 8~23px 的余量，而透视的边带是 86px）。
    /// 0.08 是跟着 3D 档的收边比例取的：目标留在收边带以内才谈得上"看得见"。
    /// 装不下这么多彩蛋时按能给的最大余量走，绝不为了边距把目标挤出取景框。
    /// </summary>
    public double EdgeMarginRatio { get; init; } = 0.08;

    /// <summary>
    /// 3D 运镜的透视强度（画面高度的像素，收边量与该边长度之比就是它的百分比）。
    /// 见 <see cref="ZoomPathPlanner.BuildTilt"/>：倾角是放大程度和水平瞄准偏移的连续函数，
    /// 全景段严格为 0，推到点击上时满幅并<b>挂住</b>一整段，退回时缓出。
    /// 曾经按"只有停在目标点那段才倾"实现（幅度还再对折），装机读起来就是「呆」——
    /// 参考片量出来的是持续形变而不是脉冲，所以这一版按它改；「推近退回时别乱倾」的诉求
    /// 由"随放大程度缓入缓出"来满足，途中的量本来就小。0 = 不做 3D。
    /// </summary>
    public double TiltPx { get; init; } = 0;

    /// <summary>
    /// 设置 → 节奏参数。倍率要按录制分辨率封顶：放大就是从母带上裁一小块再撑回去，
    /// 1080p 源拉到 2 倍以上文字就开始软，市场给的可用区间是 1080p 1.5~2.0、2K 2.0、4K 3.0。
    /// </summary>
    public static ZoomOptions FromSettings(AppSettings? s, double width, double height)
    {
        var o = new ZoomOptions();
        if (s is null) return o;
        var cap = width switch { >= 3200 => 3.0, >= 2200 => 2.2, _ => 2.0 };
        var lead = Math.Clamp(s.RecordingLeadSec, 0, o.MergeGapSec / 2);
        return o with
        {
            MaxZoom = Math.Clamp(Math.Min(s.RecordingZoomLevel, cap), 1.05, 4.0),
            // 提前量不能吃到合并阈值的一半以上，否则同一会话里两下的平移会撞上上一段的到位时刻。
            LeadSec = lead,
            // 推进时长跟着提前量走：两者是同一件事的两个说法（镜头要在点击那一刻<b>停稳</b>），
            // 各调各的就会「点击正好发生在画面滑得最快的那一瞬间」。用户把提前量调小到底时，
            // 推进也不短于 0.55 秒——再快就不是缓动而是弹一下。
            RampInSec = Math.Max(lead, 0.55),
            // 60fps 母带只需要 2 倍超采样：拖影要凑满一帧的快门，2 个 1/60 秒子帧就已经是 1/60 秒了。
            // 照抄 3 倍的话整条离线链按 180fps 渲染，时间翻三倍、60fps 下的差别肉眼看不出来。
            MotionBlurSamples = s.RecordingMotionBlur ? (s.RecordingFps >= 60 ? 2 : o.MotionBlurSamples) : 0,
            // 倾角按高度走，强度由设置给（画面高度的百分比）。收顶边换算成宽度像素是
            // tiltPx×W/H，于是顶边收窄比例 = 2×百分比，与分辨率无关：8% 就是参考片量到的 0.83。
            TiltPx = s.RecordingZoomStyle == "3d"
                ? Math.Round(height * Math.Clamp(s.RecordingTiltPercent, 0, 20) / 100)
                : 0,
        };
    }
}

/// <summary>
/// 录屏动态缩放的路径规划：把一串点击/打字/框选事件变成一组 (时间, 倍率, 中心点) 关键帧，
/// 再序列化成 ffmpeg scale+crop 的逐帧表达式。纯函数，不碰进程也不碰磁盘。
/// </summary>
public static class ZoomPathPlanner
{
    public readonly record struct Keyframe(double Time, double Zoom, double CenterX, double CenterY);

    private sealed record Cluster(double T0, double T1, double Cx, double Cy, int Weight, double Zoom);

    public static List<Keyframe> Plan(
        IReadOnlyList<InputEvent> events, double duration, double width, double height, ZoomOptions? options = null)
    {
        var opt = options ?? new ZoomOptions();
        var keys = new List<Keyframe>();
        if (duration < opt.MinDurationSec || width < 2 || height < 2) return keys;

        var evs = events
            .Where(e => e.Time >= 0 && e.Time <= duration && InFrame(e, width, height))
            .OrderBy(e => e.Time)
            .ToList();
        if (evs.Count == 0) return keys;

        var clusters = Clusterize(evs, opt.MergeGapSec, width, height, opt);
        // 框到整屏的那种"框选"其实是全选，算出来的倍率就是 1，留着只会白占滤镜长度。
        clusters.RemoveAll(c => c.Zoom <= 1.001);
        if (clusters.Count == 0) return keys;
        // 动作太密时留下最忙的几处，而不是前几处——后面那段可能整段都是空转。
        if (clusters.Count > opt.MaxClusters)
            clusters = clusters.OrderByDescending(c => c.Weight).ThenBy(c => c.T0).Take(opt.MaxClusters)
                .OrderBy(c => c.T0).ToList();

        double prevEnd = 0;
        for (var i = 0; i < clusters.Count;)
        {
            // 先把同一段操作（空档 <= SessionGapSec）的簇攒成一个会话，整段只进一次、只出一次。
            var j = i;
            while (j + 1 < clusters.Count && clusters[j + 1].T0 - clusters[j].T1 <= opt.SessionGapSec) j++;

            var first = clusters[i];
            // 提前 LeadSec 起推：LeadSec == RampInSec 时到位正好落在第一下动作上。
            var start = Math.Min(Math.Max(first.T0 - opt.LeadSec, 0), duration);
            if (start - prevEnd > 0.05)
                Push(keys, prevEnd, 1.0, first.Cx, first.Cy, duration);
            else
                start = prevEnd; // 紧接着上一次放大：不回全景，直接把中心挪过去

            Push(keys, start, 1.0, first.Cx, first.Cy, duration);
            Push(keys, Math.Min(start + opt.RampInSec, duration), first.Zoom, first.Cx, first.Cy, duration);

            for (var k = i + 1; k <= j; k++)
            {
                // 组内不退回全景：在下一次动作那一刻起平移，倍率跟着区域大小一起渐变，
                // 所以「点旁边一下」是一段平滑的横移，而不是「弹回全屏再弹过来」。
                var from = clusters[k - 1];
                var to = clusters[k];
                // 平移同样提前起，而且<b>提前整个平移时长</b>：镜头要在这一下面<b>之前</b>就停稳。
                // 原来按 LeadSec（0.40）起、PanSec（0.45）走完，到位时刻落在动作之后 0.05 秒——
                // 于是每一点击都正好发生在画面滑得最快的那一瞬间，读起来就是"抽一下"。
                var panFrom = Math.Max(to.T0 - Math.Max(opt.LeadSec, opt.PanSec), 0);
                Push(keys, Math.Min(panFrom, duration), from.Zoom, from.Cx, from.Cy, duration);
                Push(keys, Math.Min(panFrom + opt.PanSec, duration), to.Zoom, to.Cx, to.Cy, duration);
            }

            var last = clusters[j];
            var hold = Math.Min(Math.Max(last.T1 + opt.HoldSec, start + opt.RampInSec + 0.1), duration);
            var end = Math.Min(hold + opt.RampOutSec, duration);
            Push(keys, hold, last.Zoom, last.Cx, last.Cy, duration);
            Push(keys, end, 1.0, last.Cx, last.Cy, duration);
            prevEnd = end;
            i = j + 1;
        }
        Push(keys, duration, 1.0, clusters[^1].Cx, clusters[^1].Cy, duration);
        return keys;
    }

    private static List<Cluster> Clusterize(
        List<InputEvent> sorted, double mergeGap, double width, double height, ZoomOptions opt)
    {
        var list = new List<Cluster>();
        var run = new List<InputEvent> { sorted[0] };
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].Time - run[^1].Time > mergeGap)
            {
                list.Add(ToCluster(run, width, height, opt));
                run.Clear();
            }
            run.Add(sorted[i]);
        }
        list.Add(ToCluster(run, width, height, opt));
        return list;
    }

    private static Cluster ToCluster(
        List<InputEvent> run, double width, double height, ZoomOptions opt)
    {
        // 均值：打字时鼠标不动、点击时只有一个点，两种情况都落在真正操作的位置上。
        var cx = run.Average(e => e.X);
        var cy = run.Average(e => e.Y);
        var zoom = opt.MaxZoom;

        var regions = run.Where(e => e.Kind == InputEventKind.Selection).ToList();
        if (regions.Count > 0)
        {
            // 一簇里有框选就以那块区域为准：中心落在区域正中，倍率由区域大小反推。
            double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
            foreach (var rc in regions.Select(e => SelectionRect(e, width, height)!.Value))
            {
                l = Math.Min(l, rc.L);
                t = Math.Min(t, rc.T);
                r = Math.Max(r, rc.R);
                b = Math.Max(b, rc.B);
            }
            cx = (l + r) / 2;
            cy = (t + b) / 2;
            zoom = FitZoom(r - l, b - t, width, height, opt);
        }
        return new Cluster(run[0].Time, run[^1].Time, cx, cy, run.Count, zoom);
    }

    /// <summary>
    /// 框选矩形夹回画面内；整块都在画面外（副屏上框选）时返回 null。
    /// 拖拽的两个对角点顺序不定，所以这里顺手归一化。横着框一行字时高度可能是 0，不能当成退化丢弃。
    /// </summary>
    public static (double L, double T, double R, double B)? SelectionRect(InputEvent e, double width, double height)
    {
        double l = Math.Min(e.X, e.X2), r = Math.Max(e.X, e.X2);
        double t = Math.Min(e.Y, e.Y2), b = Math.Max(e.Y, e.Y2);
        if (r < 0 || l > width - 1 || b < 0 || t > height - 1) return null;
        return (Math.Clamp(l, 0, width - 1), Math.Clamp(t, 0, height - 1),
                Math.Clamp(r, 0, width - 1), Math.Clamp(b, 0, height - 1));
    }

    /// <summary>
    /// 区域目标要整块装进放大后的窗口，所以倍率由区域尺寸反推：两轴里更紧的那个说了算，
    /// 再封顶在 MaxZoom（选一个字不值得贴到脸上）。区域比画面还大时得到 1.0，也就是不放大。
    /// </summary>
    private static double FitZoom(double w, double h, double width, double height, ZoomOptions opt)
    {
        var pad = opt.SelectionPaddingPx;
        return Math.Clamp(Math.Min(width / (w + 2 * pad), height / (h + 2 * pad)), 1.0, opt.MaxZoom);
    }

    private static bool InFrame(InputEvent e, double width, double height) =>
        e.Kind == InputEventKind.Selection
            ? SelectionRect(e, width, height) is not null
            : e.X >= 0 && e.X < width && e.Y >= 0 && e.Y < height;

    /// <summary>
    /// 关键帧时间必须严格递增，否则分段插值会除以 0。
    /// 相邻关键帧至少要隔 <see cref="MinSegSec"/>：连点比 PanSec 还密时，平移的到位时刻会挤到
    /// 上一段的里面去，原来只隔 1 毫秒等于让镜头在<b>一帧之内</b>横挪半个屏幕——那就是"抽一下"。
    /// </summary>
    private const double MinSegSec = 0.05;

    private static void Push(List<Keyframe> keys, double t, double z, double cx, double cy, double duration)
    {
        t = Math.Clamp(t, 0, duration);
        if (keys.Count > 0)
        {
            var last = keys[^1];
            if (Math.Abs(last.Zoom - z) < 1e-3 && Math.Abs(t - last.Time) < 1e-3) return;
            if (t < last.Time + MinSegSec) t = last.Time + MinSegSec;
        }
        if (t > duration) return;
        keys.Add(new Keyframe(t, z, cx, cy));
    }

    /// <summary>
    /// 关键帧 → 整条 -vf 滤镜串。放大这件事刻意不用 zoompan：它内部的重采样写死双线性、不暴露 flags，
    /// 1.3 倍放大后文字边缘比 lanczos 软 4~11%（实测，见 HANDOFF 3.32）。改成「整帧按倍率 lanczos 放大 +
    /// 定尺寸 crop 取景」，倍率就是 scale 的输出宽度，取景框在放大后的坐标系里算 x/y，
    /// 于是三条通道（w/x/y）各自是一条按帧号分段的五次缓动表达式。
    /// <c>h=-2</c> 让高度跟着宽度等比走并保证偶数，省掉第四条表达式。
    /// 时间用输出帧号换算，所以串首先用 fps 把母带补成定帧率。全景段倍率恒为 1，
    /// scale 是 1:1 的 lanczos（等价于原样拷贝）、crop 落在原点，画面一个像素都不动。
    /// 开了动态模糊时整条按 fps×采样数 渲染再时域平均回 fps。放大段后面再挂一个按时间门控的 unsharp。
    /// </summary>
    public static string BuildZoomFilter(
        IReadOnlyList<Keyframe> keys, double width, double height, int fps, ZoomOptions? options = null)
    {
        var opt = options ?? new ZoomOptions();
        // 一个关键帧都没有 = 没有值得推近的地方（比如只录了一块区域，而动作全在区域外）。
        // 没有点就没有分段，往下走到 Piecewise 会去取空列表的最后一项，当场炸给「停止录屏」。
        if (keys.Count == 0) return "";
        var filter = BuildCameraFilter(keys, width, height, fps, opt);
        // 动态模糊不能挂 enable：这个 nightly 的 tmix 一走时间线门控，输出的帧直接串色
        // （实测 R15/G177/B8，门内门外一样坏）。改成整条按 3 倍帧率跑再平均——镜头停住的段落
        // 相邻子帧本来就一模一样，平均完仍是原帧，只有真正在推近/退回的那零点几秒被拖出方向性拖影。
        // 倾角排在时域平均之后（否则拖影被它重新拉变形）、锐化之前（先形变再提边）。
        var tilt = BuildTiltFilter(keys, width, height, fps, opt);
        if (tilt.Length > 0) filter += "," + tilt;
        var sharpen = BuildSharpenFilter(keys, opt);
        return sharpen.Length > 0 ? filter + "," + sharpen : filter;
    }

    /// <summary>
    /// 镜头本体：补定帧率 → 整帧按倍率 lanczos 放大 → 定尺寸 crop 取景 →（可选）时域平均回原帧率。
    /// 刻意不含透视和锐化：窗口成片那一路的透视要挂在<b>卡片这一层</b>上（背景不能跟着一起歪），
    /// 锐化要挂在最终画面上，所以它们由调用方各自挑位置拼。
    /// 取景框在整幅画面上走，并给目标点留出 <see cref="ZoomOptions.EdgeMarginRatio"/> 的边距——
    /// 理由和数字见 <see cref="Viewport"/>。
    /// </summary>
    public static string BuildCameraFilter(
        IReadOnlyList<Keyframe> keys, double width, double height, int fps, ZoomOptions? options = null)
    {
        var opt = options ?? new ZoomOptions();
        if (keys.Count == 0) return "";
        var blur = opt.MotionBlurSamples >= 2 ? opt.MotionBlurSamples : 1;
        var rate = fps * blur;
        var t = $"n/{rate}";
        var ws = keys.Select(k => (k.Time, Val: width * k.Zoom)).ToList();
        // 取景框在放大后的坐标系里：源上的窗口左上角乘回倍率就是它。
        var xs = keys.Select(k => (k.Time,
            Val: ViewportX(k.CenterX, k.Zoom, width, opt.EdgeMarginRatio * width / k.Zoom) * k.Zoom)).ToList();
        var ys = keys.Select(k => (k.Time,
            Val: ViewportY(k.CenterY, k.Zoom, height, opt.EdgeMarginRatio * height / k.Zoom) * k.Zoom)).ToList();
        // gdigrab 丢帧时母带是准 VFR 的（实测 55.7 秒只有 1597 帧 = 28.65fps），而下面的表达式一律按
        // 帧号换算时间。不先补成定帧率，帧号就会一路落后于真实时钟，55 秒的片子末尾能差出 2.5 秒，
        // 镜头会比动作提前一大截。fps 滤镜把丢掉的帧复制回来，成片时长也就和母带一致了。
        var filter = $"fps={rate},scale=w='{Piecewise(ws, t)}':h=-2:flags=lanczos:eval=frame"
                     + $",crop={Num(width)}:{Num(height)}:x='{Piecewise(xs, t)}':y='{Piecewise(ys, t)}'";
        return blur > 1 ? filter + $",tmix=frames={blur},fps={fps}" : filter;
    }

    /// <summary>放大段的锐化。全程不放大（没有放大窗口）时返回空串。</summary>
    public static string BuildSharpenFilter(IReadOnlyList<Keyframe> keys, ZoomOptions? options = null)
    {
        var opt = options ?? new ZoomOptions();
        var gate = ZoomedWindows(keys);
        if (opt.SharpenAmount <= 0 || gate is null) return "";
        // 核尺寸随画布翻倍（5 → 11，unsharp 只吃奇数）；强度按 rs² 抵掉"同一个核在更大画布上
        // 覆盖更细的空间频率"，再 ×1.5 补回降采样平均掉的那一刀。倍率 1 时一个字都不变。
        var rs = Math.Max(1, opt.SharpenRenderScale);
        var m = 5 * rs + (5 * rs % 2 == 0 ? 1 : 0);
        var amt = rs == 1 ? opt.SharpenAmount : opt.SharpenAmount * rs * rs * 1.5;
        return $"unsharp={m}:{m}:{Num(amt)}:{m}:{m}:0.0:enable='{gate}'";
    }

    /// <summary>
    /// 3D 档的透视：倾角<b>跟着镜头状态连续走</b>，不再是"停在原地才倾一下"的脉冲。
    /// 上一版被判为「呆」，所以对 FocuSee 参考片逐帧解单应矩阵量了它的真实相机（HANDOFF 3.44）：
    /// 1) 倾斜在放大到位后<b>持续存在</b> 1.3 秒以上，不是推近途中掠一下；
    /// 2) 与镜头速度<b>不相关</b>（corr(倾, |d倍率|)=0.20、corr(倾, |d中心|)=0.39），所以不是"运动才倾"；
    /// 3) 只在镜头回到整屏中立时<b>严格为 0</b>，其余时候随放大程度连续起伏，全程看不出拐点；
    /// 4) 俯仰<b>从不反向</b>：远边一直是顶边（平面往后倒），只有偏航两边都会；
    /// 5) 两个轴<b>同时</b>在动（真正的任意四边形），不是一单一边的梯形；
    /// 6) 幅度：顶/底边长比低到 0.74~0.83，左/右边长比 0.79~1.34。
    /// 于是把倾角直接写成镜头的函数：`dev` = 放大程度（1 倍 0，1.25 倍满），
    /// 俯仰恒为收顶边 = dev × 设置幅；偏航 = dev × 设置幅 × 镜头水平偏移（看右收左、看左收右）。
    /// 对边长比是不随分辨率变的量，而收边量 d 与该边的比就是 2×设置百分比，所以 8% 落在
    /// 参考片的 0.831 上——上一版的 43px（对折过）只到 0.92，差的就是这一倍。
    /// 每对相邻关键帧之间用升余弦缓动，两端一阶导为 0，接缝处速度不突变；倍率、取景框那两条
    /// 通道用五次 smootherstep（二阶也连续），这里不换：同样形状每段要多 40 个字符，
    /// 三条通道叠起来会把命令行顶到 3 万字上限。
    /// 只挂三个节点：收底边在参考片里从未出现，留着只会白占命令行。
    /// 角点始终取在画面<b>之内</b>，出界那一片要么填黑要么干脆没有。
    /// </summary>
    /// <param name="destination">
    /// 那四个角点读在哪一侧。<b>false</b>（源侧，滤镜默认）= 把画面里的一块梯形拉满整帧：轮廓不动、
    /// 内容被撑出去——全屏录制只有内容可看，只能这么办。<b>true</b>（目标侧）= 卡片自己的四个角落
    /// 到哪儿就在哪儿，轮廓真的转起来，转出去的那一片由这一层的 alpha 镂空。
    /// 窗口成片要的是后者：参考片逐帧量下来背景是<b>一动不动的</b>（同一块背景像素在 t=0.5 和 t=3
    /// 完全相同），只有卡片在缩放和翻转；把透视挂在贴好边框的整幅画面上，就等于让背景替卡片一起缩，
    /// 推到边角时多出来的那一片被撑成满幅的内容挤掉——用户原话「点击边缘的时候，因为有一定的 3D
    /// 缩放，就直接出画了内容」。
    /// </param>
    public static string BuildTiltFilter(
        IReadOnlyList<Keyframe> keys, double width, double height, int fps, ZoomOptions? options = null,
        bool destination = false)
    {
        var opt = options ?? new ZoomOptions();
        if (opt.TiltPx <= 0) return "";
        var (pitch, left, right) = LeanSegments(keys, width, height, fps, opt.TiltPx, opt.EdgeMarginRatio);
        return string.Join(",", new[]
        {
            Side(pitch, "x0", "x1", Num(width), destination),
            Side(left, "y0", "y2", Num(height), destination),
            Side(right, "y1", "y3", Num(height), destination),
        }.Where(s => s.Length > 0));
    }

    /// <summary>
    /// 一个方向的 perspective：把那一对边往画面里收若干像素，另外两个角点用滤镜默认值（正好是平面）。
    /// 收顶边改 x0/x1、收左边改 y0/y2、收右边改 y1/y3。整条幅度恒为 0 的方向一个节点都不挂。
    /// </summary>
    private static string Side(List<TiltSegment> segs, string nearA, string nearB, string span, bool destination)
    {
        if (segs.Count == 0) return "";
        var chain = Chain(segs);
        return $"perspective={nearA}='{chain}':{nearB}='{span}-{chain}'"
             + $":interpolation=cubic:eval=frame:enable='{Enable(segs)}'"
             + (destination ? ":sense=destination" : "");
    }

    /// <summary>
    /// enable 窗按「接着的段」合并成几扇，而不是从第一扇罩到最后一扇：全景间隙里的帧本来就该原样
    /// 通过，让 perspective 在那儿空转等于对整帧做一次恒等四边形重采样，白丢一点锐度。
    /// 相邻判据用帧号，所以过零拆出来的两半仍然在同一扇里（门一开一关会让接缝处硬跳一帧）。
    /// </summary>
    private static string Enable(List<TiltSegment> segs)
    {
        var runs = new List<(double From, double To, double OnTo)> { (segs[0].From, segs[0].To, segs[0].OnTo) };
        foreach (var s in segs.Skip(1))
        {
            if (s.OnFrom <= runs[^1].OnTo + 1)
                runs[^1] = (runs[^1].From, s.To, s.OnTo);
            else runs.Add((s.From, s.To, s.OnTo));
        }
        return string.Join("+", runs.Select(r => $"between(t,{F4(r.From)},{F4(r.To)})"));
    }

    /// <summary>一段镜头状态里的倾角：时间窗 [From,To] 换算成 perspective 自己的帧号，两端幅值各自给定。</summary>
    public readonly record struct TiltSegment(
        double From, double To, double OnFrom, double OnTo, double AmpFrom, double AmpTo);

    /// <summary>
    /// 若干段 → 逐帧角点表达式（帧号算时间，省掉每段都要写的除数）。
    /// 段的两端同幅值就写常数（停留窗里整段倾角不变，这正是参考片读起来"挂得住"的原因）。
    /// </summary>
    private static string Chain(List<TiltSegment> segs)
    {
        var expr = "0";
        for (var i = segs.Count - 1; i >= 0; i--)
        {
            var s = segs[i];
            var a = F0(s.OnFrom);
            var span = F0(Math.Max(1, s.OnTo - s.OnFrom));
            // 和镜头三条通道同一条五次缓动（见 Piecewise）。原来是半余弦：两端一阶导为 0 但二阶导不是，
            // 于是倍率/平移已经停稳的那一刻，倾角还在拐它的弯——3D 档收尾那一下就是这里来的。
            // 幅值朝 0 收的那段不必单列分支：AmpTo=0 走下面的通式就是 1-ease，同样两端平。
            var ease = $"st(0,(on-{a})/{span})*pow(ld(0),2)*(ld(0)*(ld(0)*6-15)+10)";
            var inside = s.AmpFrom == s.AmpTo ? Num(s.AmpFrom)
                : s.AmpFrom == 0 ? $"{Num(s.AmpTo)}*{ease}"
                : s.AmpTo > s.AmpFrom
                    ? $"{Num(s.AmpFrom)}+{Num(s.AmpTo - s.AmpFrom)}*{ease}"
                    : $"{Num(s.AmpFrom)}-{Num(s.AmpFrom - s.AmpTo)}*{ease}";
            expr = $"if(between(on,{a},{F0(s.OnTo)}),{inside},{expr})";
        }
        return expr;
    }

    /// <summary>
    /// 逐关键帧算出倾角状态，再连成段。俯仰只看放大程度（`dev`），偏航还看<b>成片里看到的</b>
    /// 取景框中心偏哪一边——拿 <see cref="ViewportX"/> 夹逼之后的结果而不是名义中心，
    /// 贴着画面边看时镜头其实没偏多少，方向跟着骗人就又成了乱折。
    /// 倍率回到 1 时 dev 就是 0，所以全景段不需要任何特判：倾角天然严格为 0。
    /// </summary>
    public static (List<TiltSegment> Pitch, List<TiltSegment> Left, List<TiltSegment> Right)
        LeanSegments(IReadOnlyList<Keyframe> keys, double width, double height, int fps, double tiltPx,
            double marginRatio = 0)
    {
        var (pitch, left, right) = (new List<TiltSegment>(), new List<TiltSegment>(), new List<TiltSegment>());
        if (keys.Count < 2 || tiltPx < 1) return (pitch, left, right);

        // 收顶边（恒正，单位是宽度像素）和带符号偏航（正=镜头偏右=收左边，单位是高度像素）。
        // 两条都换算成各自那条边的像素，这样同一个设置百分比在两个方向上"看起来一样斜"。
        var amp = new double[keys.Count];
        var yaw = new double[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            var dev = Math.Clamp((k.Zoom - 1) / FocusKnee, 0, 1);
            amp[i] = Edge(dev * tiltPx * width / height);
            // 取景框中心（不是左上角）相对整屏中立的偏移。按「这个倍率下最多能偏多少」归一：
            // 倍率 1.3 时取景框中心最多离开中线 221px，那就是满偏。用半屏归一的话满偏只能到 0.23，
            // 偏航弱到看不见——参考片停在目标点上时左/右边长比是 0.79~1.34，也就是满幅偏航。
            // 倍率回 1 时 slack 就是 0，dev 也是 0，两边同时归零，不会有除不尽的那一档。
            var cx = ViewportX(k.CenterX, k.Zoom, width, marginRatio * width / k.Zoom) + width / k.Zoom / 2;
            var slack = (width - width / k.Zoom) / 2;
            var ox = slack < 1 ? 0 : Math.Clamp((cx - width / 2) / slack, -1, 1);
            yaw[i] = Edge(dev * tiltPx * ox);
        }

        for (var i = 0; i + 1 < keys.Count; i++)
        {
            var (from, to) = (keys[i].Time, keys[i + 1].Time);
            var (onFrom, onTo) = (Math.Round(from * fps), Math.Round(to * fps));
            Add(pitch, from, to, onFrom, onTo, amp[i], amp[i + 1]);
            // 偏航带符号，收哪一边由符号决定，所以过零的那一段要按两端的符号分开挂。
            if (yaw[i] == 0 && yaw[i + 1] == 0) continue;
            var near = (yaw[i] != 0 ? yaw[i] : yaw[i + 1]) > 0 ? left : right;
            if (yaw[i] * yaw[i + 1] >= 0)
            {
                Add(near, from, to, onFrom, onTo, Math.Abs(yaw[i]), Math.Abs(yaw[i + 1]));
                continue;
            }
            // 平移跨过整屏中线：倾角在这一段里过零。按线性插值找出过零帧，两半分给左右两个节点——
            // 过零处两边都是 0，镜头从中立一侧扫到另一侧时读起来就是"平着转过去"，不是折一下。
            var mid = from + (to - from) * (yaw[i] / (yaw[i] - yaw[i + 1]));
            var onMid = Math.Round(mid * fps);
            Add(yaw[i] > 0 ? left : right, from, mid, onFrom, onMid, Math.Abs(yaw[i]), 0);
            Add(yaw[i + 1] > 0 ? left : right, mid, to, onMid, onTo, 0, Math.Abs(yaw[i + 1]));
        }
        return (pitch, left, right);
    }

    /// <summary>
    /// 追加一段：全 0 的段干脆不写（表达式兜底就是 0），紧接上一段的同幅值平段直接续尾巴——
    /// 一次停留有好几个同状态关键帧，拆成三段就白写三遍表达式。
    /// </summary>
    private static void Add(List<TiltSegment> list, double from, double to,
        double onFrom, double onTo, double a0, double a1)
    {
        if (onTo <= onFrom || (a0 == 0 && a1 == 0)) return;
        if (list.Count > 0)
        {
            var last = list[^1];
            if (last.AmpFrom == last.AmpTo && last.AmpTo == a0 && a0 == a1 && Math.Abs(last.To - from) < 1e-6)
            {
                list[^1] = last with { To = to, OnTo = onTo };
                return;
            }
        }
        list.Add(new TiltSegment(from, to, onFrom, onTo, a0, a1));
    }

    /// <summary>亚像素的收边看不见，却要为它写一整段表达式；不足 1px 就当不倾。带符号，按绝对值判。</summary>
    private static double Edge(double px) => Math.Abs(px) < 1 ? 0 : Math.Round(px);

    /// <summary>放大到什么程度算"完全聚焦"。1.25 倍对默认 1.3 倍上限，也就是推到位就是满幅。</summary>
    private const double FocusKnee = 0.25;

    /// <summary>放大时间窗，形如 between(t,0.8,2.6)+between(t,5,7.2)；全程不放大时返回 null。</summary>
    public static string? ZoomedWindows(IReadOnlyList<Keyframe> keys, double eps = 1.001)
    {
        var windows = new List<(double From, double To)>();
        for (var i = 0; i + 1 < keys.Count; i++)
        {
            if (keys[i].Zoom <= eps && keys[i + 1].Zoom <= eps) continue;
            if (windows.Count > 0 && Math.Abs(keys[i].Time - windows[^1].To) < 0.0005)
                windows[^1] = (windows[^1].From, keys[i + 1].Time);
            else
                windows.Add((keys[i].Time, keys[i + 1].Time));
        }
        return windows.Count == 0 ? null
            : string.Join("+", windows.Select(w => $"between(t,{F4(w.From)},{F4(w.To)})"));
    }

    /// <summary>放大后窗口左上角 X（画布坐标）。倍率为 1 时恒等于 0，所以全景段看不见平移。</summary>
    /// <param name="margin">
    /// 目标点离取景框两条边线的最小距离（<b>取景框坐标系</b>里的像素）。见
    /// <see cref="ZoomOptions.EdgeMarginRatio"/>：不给彩蛋的话目标会被顶在边线上，差一两个像素就出画。
    /// </param>
    public static double ViewportX(double cx, double zoom, double width, double margin = 0) =>
        Viewport(cx, width / zoom, width, margin);

    public static double ViewportY(double cy, double zoom, double height, double margin = 0) =>
        Viewport(cy, height / zoom, height, margin);

    /// <summary>
    /// 取景框左上角：把目标放到窗口正中，再夹进<b>整幅画面</b>，并尽量给目标留出 <paramref name="margin"/> 的边距。
    /// 上一版把取景框夹在「卡片内容」那块矩形里，于是画布的放大余量全部作废——
    /// 内容宽 1534 而取景框宽 1477（1.3 倍）时能走的位置只剩 57px，四个角上的点击一律被顶到成片边线上。
    /// 现在让镜头在整幅画布上走：代价是推到最边时多露出一圈卡片自己的阴影和背景，
    /// 而这圈背景正是「点击在窗口角上，但角上的边框和它的投影都还在画面里」的那点上下文。
    /// 边距和画面边界不能同时满足时，优先保证目标在窗口<b>里</b>（退回旧的夹逼）。
    /// </summary>
    private static double Viewport(double c, double crop, double frame, double margin)
    {
        var legalHi = Math.Max(0, frame - crop);   // 取景框不能出画面（crop 滤镜自己也会这么夹）
        var lo = Math.Max(Math.Min(c - crop + margin, legalHi), 0);
        var hi = Math.Min(legalHi, c - margin);
        var want = c - crop / 2;
        return hi < lo ? Math.Clamp(want, 0, legalHi) : Math.Clamp(want, lo, hi);
    }

    /// <summary>
    /// 段内缓动：五次 smootherstep 6u⁵-15u⁴+10u³。选它而不是三次 smoothstep 或余弦，
    /// 因为它两端的**一阶和二阶导数都是 0** —— 相邻段拼接处速度、加速度都不突变。
    /// 余弦只保证速度连续，加速度在拼接点仍是阶跃，那一点点「顿」就是推近到位时的急停感。
    /// u 用 st/ld 存进表达式变量再取，别原样抄五遍：一条串要挂几十个段，抄五遍命令行直接爆。
    /// </summary>
    private static string Piecewise(List<(double Time, double Val)> vals, string t)
    {
        var expr = Num(vals[^1].Val);
        for (var i = vals.Count - 1; i > 0; i--)
        {
            var (t1, v1) = vals[i];
            var (t0, v0) = vals[i - 1];
            var span = Math.Max(t1 - t0, 0.0001);
            var u = $"({t}-{F4(t0)})/{F4(span)}";
            // st() 会把存进去的值原样返回，所以 u³ 直接写成 st(u)*pow(ld,2)，省掉一遍抄 u。
            var ease = $"st(0,{u})*pow(ld(0),2)*(ld(0)*(ld(0)*6-15)+10)";
            var inside = v0 == v1 ? Num(v0) : $"{Num(v0)}+{Num(v1 - v0)}*{ease}";
            expr = $"if(lt({t},{F4(t1)}),{inside},{expr})";
        }
        return expr;
    }

    private static string Num(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>时间要保 4 位小数（span 下限 0.0001，截成 3 位会除以 0），但尾巴上的 0 白占命令行长度。</summary>
    private static string F4(double v)
    {
        var s = v.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
        return s.Contains('.') ? s.TrimEnd('0').TrimEnd('.') : s;
    }

    /// <summary>帧号取整。表达式里用它比较 on，小数帧号既没意义又白占字符。</summary>
    private static string F0(double v) =>
        ((long)Math.Round(v)).ToString(System.Globalization.CultureInfo.InvariantCulture);

    // ==================== 光标层 ====================

    /// <summary>30Hz 采样到的一个指针位置。Time 相对录制开始，X/Y 相对录到的那块画面。</summary>
    public readonly record struct PointerPoint(double Time, int X, int Y);

    /// <summary>
    /// 光标层的五段表达式：指针的连续轨迹 + 每次点击的高亮环。贴图的绝对路径由录制流程补上。
    /// 任何一段都可能为 null（没轨迹 / 太长 / GDI 已经画了真光标），拼滤镜的那边逐段判。
    /// </summary>
    public readonly record struct CursorLayer(
        string? PointerX, string? PointerY, string? HaloX, string? HaloY, string? HaloEnable,
        string? PointerPng = null, string? HaloPng = null)
    {
        public bool HasPointer => PointerX is not null && PointerY is not null;
        public bool HasHalo => HaloX is not null && HaloY is not null && HaloEnable is not null;

        /// <summary>至少有一段真的能贴（表达式和它的贴图都在）。两段都空时整层跳过。</summary>
        public bool Any => (HasPointer && PointerPng is not null) || (HasHalo && HaloPng is not null);

        /// <summary>这五段表达式一共占多少命令行字符（和镜头抢同一份预算）。</summary>
        public int ExprLength => (PointerX?.Length ?? 0) + (PointerY?.Length ?? 0)
                                 + (HaloX?.Length ?? 0) + (HaloY?.Length ?? 0) + (HaloEnable?.Length ?? 0);
    }

    /// <summary>
    /// 指针轨迹 → overlay 的 x/y：折线段<b>线性</b>插值（本机实测 overlay 的 <c>t</c> 就是秒、
    /// 默认 <c>eval=frame</c> 逐帧重算，所以一条表达式就能让贴图跟着走）。
    /// 刻意不加缓动：这一段是在复刻手移动的真实速度，加缓动会把「甩过去」拖成「飘过去」。
    /// 剪枝用 RDP（对时间的线性内插取最大偏差，单位像素）：一次甩动本来就是一条直线，只留两端；
    /// 原地抖动整段会被删空。断点数超过上限就不画连续指针——高亮环照画，它短得多。
    /// </summary>
    /// <param name="scale">母带像素 → 这套表达式所在坐标域的倍率。贴在卡片上（窗口成片）时要先搬到画布。</param>
    /// <param name="offX">同上，搬过去再减热点：箭头尖才是指着的那个像素。</param>
    public static CursorLayer? BuildPointerLayer(IReadOnlyList<PointerPoint> pts, int hotX, int hotY,
        CursorLayer? baseLayer = null, double epsPx = 3.0, int maxBreakpoints = 180,
        double scale = 1, double offX = 0, double offY = 0)
    {
        var kept = SimplifyPointer(pts, epsPx);
        if (kept.Count < 2 || kept.Count > maxBreakpoints) return baseLayer;
        return (baseLayer ?? new CursorLayer(null, null, null, null, null)) with
        {
            PointerX = AxisExpr(kept, p => p.X * scale + offX - hotX),
            PointerY = AxisExpr(kept, p => p.Y * scale + offY - hotY),
        };
    }

    /// <summary>
    /// 点击高亮 → 时间窗 + 阶梯表达式。一次点击之内位置是不动的（点下去手就停了），
    /// 所以这里用分段常量而不是插值；坐标域和 <see cref="BuildPointerLayer"/> 同一套（默认母带像素，
    /// 窗口成片时搬到画布），贴在运镜之前，放大会把它跟内容一起带走。
    /// </summary>
    public static CursorLayer BuildHaloLayer(IReadOnlyList<PointerPoint> clicks, int half, double holdSec = 0.55,
        CursorLayer? baseLayer = null, int maxClicks = 240,
        double scale = 1, double offX = 0, double offY = 0)
    {
        var layer = baseLayer ?? new CursorLayer(null, null, null, null, null);
        var list = clicks.Where(c => c.Time >= 0).OrderBy(c => c.Time).ToList();
        if (list.Count == 0 || list.Count > maxClicks) return layer;
        return layer with
        {
            HaloX = StepExpr(list, p => p.X * scale + offX - half, holdSec),
            HaloY = StepExpr(list, p => p.Y * scale + offY - half, holdSec),
            HaloEnable = string.Join("+", list.Select(c =>
                $"between(t,{F4(Math.Max(0, c.Time))},{F4(c.Time + holdSec)})")),
        };
    }

    /// <summary>录制期间的点击，按时间排好，供高亮环用。</summary>
    public static List<PointerPoint> ClickPoints(IReadOnlyList<InputEvent> events) =>
        events.Where(e => e.Kind == InputEventKind.Click && e.Time >= 0)
              .OrderBy(e => e.Time).Select(e => new PointerPoint(e.Time, e.X, e.Y)).ToList();

    private static List<PointerPoint> SimplifyPointer(IReadOnlyList<PointerPoint> pts, double epsPx)
    {
        if (pts.Count < 3) return [.. pts];
        var keep = new HashSet<int> { 0, pts.Count - 1 };
        Deviate(pts, 0, pts.Count - 1, epsPx, keep);
        return keep.OrderBy(i => i).Select(i => pts[i]).ToList();
    }

    /// <summary>
    /// RDP 的偏差用的是「两个轴各自离线性内插最远的那个」，不是欧氏距离：指针走的是屏幕坐标，
    /// 一个轴上偏 3px 就已经看得出来，按斜边算会把横着抖的那一下放过去。
    /// </summary>
    private static void Deviate(IReadOnlyList<PointerPoint> pts, int a, int b, double eps, HashSet<int> keep)
    {
        if (b <= a + 1) return;
        var span = Math.Max(1e-6, pts[b].Time - pts[a].Time);
        var worst = 0.0;
        var at = -1;
        for (var i = a + 1; i < b; i++)
        {
            var f = (pts[i].Time - pts[a].Time) / span;
            var d = Math.Max(
                Math.Abs(pts[i].X - (pts[a].X + (pts[b].X - pts[a].X) * f)),
                Math.Abs(pts[i].Y - (pts[a].Y + (pts[b].Y - pts[a].Y) * f)));
            if (d > worst)
            {
                worst = d;
                at = i;
            }
        }
        if (at < 0 || worst <= eps) return;
        keep.Add(at);
        Deviate(pts, a, at, eps, keep);
        Deviate(pts, at, b, eps, keep);
    }

    /// <summary>每段写成 <c>a+b*t</c>（两个常数），比 <c>v0+(v1-v0)*(t-t0)/(t1-t0)</c> 省一大截命令行。</summary>
    private static string AxisExpr(IReadOnlyList<PointerPoint> b, Func<PointerPoint, double> sel)
    {
        var expr = Num(sel(b[^1]));
        for (var i = b.Count - 1; i > 0; i--)
        {
            var (t0, t1) = (b[i - 1].Time, b[i].Time);
            var (v0, v1) = (sel(b[i - 1]), sel(b[i]));
            var k = (v1 - v0) / Math.Max(1e-4, t1 - t0);
            var inside = k == 0 ? Num(v0) : $"{Num(v0 - k * t0)}+{Num(k)}*t";
            expr = $"if(lt(t,{F4(t1)}),{inside},{expr})";
        }
        return expr;
    }

    /// <summary>
    /// 阶梯：第 i 次点击的位置一直用到「第 i+1 次点击的高亮窗口结束」为止。
    /// 注意下标：条件用的是 <c>b[i]</c> 的到位时刻，取值却是 <c>b[i-1]</c>——写成同一个下标会
    /// 整体前移一位，第一下的高亮会长在第二下的位置上（实渲核对量出来的，不是推出来的）。
    /// </summary>
    private static string StepExpr(IReadOnlyList<PointerPoint> b, Func<PointerPoint, double> sel, double holdSec)
    {
        var expr = Num(sel(b[^1]));
        for (var i = b.Count - 1; i > 0; i--)
            expr = $"if(lt(t,{F4(b[i - 1].Time + holdSec)}),{Num(sel(b[i - 1]))},{expr})";
        return expr;
    }
}
