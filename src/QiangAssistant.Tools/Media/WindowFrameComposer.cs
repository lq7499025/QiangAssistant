using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Media;

/// <summary>
/// 「窗口录制」成片的版式生成器：产出三张 PNG 交给 ffmpeg——
/// <b>backdrop</b>（画布尺寸：纯背景，一整帧都不动）、<b>plate</b>（<b>卡片层</b>尺寸的 RGBA：
/// 窗口投影 + 边框环，中间透明，四周各留 <c>FrameLayout.Pad</c> 那圈阴影位）、
/// <b>mask</b>（内容尺寸：圆角遮罩，白=保留、黑=透出背景）。
///
/// 阴影和边框环<b>不能</b>画在 backdrop 上：那张图从头到尾钉在原地，而卡片会倾斜、会缩放，
/// 阴影得跟着卡片一起走。所以它们单独一张 RGBA 底板，视频贴在底板的透明洞上，两个合成一层之后再
/// 一起做透视（见 <c>FFmpegService.BuildMatteZoomArgs</c>）。
///
/// 底板也<b>不能</b>画成画布尺寸：透视的四个角点说的就是它所在那一帧的四角，底板铺满画布等于
/// 让整幅画面（包括那圈透明）当卡片来转，卡片只转到该转的角度的一小半，剩下的都成了拉伸。
/// 它必须几乎就是卡片本身，多出来的那一圈只够装阴影。
///
/// 背景的"模糊"是在这里做的而不是交给 ffmpeg 的 boxblur：背景是静止的一张图，
/// 让 boxblur 每帧重算一遍 1080p 等于白烧 60 倍 CPU。这里降采样到 1/2、在像素上糊两遍，
/// 再高质量放大回画布，一次算完，滤镜链那边零成本。
/// </summary>
public static class WindowFrameComposer
{
    /// <summary>
    /// 圆角半径按画面高度的比例走。参考片编辑器里那个「圆角」是 4（预览高约 700px，也就是 0.6%），
    /// 1080p 下就是 6~7px；原来按 1.7% 画到 18px，卡片撑满画幅之后圆角会显得特别肿。
    /// 上下限同样是「1080p 那一路量出来的像素」，所以 4K 导出时要按渲染倍率一起放大，否则圆角细一半。
    /// </summary>
    public static double CornerRadiusPx(int contentHeight, int renderScale = 1) =>
        Math.Clamp(contentHeight * 0.008, 5.0 * renderScale, 26.0 * renderScale);

    private static readonly Color[] DarkRgba = [Color.FromRgb(0x1F, 0x24, 0x2E), Color.FromRgb(0x14, 0x17, 0x1D)];
    private static readonly Color[] GradientRgba = [Color.FromRgb(0x1B, 0x27, 0x35), Color.FromRgb(0x09, 0x0A, 0x0F)];

