using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QiangAssistant.Core;
using QiangAssistant.Windows;
using DpiHelper = QiangAssistant.Windows.DpiHelper;

namespace QiangAssistant.App.UI;

/// <summary>
/// 「窗口 / 自定义区域」拾取层：半透明盖住整块虚拟屏（桌面看得见、只是压暗一层），
/// 窗口模式把桌面上所有候选窗描出细边、鼠标下面那个高亮成橙框，点一下（或拖一个框）
/// 就把物理像素矩形交回去，Esc / 右键取消。
///
/// 为什么不复用 <see cref="PickerOverlayWindow"/>：那层是 WS_EX_TRANSPARENT 的点击穿透层，
/// 因为「叶片」指目标时不能挡住用户要点的东西。这里正相反——必须挡住，
/// 否则"点选窗口"会顺带把那个窗口里的按钮按一下。所以自己开一层可交互的，
/// 代价是 WindowFromPoint 只会量到我们自己，只能改用 EnumWindows 按 Z 序找。
/// </summary>
public sealed class RecordPickOverlay : Window
{
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }

    private readonly Canvas _canvas = new();
    private readonly Border _highlight = new()
    {
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x3A, 0x5F)),
        BorderThickness = new Thickness(2),
        Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0x6D, 0x00)),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    private readonly TextBlock _label = new()
    {
        Foreground = Brushes.White,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
    };
    private readonly Border _labelHost = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x20, 0x30)),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 4, 8, 4),
        Child = new ContentControl(),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };

    /// <summary>
    /// 顶上那条"怎么用"。桌面能看见之后，没这句话用户不知道该点一下还是该拖一下。
    /// </summary>
    private readonly Border _hint = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x20, 0x30)),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 7, 12, 7),
        IsHitTestVisible = false,
    };

    private readonly bool _windowMode;    private readonly Action<RectI> _onPicked;
    private readonly Action _onCancel;
    private readonly DispatcherTimer _tick;

    /// <summary>窗口模式下桌面上所有候选窗的描边，只在集合变了时重建。</summary>
    private readonly Canvas _outlines = new() { IsHitTestVisible = false };
    private string _outlineKey = "";

    private (int X, int Y, double Scale) _origin;
    private RectI _current;
    private (int X, int Y)? _dragFrom;
    private bool _done;

    /// <param name="windowMode">true = 点选窗口（悬停描边、单击确认）；false = 拖一个任意矩形。</param>
    public RecordPickOverlay(bool windowMode, Action<RectI> onPicked, Action onCancel)
    {
        _windowMode = windowMode;
        _onPicked = onPicked;
        _onCancel = onCancel;

        ((ContentControl)_labelHost.Child).Content = _label;
        _hint.Child = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 13,
            Text = windowMode
                ? "移动鼠标挑一个窗口（橙框即选中），单击确认 · 右键或 Esc 取消"
                : "按住左键拖出一个矩形，松开即选中 · 右键或 Esc 取消",
        };
        _canvas.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00));
        _canvas.Cursor = Cursors.Cross;
        _canvas.Children.Add(_outlines);
        _canvas.Children.Add(_highlight);
        _canvas.Children.Add(_labelHost);
        _canvas.Children.Add(_hint);
        Content = _canvas;

        WindowStyle = WindowStyle.None;
        // 这两行是"拾取层是一片纯灰"的根因：AllowsTransparency 关着时，WPF 窗口本身是不透明的
        // 系统色底，Canvas 那点 0x22 的压暗是画在自己底上，用户看到的是整块灰纸，桌面什么都看不见。
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.Cross;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x00000080;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) =>
        {
            CoverVirtualScreen();
            Activate();
            Keyboard.Focus(this);
        };
        MouseLeftButtonDown += OnMouseDown;
        MouseLeftButtonUp += OnMouseUp;
        MouseRightButtonUp += (_, _) => FinishCancel();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) FinishCancel(); };

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _tick.Tick += (_, _) => Track();
        _tick.Start();
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    private void CoverVirtualScreen()
    {
        var vs = DpiHelper.GetVirtualScreenRect();
        var scale = DpiHelper.GetScaleForPoint(vs.X + vs.Width / 2, vs.Y + vs.Height / 2);
        Left = vs.X / scale;
        Top = vs.Y / scale;
        Width = vs.Width / scale;
        Height = vs.Height / scale;
        _origin = (vs.X, vs.Y, scale);
        _hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_hint, Math.Max(8, (Width - _hint.DesiredSize.Width) / 2));
        Canvas.SetTop(_hint, 24);
    }

    private IntPtr Hwnd => _hwnd ??= new WindowInteropHelper(this).Handle;
    private IntPtr? _hwnd;

    /// <summary>
    /// 悬停识别走定时器而不是 MouseMove：覆盖层拿到的鼠标坐标是 DIP，
    /// 而窗口矩形是物理像素，用 GetCursorPos 直接取物理值最省事，也顺带覆盖了"鼠标没动但下面的窗口动了"。
    /// </summary>
    private void Track()
    {
        GetCursorPos(out var pt);
        if (_dragFrom is not null)
        {
            _current = RectFromPoints(_dragFrom.Value, (pt.X, pt.Y));
            Show(_current, $"{_current.Width} × {_current.Height}");
            return;
        }
        if (!_windowMode)
        {
            _current = default;
            HideMarkers();
            return;
        }
        RefreshOutlines();
        var ctx = WindowFinder.TopmostWindowAtPoint(pt.X, pt.Y, Hwnd, Environment.ProcessId);
        if (ctx is null || ctx.ScreenRect.IsEmpty)
        {
            _current = default;
            HideMarkers();
            return;
        }
        _current = ctx.ScreenRect;
        var name = string.IsNullOrWhiteSpace(ctx.WindowTitle) ? (ctx.ProcessName ?? "窗口") : ctx.WindowTitle!;
        Show(_current, $"{Truncate(name, 26)}　{_current.Width} × {_current.Height}");
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_windowMode) return;
        GetCursorPos(out var pt);
        _dragFrom = (pt.X, pt.Y);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        GetCursorPos(out var pt);
        if (_windowMode)
        {
            if (!_current.IsEmpty) Finish(_current);
            return;
        }
        if (_dragFrom is null) return;
        var rect = RectFromPoints(_dragFrom.Value, (pt.X, pt.Y));
        _dragFrom = null;
        // 小于这个尺寸基本是手抖：不录一块 8 像素的条，直接退回选择界面。
        if (rect.Width < 40 || rect.Height < 30) FinishCancel();
        else Finish(rect);
    }

    private static RectI RectFromPoints((int X, int Y) a, (int X, int Y) b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new RectI(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }

    /// <summary>
    /// 把桌面上所有候选窗的边界描出来，靠上的后画、压住下面的。每 60ms 重扫一次，
    /// 但只有矩形集合真的变了才重建元素——否则光标的每次移动都要扔掉几十个 Border 重画。
    /// </summary>
    private void RefreshOutlines()
    {
        var rects = WindowFinder.ListVisibleWindows(Hwnd, Environment.ProcessId);
        var key = string.Join(";", rects.Select(r => $"{r.X},{r.Y},{r.Width},{r.Height}"));
        if (key == _outlineKey) return;
        _outlineKey = key;
        _outlines.Children.Clear();
        foreach (var r in rects)
        {
            var box = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0x6D, 0x00)),
                BorderThickness = new Thickness(1),
            };
            var (left, top, w, h) = ToDip(r);
            Canvas.SetLeft(box, left);
            Canvas.SetTop(box, top);
            box.Width = w;
            box.Height = h;
            _outlines.Children.Add(box);
        }
    }

    private (double Left, double Top, double W, double H) ToDip(RectI phys)
    {
        var (vx, vy, scale) = _origin;
        return ((phys.X - vx) / scale, (phys.Y - vy) / scale, phys.Width / scale, phys.Height / scale);
    }

    private void Show(RectI phys, string text)
    {
        var (left, top, _, _) = ToDip(phys);
        Canvas.SetLeft(_highlight, left);
        Canvas.SetTop(_highlight, top);
        _highlight.Width = phys.Width / _origin.Scale;
        _highlight.Height = phys.Height / _origin.Scale;
        _highlight.Visibility = Visibility.Visible;

        _label.Text = text;
        _labelHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_labelHost, Math.Max(2, left));
        Canvas.SetTop(_labelHost, top - _labelHost.DesiredSize.Height - 4 < 2 ? top + phys.Height / _origin.Scale + 4 : top - _labelHost.DesiredSize.Height - 4);
        _labelHost.Visibility = Visibility.Visible;
    }

    private void HideMarkers()
    {
        _highlight.Visibility = Visibility.Collapsed;
        _labelHost.Visibility = Visibility.Collapsed;
    }

    private void Finish(RectI rect)
    {
        if (_done) return;
        _done = true;
        CloseCore();
        _onPicked(rect);
    }

    private void FinishCancel()
    {
        if (_done) return;
        _done = true;
        CloseCore();
        _onCancel();
    }

    private void CloseCore()
    {
        _tick.Stop();
        HideMarkers();
        Close();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
