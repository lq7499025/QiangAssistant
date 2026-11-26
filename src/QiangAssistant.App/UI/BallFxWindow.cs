using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace QiangAssistant.App.UI;

/// <summary>
/// 小球外面那一层"只在屏幕上亮一下"的特效：成功时的礼花、空闲时随机划过的流星。
///
/// 为什么要单独一个窗，而不是在小球窗里画：小球那个窗只有 80×80，果子半径已经占到 29.8，
/// 星星要炸到果子外面、流星要拖一条几十 DIP 的尾巴，都会被窗边切掉（星环那个"右边缺个角"
/// 就是同一个切边，见 QiangBallWindow.xaml 里 OrbitBeads 那段注释）。把小球窗扩大会牵动一片东西——
/// 热区判定（InBall/InLeafZone 的坐标）、吸边、气泡锚点、验收脚本里"60~110px 才是小球"的筛选，
/// 为了 1 秒的动效改这些不值。这一层只管画，WS_EX_TRANSPARENT 不接鼠标、不抢前台，放完自己关。
/// </summary>
public sealed class BallFxWindow : Window
{
    private const double Side = 220;                       // 半边 110：最远的星星落在 86+16 处，留得住
    private const double LifeSec = 1.0;                    // 每颗星自己的动画时长
    private const int Count = 14;
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0xC8, 0xA4, 0x5D),                   // 金
        Color.FromRgb(0xD9, 0xBE, 0x85),                   // 浅金
        Color.FromRgb(0xFF, 0xFF, 0xFF),                   // 白
        Color.FromRgb(0x1F, 0x3A, 0x5F),                   // 橙
        Color.FromRgb(0x66, 0xBB, 0x6A),                   // 成功绿
    ];

    private BallFxWindow(Point centreDip, int lifeMs, UIElement content)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        Width = Side;
        Height = Side;
        Left = centreDip.X - Side / 2;
        Top = centreDip.Y - Side / 2;
        Content = content;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int GWL_EXSTYLE = -20;
            const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_TRANSPARENT = 0x00000020;
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);
        };

        var close = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(lifeMs) };
        close.Tick += (_, _) =>
        {
            close.Stop();
            Close();
        };
        close.Start();
    }

    /// <summary>成功：一圈闪光 + 十四颗四角星从果心向外炸开、边转边淡。</summary>
    public static BallFxWindow Burst(Point centreDip)
    {
        var canvas = new Canvas { Width = Side, Height = Side, IsHitTestVisible = false };
        var c = Side / 2;
        var rng = new Random(Environment.TickCount);
        canvas.Children.Add(FlashRing(c, 34));
        for (var i = 0; i < Count; i++)
            canvas.Children.Add(Star(c, i * (360.0 / Count) + rng.Next(-11, 12),
                56 + rng.Next(0, 30), 12 + rng.Next(0, 11), Palette[i % Palette.Length], rng));
        return new BallFxWindow(centreDip, 1300, canvas);
    }

    /// <summary>
    /// 空闲时随机划过的那颗流星：从上半圈进来，斜着掠过头像旁边，0.35 秒飞完。
    /// 尾巴是多边形而不是"一条线加粗"——线没有锥形收口，看着像根筷子不像划过；
    /// 渐变按绝对坐标铺在"头→尾"这一段上，头白尾透，转方向时不用重算笔刷。
    ///
    /// 三个数是互相咬住的，改一个要重算另外两个（第一版没算，尾巴被 220 的层边切出一道硬痕，
    /// 而且正正穿过果子脸，看着像屏幕上划了一道子）：尾巴朝圆外拖 len·cosδ，所以
    /// 头起点 R=60、尾最长 54、偏角 δ≥35° 时尾端最远到 60+49=109，正好贴着半边 110 不被切；
    /// 同一条 δ≥35° 保证到圆心最近的距离是 R·sinδ=34，刚好擦过果子（半径 29.8）外面。
    /// </summary>
    public static BallFxWindow Meteor(Point centreDip)
    {
        const double c = Side / 2;
        var rng = new Random(Environment.TickCount);
        // 起点只在上半圈（180°~360°，y 轴朝下），飞行方向再往"对着小秘"那一侧偏 35°~60°，
        // 这样它一定从球上方擦着边掠过，而不是从底下贴着桌面走、也不是正穿果子脸。
        var from = rng.Next(195, 345) * Math.PI / 180;
        var sx = c + Math.Cos(from) * 60;
        var sy = c + Math.Sin(from) * 60;
        var dir = from + Math.PI + (35 + rng.NextDouble() * 25) * Math.PI / 180 * (rng.Next(0, 2) * 2 - 1);
        var ux = Math.Cos(dir);
        var uy = Math.Sin(dir);
        var len = 44 + rng.Next(0, 11);                       // 尾巴长度
        var travel = 92 + rng.Next(0, 28);                    // 飞行距离
        var px = -uy;                                        // 垂直于飞行方向
        var py = ux;

        var streak = new Canvas { Width = Side, Height = Side, IsHitTestVisible = false };
        var head = new Point(sx, sy);
        var tail = new Point(sx - ux * len, sy - uy * len);
        var brush = new LinearGradientBrush(
            Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xE9, 0xA8),
            new Point(sx, sy), tail) { MappingMode = BrushMappingMode.Absolute };
        streak.Children.Add(new Polygon
        {
            Points = new PointCollection
            {
                new(head.X + px * 2.6, head.Y + py * 2.6),
                new(tail.X + px * 0.4, tail.Y + py * 0.4),
                new(tail.X - px * 0.4, tail.Y - py * 0.4),
                new(head.X - px * 2.6, head.Y - py * 2.6),
            },
            Fill = brush,
            // 同色辉光必须有：小球左边常压着一个白色窗口，纯白的流星划过白底等于没画（截图实测只剩一个头点亮）。
            // 描一圈暖橙的散景，白底上才读得出"有一道东西过去了"；阴影是按 alpha 生成的，尾巴淡到 0 时它也跟着淡。
            Effect = new DropShadowEffect { BlurRadius = 7, ShadowDepth = 0, Opacity = 0.8, Color = Color.FromRgb(0xC8, 0xA4, 0x5D) },
        });
        var dot = new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = Brushes.White,
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.9, Color = Color.FromRgb(0xE8, 0xD5, 0xA8) },
        };
        Canvas.SetLeft(dot, head.X - 2.5);
        Canvas.SetTop(dot, head.Y - 2.5);
        streak.Children.Add(dot);

        var move = new TranslateTransform();
        streak.RenderTransform = move;
        streak.BeginAnimation(UIElement.OpacityProperty, Keys(0.35, (0, 0), (0.16, 1), (0.62, 1), (1, 0)));
        move.BeginAnimation(TranslateTransform.XProperty, Keys(0.35, (0, 0), (1, ux * travel)));
        move.BeginAnimation(TranslateTransform.YProperty, Keys(0.35, (0, 0), (1, uy * travel)));
        return new BallFxWindow(centreDip, 520, streak);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    private static UIElement Star(double c, double angleDeg, double dist, double size, Color color, Random rng)
    {
        var rad = angleDeg * Math.PI / 180;
        var dx = Math.Cos(rad) * dist;
        var dy = Math.Sin(rad) * dist;
        var star = new Path
        {
            Data = Sparkle(size),
            Fill = new SolidColorBrush(color),
            Width = size,
            Height = size,
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var move = new TranslateTransform();
        var spin = new RotateTransform();
        var scale = new ScaleTransform(0.15, 0.15);
        star.RenderTransform = new TransformGroup { Children = { move, spin, scale } };
        // 同色辉光：不加的话小星星在深色壁纸上就是几个硬边小块，看着像碎屑不像礼花
        star.Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 0, Opacity = 0.85, Color = color };
        Canvas.SetLeft(star, c - size / 2);
        Canvas.SetTop(star, c - size / 2);

        star.BeginAnimation(UIElement.OpacityProperty,
            Keys(LifeSec, (0, 0), (0.05, 1), (0.62, 0.95), (1, 0)));
        move.BeginAnimation(TranslateTransform.XProperty, Keys(LifeSec, (0, 0), (0.42, dx), (1, dx * 1.05)));
        // 后段往下多坠 16：只往外不往下是"扩散"，坠一点才读得出"炸开"
        move.BeginAnimation(TranslateTransform.YProperty, Keys(LifeSec, (0, 0), (0.42, dy), (1, dy * 1.05 + 16)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Keys(LifeSec, (0, 0.15), (0.13, 1.15), (1, 0.3)));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Keys(LifeSec, (0, 0.15), (0.13, 1.15), (1, 0.3)));
        spin.BeginAnimation(RotateTransform.AngleProperty, Keys(LifeSec, (0, 0), (1, rng.Next(0, 2) == 0 ? 150 : -150)));
        return star;
    }

    /// <summary>起手那一下的闪光圈：没有它，星星是从"什么都没有"里冒出来的，会看成卡顿。
    /// 笔宽要跟着缩放反着算：RenderTransform 会把描边一起放大，3 DIP 撑到 3.6 倍就成了 11 DIP 的粗环，
    /// 屏幕上读起来是"给小秘画了个圈"而不是"炸了一下"。所以这里用 1.2，并且 0.34 秒内散完。</summary>
    private static UIElement FlashRing(double c, double size)
    {
        var ring = new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = new SolidColorBrush(Color.FromRgb(0xE8, 0xD5, 0xA8)),
            StrokeThickness = 1.2,
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var scale = new ScaleTransform(0.4, 0.4);
        ring.RenderTransform = scale;
        Canvas.SetLeft(ring, c - size / 2);
        Canvas.SetTop(ring, c - size / 2);
        ring.BeginAnimation(UIElement.OpacityProperty, Keys(0.34, (0, 0.75), (0.3, 0.35), (1, 0)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Keys(0.34, (0, 0.4), (1, 3.6)));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Keys(0.34, (0, 0.4), (1, 3.6)));
        return ring;
    }

    /// <summary>关键帧：点给的是「占总时长的比例 → 取值」，段末 EaseOut 收住（先冲出去再慢下来）。</summary>
    private static DoubleAnimationUsingKeyFrames Keys(double totalSec, params (double at, double value)[] samples)
    {
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(totalSec) };
        for (var i = 0; i < samples.Length; i++)
        {
            var kf = new EasingDoubleKeyFrame(samples[i].value,
                KeyTime.FromTimeSpan(TimeSpan.FromSeconds(totalSec * samples[i].at)));
            if (i > 0) kf.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            anim.KeyFrames.Add(kf);
        }
        return anim;
    }

    /// <summary>四角星（"✨"那个形状）。腰取外径的 0.34：再粗就成了方块，再细则亮片感太强。</summary>
    private static Geometry Sparkle(double size)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        var c = size / 2;
        ctx.BeginFigure(new Point(c, 0), true, true);
        for (var i = 1; i < 8; i++)
        {
            var a = i * Math.PI / 4;
            var r = i % 2 == 1 ? c * 0.34 : c;
            ctx.LineTo(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), true, true);
        }
        g.Freeze();
        return g;
    }
}
