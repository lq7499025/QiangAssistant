using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QiangAssistant.Core;

namespace QiangAssistant.App.UI;

/// <summary>小秘附近的小气泡：信息 / 进度 / 确认 / 成功（不打断用户焦点）。</summary>
public sealed class BubbleWindow : Window
{
    private readonly TextBlock _text = new()
    {
        Foreground = Brushes.White,
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 320,
        LineHeight = 19,
    };
    private readonly ProgressBar _bar = new() { Height = 6, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xA4, 0x5D)) };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border _border;
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Button _closeButton;
    /// <summary>点 ✕ 时除了 Hide 之外要做的收尾（确认气泡用它递补「取消」，避免任务僵死）。</summary>
    private Action? _onClose;

    public BubbleWindow()
    {
        var stack = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        stack.Children.Add(_text);
        stack.Children.Add(_bar);
        stack.Children.Add(_buttons);

        // 手工关闭：气泡以前只能等自动消失（信息 3.2 秒、进度 60 秒、成功 15 秒），
        // 内容没看完也由不得用户。右上角常驻一颗 ✕，鼠标移上去还能暂停倒计时。
        _closeButton = new Button
        {
            Content = "✕",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF)),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 5, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "关闭这条回复",
        };
        _closeButton.Click += (_, _) =>
        {
            _hideTimer.Stop();
            _onClose?.Invoke();
            Hide();
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        Grid.SetColumn(stack, 0);
        Grid.SetColumn(_closeButton, 1);
        grid.Children.Add(stack);
        grid.Children.Add(_closeButton);

        _border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x16, 0x20, 0x30)),
            CornerRadius = new CornerRadius(12),
            Child = grid,
            MaxWidth = 360,
        };
        Content = _border;

        // 悬停暂停自动消失：给用户留出读完再决定关不关的时间。
        _border.MouseEnter += (_, _) => _hideTimer.Stop();
        _border.MouseLeave += (_, _) => { if (Visibility == Visibility.Visible) _hideTimer.Start(); };

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int GWL_EXSTYLE = -20;
            const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };

        _hideTimer.Tick += (_, _) => Hide();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    private void ShowCore(string text, bool progress, bool buttons)
    {
        // 清掉上一次确认留下的超时处理器：闭包捕获的是上一个 TaskCompletionSource，
        // 不清的话下一次气泡倒计时一响就会去动一段早已结束的确认，甚至抢占本次的 tcs。
        if (_confirmTimeout is not null)
        {
            _hideTimer.Tick -= _confirmTimeout;
            _confirmTimeout = null;
        }
        _onClose = null;
        _text.Text = text;
        _bar.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        _buttons.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        _hideTimer.Stop();
        Show();
        UpdateLayout();
    }

    public void ShowMessage(string text, int autoHideMs = 3200)
    {
        ShowCore(text, false, false);
        _hideTimer.Interval = TimeSpan.FromMilliseconds(autoHideMs);
        _hideTimer.Start();
    }

    public void ShowProgress(string text, double? percent)
    {
        ShowCore(text, true, false);
        if (percent is { } p) { _bar.IsIndeterminate = false; _bar.Value = Math.Clamp(p, 0, 100); }
        else _bar.IsIndeterminate = true;
        // 兜底：进度气泡 60 秒无更新自动消失，绝不永久挂起
        _hideTimer.Interval = TimeSpan.FromSeconds(60);
        _hideTimer.Start();
    }

    public void ShowSuccess(string text, List<string> outputFiles)
    {
        ShowCore(text, false, true);
        _buttons.Children.Clear();
        var first = outputFiles.FirstOrDefault();
        if (!string.IsNullOrEmpty(first) && File.Exists(first))
        {
            _buttons.Children.Add(MakeButton("打开文件", () =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(first) { UseShellExecute = true }); } catch { }
                Hide();
            }, primary: true));
            _buttons.Children.Add(MakeButton("打开所在文件夹", () =>
            {
                try
                {
                    var arg = Directory.Exists(first) ? $"\"{first}\"" : $"/select,\"{first}\"";
                    System.Diagnostics.Process.Start("explorer.exe", arg);
                }
                catch { }
                Hide();
            }));
        }
        var close = MakeButton("好的", Hide);
        _buttons.Children.Add(close);
        _hideTimer.Interval = TimeSpan.FromSeconds(15);
        _hideTimer.Start();
    }

    /// <summary>确认气泡。true=确认执行；false/超时=取消。</summary>
    public Task<bool> ShowConfirm(string text)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ShowCore(text, false, true);
        _buttons.Children.Clear();

        // 三条收口路径（确认 / 取消 / 点右上 ✕）都先解绑超时再落结果，保证一个确认只回一次。
        void Finish(bool ok)
        {
            _hideTimer.Stop();
            if (_confirmTimeout is not null) { _hideTimer.Tick -= _confirmTimeout; _confirmTimeout = null; }
            tcs.TrySetResult(ok);
            Hide();
        }
        _onClose = () => Finish(false); // 手工关掉确认气泡 = 取消，任务不会僵死
        _buttons.Children.Add(MakeButton("确认执行", () => Finish(true), primary: true));
        _buttons.Children.Add(MakeButton("取消", () => Finish(false)));

        _hideTimer.Interval = TimeSpan.FromSeconds(120); // 重要确认不轻易消失
        _confirmTimeout = (_, _) => Finish(false);
        _hideTimer.Tick += _confirmTimeout;
        _hideTimer.Start();
        return tcs.Task;
    }

    private EventHandler? _confirmTimeout;

    private Button MakeButton(string label, Action onClick, bool primary = false)
    {
        var b = new Button
        {
            Content = label,
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(6, 8, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        b.Style = (Style)TryFindResource(primary ? "PrimaryButton" : "ChipButton")!;
        b.Click += (_, _) => onClick();
        return b;
    }
}
