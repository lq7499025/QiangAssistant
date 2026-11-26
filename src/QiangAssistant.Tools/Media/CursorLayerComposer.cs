using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Media;

/// <summary>
/// 成片里的光标层：两张 PNG（指针箭头、点击高亮环）＋「这台机器的 GDI 能不能看见指针」的判定。
///
/// 为什么要自己画：<c>gdigrab</c> 的 <c>-draw_mouse 1</c> 在
/// <c>paint_mouse_pointer()</c> 第一行就写死了 <c>if (ci.flags != CURSOR_SHOWING) return;</c>，
/// 而本机（Win11 26100）实测 <c>GetCursorInfo</c> 一直返回 <c>flags=0, hCursor=NULL</c>——
/// 连续 3 秒、每 16ms 一次、共 180 次采样里一次都没亮过，期间用 SendInput 投递真实鼠标移动事件、
/// 指针在屏幕上确实一路在走。指针由 DWM 合成，GDI 那份状态表根本不认，于是母带里从头到尾
/// 没有一个光标像素（用同款参数单独录 4 秒、逐帧和时均值做差，全画面只有托盘时钟在动）。
/// 用户看到的「点了边角却完全录不到鼠标」就是这一步：不是没拾取到窗口，也不是取景框没到位，
/// 而是画面里压根没有能表示「这里点了一下」的东西。
///
/// 所以改成自己贴：位置来自 <see cref="InputEventSampler"/>（30Hz 的 GetCursorPos，本来就在跑），
/// 贴在<b>母带坐标系</b>里、运镜之前，于是箭头和高亮环跟着内容一起被放大、被透视，
/// 和真正的屏幕元素行为一致（参考 FocuSee：它的鼠标也是后贴的高亮层）。
/// </summary>
public static class CursorLayerComposer
{
    /// <summary>指针箭头的几何：贴图尺寸和热点（箭头尖）在贴图里的位置。</summary>
    public readonly record struct Sprite(int Width, int Height, int HotX, int HotY);

    /// <summary>箭头相对系统 32×32 经典箭头的放大倍率：1080p 成片里原尺寸太小，找不到焦点。</summary>
    private const double ArrowScale = 1.45;

    /// <summary>
    /// 高亮环的半径（母带像素）。它同时是贴图的半边长：overlay 的 x/y 减掉这个值就等于把环
    /// 摆正，规划那边和验收那边用的是同一个数。
    /// </summary>
    public const int HaloRadius = 46;

    /// <summary>高亮环贴图的边长。</summary>
    public const int HaloSize = 2 * HaloRadius;

    private static readonly Color Brand = Color.FromRgb(0xFF, 0x96, 0x3C);

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINTL pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTL
    {
        public int x;
        public int y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    /// <summary>
    /// gdigrab 这一趟会不会把指针拍进母带。flags 的取值只有 1（CURSOR_SHOWING）它才画，
    /// 判据和它对齐，别在这儿发明第二种解释。
    /// 探针在本进程读，ffmpeg 在它自己的进程读——这是一份系统级状态（实测两边都恒为 0），
    /// 所以拿本进程的读数决定「要不要自己贴」是可靠的；万一哪天 GDI 又能看见指针了，
    /// 这里自动退回系统光标，不会出现两个光标叠在一起。
    /// </summary>
    public static bool GdiWillDrawPointer()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        return GetCursorInfo(ref ci) && ci.flags == 1;
    }

    /// <summary>指针贴图的尺寸与热点（热点就是箭头尖，overlay 的 x/y 是贴图左上角，规划那边要减掉它）。</summary>
    public static Sprite Pointer => new(
        (int)System.Math.Ceiling(15 * ArrowScale) + 4, (int)System.Math.Ceiling(21 * ArrowScale) + 4, 2, 2);

    /// <summary>
    /// 生成需要的 PNG。传 null 表示这一遍不需要那张。失败只记一句话、不影响成片其余部分
    /// （宁可没有光标，也不能出不了片）。
    /// </summary>
    public static bool TryBuild(string? pointerPath, string? haloPath, ILog? log = null)
    {
        try
        {
            if (pointerPath is not null)
            {
                var p = Pointer;
                File.WriteAllBytes(pointerPath,
                    Encode(Render(p.Width, p.Height, dc => DrawArrow(dc, ArrowScale, p.HotX, p.HotY))));
            }
            if (haloPath is not null)
                File.WriteAllBytes(haloPath, Encode(Render(HaloSize, HaloSize, dc => DrawHalo(dc, HaloRadius))));
            return true;
        }
        catch (Exception ex)
        {
            log?.Warn($"生成光标素材失败: {ex.GetType().Name} {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 经典箭头轮廓：尖在 (hotX,hotY)，整体按 <paramref name="k"/> 放大。
    /// 白填充＋深色描边，和系统箭头一个形状，观众不会误以为是画面里多出来的一块 UI。
    /// </summary>
    private static void DrawArrow(DrawingContext dc, double k, int hotX, int hotY)
    {
        Point[] outline =
        [
            new(0, 0), new(0, 17), new(3.9, 13.2), new(6.4, 19),
            new(8.9, 18.1), new(6.3, 12.2), new(11.4, 12.2),
        ];
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(hotX, hotY), true, true);
            for (var i = 1; i < outline.Length; i++)
                c.LineTo(new Point(hotX + outline[i].X * k, hotY + outline[i].Y * k), true, false);
        }
        g.Freeze();
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x24, 0x2A)), 1.7)
        {
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xF7, 0xFF, 0xFF, 0xFF)), pen, g);
    }

    /// <summary>
    /// 点击高亮：一圈实心橙环 + 更外一圈淡环 + 中间的浅色填充。半透明是刻意的——
    /// 它压住的是用户真正要点的那块内容，不能盖死。
    /// 最外圈故意留 2px 不贴边：描边是按半径居中的，画满会被贴图裁掉半个线宽。
    /// </summary>
    private static void DrawHalo(DrawingContext dc, double c)
    {
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x2E, Brand.R, Brand.G, Brand.B)), null,
            new Point(c, c), HaloRadius - 14, HaloRadius - 14);
        dc.DrawEllipse(null, Ring(0xD9, 5.5), new Point(c, c), HaloRadius - 8, HaloRadius - 8);
        dc.DrawEllipse(null, Ring(0x66, 2.0), new Point(c, c), HaloRadius - 2, HaloRadius - 2);
    }

    private static Pen Ring(byte alpha, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, Brand.R, Brand.G, Brand.B)), thickness);
        pen.Freeze();
        return pen;
    }

    private static RenderTargetBitmap Render(int w, int h, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private static byte[] Encode(BitmapSource bmp)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
