using System.Windows;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;

namespace QiangAssistant.Windows;

/// <summary>多显示器 DPI 换算（物理像素 ↔ WPF DIP）。</summary>
public static class DpiHelper
{
    public static double GetScaleForPoint(int physX, int physY)
    {
        var pt = new POINT { X = physX, Y = physY };
        var monitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return 1.0;
        var hr = NativeMethods.GetDpiForMonitor(monitor, 0 /*MDT_EFFECTIVE_DPI*/, out var dpiX, out _);
        return hr == 0 && dpiX > 0 ? dpiX / 96.0 : 1.0;
    }

    public static Point PhysToDip(int physX, int physY)
    {
        var scale = GetScaleForPoint(physX, physY);
        return new Point(physX / scale, physY / scale);
    }

    public static (int X, int Y, double Scale) DipToPhys(double dipX, double dipY)
    {
        // 用该点所在显示器 DPI
        var scaleGuess = GetScaleForPoint((int)(dipX * 1.0), (int)(dipY * 1.0));
        return ((int)Math.Round(dipX * scaleGuess), (int)Math.Round(dipY * scaleGuess), scaleGuess);
    }

    /// <summary>虚拟屏幕矩形（物理像素）。</summary>
    public static RectI GetVirtualScreenRect()
    {
        var x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        return new RectI(x, y, w, h);
    }
}