    /// <summary>
    /// 生成三张 PNG。style：blur = Windows 自带蓝白壁纸（FocuSee 那种），dark = 深灰，
    /// gradient = 深蓝到黑，其它一律按 dark 处理。壁纸读不到时 blur 自动退回 dark，而不是让整条成片链失败。
    /// </summary>
    public static bool TryBuild(string backdropPath, string platePath, string maskPath, string style,
        FFmpegService.FrameLayout layout, ILog? log = null)
    {
        try
        {
            var (cw, ch) = (layout.CanvasW, layout.CanvasH);
            var (vw, vh) = (layout.ContentW, layout.ContentH);
            // 亮边和圆角是按 1080p 那一路定的「几像素」，4K 导出时它们要按同一倍率放大，
            // 否则同样的构图在 4K 下边框细一半、圆角也小一半。
            var s = Math.Max(1, layout.RenderScale);
            var radius = CornerRadiusPx(vh, s);

            var wallpaper = style == "blur" ? LoadWallpaper() : null;
            if (style == "blur" && wallpaper is null) log?.Info("读不到桌面壁纸，成片背景退回深灰");

            var backdrop = Render(cw, ch, dc =>
            {
                var rect = new Rect(0, 0, cw, ch);
                if (wallpaper is not null) DrawWallpaper(dc, wallpaper, rect);
                else dc.DrawRectangle(Linear(DarkRgba, GradientRgba, style, rect), null, rect);
            });
            // 底板：只有阴影和边框环，中间那块留给视频。它比卡片大一圈 Pad，因为透视挂在
            // 「卡片＋阴影」这一层上——perspective 的四个角是它自己那一帧的角，帧必须就是那块板子，
            // 画成画布尺寸就等于让整幅画面跟着倾斜（3.48）。阴影是填充的圆角矩形，压在卡片底下会被
            // 卡片自己盖掉，所以不必抠洞。
            var (px, py) = (layout.Pad, layout.Pad);
            var plate = Render(layout.CardW, layout.CardH, dc =>
            {
                DrawShadow(dc, new Rect(px, py, vw, vh), radius, layout.Pad);
                var ring = new Rect(px - s, py - s, vw + 2 * s, vh + 2 * s);
                dc.DrawRoundedRectangle(null,
                    new Pen(new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)), 2.0 * s),
                    ring, radius + s, radius + s);
            });
            var mask = Render(vw, vh, dc =>
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(0, 0, vw, vh), radius, radius));

            File.WriteAllBytes(backdropPath, Encode(backdrop));
            File.WriteAllBytes(platePath, Encode(plate));
            File.WriteAllBytes(maskPath, Encode(mask));
            return true;
        }
        catch (Exception ex)
        {
            log?.Warn($"生成边框素材失败: {ex.GetType().Name} {ex.Message}");
            return false;
        }
    }

    private static Brush Linear(Color[] palette, Color[] fallback, string style, Rect rect)
    {
        var colors = style == "gradient" ? palette : fallback;
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        g.GradientStops.Add(new GradientStop(colors[0], 0));
        g.GradientStops.Add(new GradientStop(colors[1], 1));
        g.Freeze();
        return g;
    }

    /// <summary>
    /// 壁纸模糊：画到 1/2 尺寸 → 像素上做两遍可分离盒式模糊（≈ 高斯）→ 高质量放大回画布。
    /// 为什么不在 ffmpeg 里 boxblur：背景是静止的一张图，每帧重算 1080p 等于白烧 60 倍 CPU。
    /// 为什么不用 WPF 的 BlurEffect：那是像素着色器，软件渲染路径上直接不给画面。
    /// 为什么不能只靠降采样放大：1/16 那种"马赛克"在实机上一眼就看出是糊不出来方块。
    /// 为什么是 1/2 两遍而不是原来 1/4 三遍：卡片撑满画幅之后背景只剩边角一小条，糊成一团浆反而
    /// 显得廉价；参考片那张蓝白背景是能看出层次的。
    /// </summary>
    private static void DrawWallpaper(DrawingContext dc, BitmapSource src, Rect canvas)
    {
        const int divisor = 2;
        var w = Math.Max(32, (int)canvas.Width / divisor);
        var h = Math.Max(32, (int)canvas.Height / divisor);

        var small = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(small, BitmapScalingMode.HighQuality);
        using (var sd = small.RenderOpen())
        {
            // cover 铺满小图：短边撑开、长边裁掉，不留黑边。
            var scale = Math.Max(w / (double)src.PixelWidth, h / (double)src.PixelHeight);
            var sw = src.PixelWidth * scale;
            var sh = src.PixelHeight * scale;
            sd.DrawImage(src, new Rect((w - sw) / 2, (h - sh) / 2, sw, sh));
        }
        var tiny = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        tiny.Render(small);

        var px = new byte[w * h * 4];
        tiny.CopyPixels(px, w * 4, 0);
        var radius = Math.Max(2, w / 60);
        var tmp = new byte[px.Length];
        for (var pass = 0; pass < 3; pass++)
        {
            BlurPass(px, tmp, w, h, radius, horizontal: true);
            BlurPass(tmp, px, w, h, radius, horizontal: false);
        }

        dc.DrawImage(BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4), canvas);
    }

    /// <summary>一行（或一列）的滑动窗口求和，边缘用「夹住下标」代替复制边界像素。</summary>
    private static void BlurPass(byte[] src, byte[] dst, int w, int h, int radius, bool horizontal)
    {
        var div = 2 * radius + 1;
        var outer = horizontal ? h : w;
        var inner = horizontal ? w : h;
        var sum = new int[4];
        for (var o = 0; o < outer; o++)
        {
            Array.Clear(sum, 0, 4);
            for (var k = -radius; k <= radius; k++)
                Add(src, Index(w, o, Math.Clamp(k, 0, inner - 1), horizontal), sum, 1);
            for (var i = 0; i < inner; i++)
            {
                var q = Index(w, o, i, horizontal);
                for (var c = 0; c < 4; c++) dst[q + c] = (byte)(sum[c] / div);
                Add(src, Index(w, o, Math.Clamp(i + radius + 1, 0, inner - 1), horizontal), sum, 1);
                Add(src, Index(w, o, Math.Clamp(i - radius, 0, inner - 1), horizontal), sum, -1);
            }
        }
    }

    private static void Add(byte[] src, int p, int[] sum, int sign)
    {
        sum[0] += sign * src[p];
        sum[1] += sign * src[p + 1];
        sum[2] += sign * src[p + 2];
        sum[3] += sign * src[p + 3];
    }

    private static int Index(int w, int outer, int inner, bool horizontal) =>
        ((horizontal ? outer : inner) * w + (horizontal ? inner : outer)) * 4;

    /// <summary>
    /// 没有 Effect API 可用的手绘阴影：一圈圈向外扩、逐圈变淡的圆角矩形。
    /// <paramref name="room"/> 是底板留给阴影的那圈边（= <c>FrameLayout.Pad</c>）：最外一圈向下伸出
    /// 2.4 倍，所以半径按它反推，铺出去就被裁成一条硬边。
    /// </summary>
    private static void DrawShadow(DrawingContext dc, Rect content, double radius, double room)
    {
        const int layers = 14;
        var reach = Math.Clamp(content.Height * 0.06, 10, Math.Max(10, room / 2.4));
        for (var i = layers; i >= 1; i--)
        {
            var pad = reach * i / layers;
            var alpha = (byte)Math.Max(6, 46 - i * 3);
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)), null,
                new Rect(content.X - pad, content.Y - pad * 0.7, content.Width + pad * 2, content.Height + pad * 2.4),
                radius + pad, radius + pad);
        }
    }

    private static RenderTargetBitmap Render(int w, int h, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        // 背景放大走 Fant，默认的线性插值会放大出菱形的马赛克。
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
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

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool SystemParametersInfo(int uiAction, int uiParam, System.Text.StringBuilder pvParam, int fWinIni);

    private const int SPI_GETDESKWALLPAPER = 0x0073;

    /// <summary>
    /// 背景用的那张壁纸。<b>刻意不取用户当前桌面</b>：本机桌面是 kdesk 动态壁纸（深色），
    /// 虚化完整幅压成黑底，窗口像沉在夜里——用户要的是「默认那张蓝白相间的桌面」，
    /// 也就是 Windows 装机自带的 img0.jpg，跟他换成什么壁纸无关。系统那张读不到才退回当前桌面。
    /// </summary>
    public static BitmapSource? LoadWallpaper()
    {
        var path = StockWallpaperPath() ?? CurrentWallpaperPath();
        if (path is null) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    /// <summary>Windows 自带壁纸目录里的蓝白那张（安装版换主题也不会变）。</summary>
    private static string? StockWallpaperPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Web", "Wallpaper", "Windows");
        foreach (var name in new[] { "img0.jpg", "img0.png", "img19.jpg" })
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>用户当前桌面壁纸；没有壁纸（纯色背景时注册表是空串）或文件不存在则 null。</summary>
    private static string? CurrentWallpaperPath()
    {
        var sb = new System.Text.StringBuilder(260);
        if (!SystemParametersInfo(SPI_GETDESKWALLPAPER, sb.Capacity, sb, 0)) return null;
        var path = sb.ToString();
        return string.IsNullOrWhiteSpace(path) || !File.Exists(path) ? null : path;
    }
}
