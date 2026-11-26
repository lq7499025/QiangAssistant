using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;

namespace QiangAssistant.Windows;

/// <summary>GDI 截图：区域 / 窗口。输出 PNG 字节。</summary>
public sealed class ScreenCaptureService : IScreenCapture
{
    public byte[] CaptureRegionPng(RectI physicalRect)
    {
        if (physicalRect.IsEmpty) physicalRect = GetVirtualScreenRect();
        using var bmp = new Bitmap(physicalRect.Width, physicalRect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(physicalRect.X, physicalRect.Y, 0, 0, new Size(physicalRect.Width, physicalRect.Height));
        }
        return ToPng(bmp);
    }

    public byte[] CaptureWindowPng(long hwnd)
    {
        var rect = GetWindowRect(hwnd);
        if (rect.IsEmpty) return CaptureRegionPng(default);
        var h = new IntPtr(hwnd);
        // 优先 PrintWindow（抓窗口自身内容，不被遮挡/前台状态影响）；Qt/Chromium 需 PW_RENDERFULLCONTENT=2
        if (!NativeMethods.IsIconic(h))
        {
            using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                var ok = NativeMethods.PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
                if (ok) return ToPng(bmp);
            }
        }
        return CaptureRegionPng(rect); // 兜底：屏幕拷贝（可能被遮挡，仅当 PrintWindow 失败）
    }

    public byte[] CaptureWindowSubPng(long hwnd, RectI windowRelativeRect)
    {
        var full = CaptureWindowPng(hwnd);
        using var ms = new MemoryStream(full);
        using var src = new Bitmap(ms);
        // 裁剪并夹紧到图像范围
        var x = Math.Max(0, Math.Min(windowRelativeRect.X, src.Width - 1));
        var y = Math.Max(0, Math.Min(windowRelativeRect.Y, src.Height - 1));
        var w = Math.Max(1, Math.Min(windowRelativeRect.Width, src.Width - x));
        var h2 = Math.Max(1, Math.Min(windowRelativeRect.Height, src.Height - y));
        using var dst = src.Clone(new Rectangle(x, y, w, h2), src.PixelFormat);
        return ToPng(dst);
    }

    public RectI GetWindowRect(long hwnd)
    {
        // 绝不返回假矩形：最小化窗口的矩形在 -32000 离屏、DWM 偶发查询失败——
        // 旧版回退 (0,0,800,600) 会截到桌面图标/WPS 首页，OCR 全是无关内容（真实事故）。
        // 无效时返回空，调用方跳过或先激活窗口重试。
        var h = new IntPtr(hwnd);
        if (hwnd == 0 || !NativeMethods.IsWindow(h) || NativeMethods.IsIconic(h)) return default;
        if (NativeMethods.TryGetExtendedFrameBounds(h, out var r) && r.Right > r.Left && r.Bottom > r.Top && r.Left > -20000)
            return new RectI(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        if (NativeMethods.GetWindowRect(h, out var r2) && r2.Right > r2.Left && r2.Bottom > r2.Top && r2.Left > -20000)
            return new RectI(r2.Left, r2.Top, r2.Right - r2.Left, r2.Bottom - r2.Top);
        return default;
    }

    public RectI GetVirtualScreenRect() => DpiHelper.GetVirtualScreenRect();

    private static byte[] ToPng(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}
