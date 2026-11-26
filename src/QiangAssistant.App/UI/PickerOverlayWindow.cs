using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace QiangAssistant.App.UI;

/// <summary>
/// Target Picker 全屏高亮层。带 WS_EX_TRANSPARENT，WindowFromPoint / UIA 完全穿透，
/// 因此高亮不会干扰对真实目标的识别。
/// </summary>
public sealed class PickerOverlayWindow : Window
{
    private readonly Canvas _canvas = new();
    private readonly Border _highlight;
    private readonly Border _labelHost;
    private readonly TextBlock _label = new()
    {
        Foreground = Brushes.White,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
    };

    public PickerOverlayWindow()
    {
        _highlight = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x21, 0x96, 0xF3)),
            BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(Color.FromArgb(0x2E, 0x21, 0x96, 0xF3)),
            CornerRadius = new CornerRadius(3),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _labelHost = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x20, 0x30)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4, 8, 4),
            Child = _label,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 6, Opacity = 0.35, ShadowDepth = 1 },
        };
        _canvas.Children.Add(_highlight);
        _canvas.Children.Add(_labelHost);
        Content = _canvas;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int GWL_EXSTYLE = -20;
            const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_TRANSPARENT = 0x00000020;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    /// <summary>让覆盖窗铺满整个虚拟屏幕（DIP）。</summary>
    public void CoverVirtualScreen()
    {
        var vs = QiangAssistant.Windows.DpiHelper.GetVirtualScreenRect();
        var scale = QiangAssistant.Windows.DpiHelper.GetScaleForPoint(vs.X + vs.Width / 2, vs.Y + vs.Height / 2);
        Left = vs.X / scale;
        Top = vs.Y / scale;
        Width = vs.Width / scale;
        Height = vs.Height / scale;
        _virtualOrigin = (vs.X, vs.Y, scale);
    }

    private (int X, int Y, double Scale) _virtualOrigin;

    /// <summary>显示物理像素矩形的高亮与标签。</summary>
    public void ShowHighlight(Core.RectI physRect, string label)
    {
        if (physRect.IsEmpty) { ClearHighlight(); return; }
        var (vx, vy, scale) = _virtualOrigin;
        var left = (physRect.X - vx) / scale;
        var top = (physRect.Y - vy) / scale;
        var width = physRect.Width / scale;
        var height = physRect.Height / scale;

        Canvas.SetLeft(_highlight, left);
        Canvas.SetTop(_highlight, top);
        _highlight.Width = width;
        _highlight.Height = height;
        _highlight.Visibility = Visibility.Visible;

        _label.Text = label;
        _labelHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var lw = _labelHost.DesiredSize.Width;
        var lh = _labelHost.DesiredSize.Height;
        Canvas.SetLeft(_labelHost, Math.Max(2, left));
        Canvas.SetTop(_labelHost, top - lh - 4 < 2 ? top + height + 4 : top - lh - 4);
        _labelHost.Visibility = Visibility.Visible;
    }

    public void ClearHighlight()
    {
        _highlight.Visibility = Visibility.Collapsed;
        _labelHost.Visibility = Visibility.Collapsed;
    }
}
