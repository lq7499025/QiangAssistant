using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QiangAssistant.App.Services;
using QiangAssistant.App.UI;
using QiangAssistant.Core;
using QiangAssistant.Windows;

namespace QiangAssistant.App.Voice;

/// <summary>
/// 按住小秘上半部说话：
/// 1) 弹出聚焦的小输入框（语音文字落到这里）；
/// 2) 触发配置的语音输入 Provider（Win+H 或外部输入法快捷键）；
/// 3) 松开后等待文字稳定 → 小窗停在「等确定」状态，由用户点「确定」才交给 TaskExecutor。
///    识别偶尔串字，松手就自动跑等于把没核对过的指令直接执行了。
/// </summary>
public sealed class VoiceController
{
    private readonly QiangBallWindow _ball;
    private readonly IInputService _input;
    private readonly TaskExecutor _executor;
    private readonly AppSettings _settings;
    private readonly ILog _log;
    private VoiceCaptureWindow? _capture;
    private IVoiceInputProvider? _activeProvider;
    private volatile bool _listening;

    public VoiceController(QiangBallWindow ball, IInputService input, TaskExecutor executor,
        AppSettings settings, ILog log)
    {
        _ball = ball;
        _input = input;
        _executor = executor;
        _settings = settings;
        _log = log;
    }

    public void BeginListening()
    {
        if (_listening) return;
        _listening = true;
        _ball.Dispatcher.Invoke(() =>
        {
            _capture?.Close(); // 上一轮还停在「等确定」没点，新一轮开始就当作丢弃
            _capture = new VoiceCaptureWindow();
            _ui?.PositionNearBall(_capture);
            _capture.Show();
            _capture.FocusInput(); // 同步完成强制前台+聚焦（此前是 BeginInvoke 异步排队，按键发出时焦点还没切过来）
        });
        try
        {
            _activeProvider = VoiceProviderFactory.Create(_settings, _input);
            // 触发前必须确认采集窗已是前台——微信输入法挂在焦点窗口上，焦点没切过去快捷键就发给了别的窗口
            //（第一遍无效、第二遍才成功，就是这里时序颠倒导致的）
            var capture = _capture;
            for (int i = 0; i < 10 && capture is not null && !capture.IsForeground; i++)
                Thread.Sleep(60);
            if (capture is null || !capture.IsForeground)
                _log.Warn("语音采集窗未成为前台，仍尝试触发输入法（可能无法转写）");
            _activeProvider.Trigger();
            _log.Info($"语音输入开始（{_activeProvider.Name}）");
        }
        catch (NotImplementedException ex)
        {
            _log.Warn(ex.Message);
            FinishListening();
            _ui?.SetStatus(BallState.Idle);
            _ui?.ShowInfo(ex.Message, 4200);
        }
        catch (Exception ex)
        {
            _log.Error("触发语音输入失败", ex);
            _listening = false;
            _ball.Dispatcher.BeginInvoke(() =>
            {
                _capture?.Close();
                _capture = null;
                // 小球是按住那一刻打到 Listening 的，这里不撤就会一直"在听"下去
                _ui?.SetStatus(BallState.Idle);
            });
        }
    }

    private BallController? _ui;
    public void SetUi(BallController controller) => _ui = controller;

    /// <summary>松开：结束语音输入（按住式先松键），等识别文字稳定后路由执行。</summary>
    public void FinishListening()
    {
        if (!_listening) return;
        _listening = false;
        try { _activeProvider?.Release(); }
        catch (Exception ex) { _log.Warn($"语音输入结束失败: {ex.Message}"); }
        finally { _activeProvider = null; }
        var capture = _capture;
        _ball.Dispatcher.BeginInvoke(() =>
        {
            if (capture is null) return;
            capture.Status("识别中…");
        });
        Task.Run(async () =>
        {
            string text = "";
            try
            {
                // 等文字稳定（两次轮询无变化）或超时
                for (int i = 0; i < 24; i++)
                {
                    await Task.Delay(400);
                    var cur = capture?.GetText() ?? "";
                    if (cur.Trim().Length > 0 && cur == text) break;
                    text = cur;
                }
                text = (capture?.GetText() ?? "").Trim();
            }
            catch (Exception ex)
            {
                _log.Error("语音结果处理失败", ex);
            }
            if (capture is null) return;
            if (text.Length == 0)
            {
                _ball.Dispatcher.BeginInvoke(() =>
                {
                    capture.Close();
                    _ui?.SetStatus(BallState.Idle);
                });
                _ui?.ShowInfo("没有听到内容，请再试一次。", 3200);
                return;
            }
            _log.Info($"语音识别文本: {text}");
            _ball.Dispatcher.BeginInvoke(() => _ui?.SetStatus(BallState.WaitingConfirm));
            // 松手不再自动执行：小窗停在原地，用户可改字后点「确定」，或点「取消」丢弃。
            _ball.Dispatcher.BeginInvoke(() => capture.AwaitConfirm(
                confirmed => _ = _executor.RunTextCommandAsync(confirmed),
                () =>
                {
                    _ui?.SetStatus(BallState.Idle);
                    _ui?.ShowInfo("已取消，没有执行。", 2000);
                }));
        });
    }
}

/// <summary>语音采集小窗（语音文字输入落点）。识别稳定后停在「等确定」状态，由用户点确定才执行。</summary>
public sealed class VoiceCaptureWindow : Window
{
    private readonly TextBox _box = new()
    {
        FontSize = 14,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = Brushes.White,
        CaretBrush = Brushes.White,
        Padding = new Thickness(0),
    };
    private readonly TextBlock _status = new()
    {
        Text = "正在听……",
        FontSize = 11,
        Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xA4, 0x5D)),
    };
    private readonly TextBlock _hint = new()
    {
        Text = "说完后松开小秘即可执行",
        FontSize = 10.5,
        Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
        Margin = new Thickness(0, 4, 0, 0),
    };
    private readonly Grid _buttons = new() { Visibility = Visibility.Collapsed };
    private readonly Button _confirm = new()
    {
        Content = "确定",
        Style = (Style)Application.Current.TryFindResource("PrimaryButton")!,
        Margin = new Thickness(0, 8, 6, 0),
    };
    private readonly Button _cancel = new()
    {
        Content = "取消",
        Style = (Style)Application.Current.TryFindResource("DangerButton")!,
        Margin = new Thickness(0, 8, 0, 0),
    };
    private Action<string>? _onConfirm;
    private Action? _onCancel;

    public VoiceCaptureWindow()
    {
        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x16, 0x20, 0x30)),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Width = 300,
            Child = new StackPanel
            {
                Children =
                {
                    _status,
                    _box,
                    _hint,
                    _buttons,
                },
            },
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, Opacity = 0.3, ShadowDepth = 2 },
        };
        _buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_confirm, 0);
        Grid.SetColumn(_cancel, 1);
        _buttons.Children.Add(_confirm);
        _buttons.Children.Add(_cancel);
        _confirm.Click += (_, _) => Submit();
        _cancel.Click += (_, _) => { _onCancel?.Invoke(); Close(); };
        _box.TextChanged += (_, _) => _confirm.IsEnabled = _box.Text.Trim().Length > 0;
        _box.KeyDown += (_, e) =>
        {
            // 等确定阶段 Enter 等同于点确定；听写阶段 Enter 不参与（输入法正在用它上屏）
            if (e.Key == Key.Enter && _buttons.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                Submit();
            }
        };
        Content = border;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int GWL_EXSTYLE = -20;
            const int WS_EX_TOOLWINDOW = 0x00000080;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
        };
    }

    /// <summary>识别稳定：小窗停在原地等用户点「确定」，期间可以继续改文字。</summary>
    public void AwaitConfirm(Action<string> onConfirm, Action onCancel)
    {
        _onConfirm = onConfirm;
        _onCancel = onCancel;
        _status.Text = "确认后执行";
        _hint.Text = "可以直接改文字，改完点确定";
        _buttons.Visibility = Visibility.Visible;
        _confirm.IsEnabled = _box.Text.Trim().Length > 0;
        FocusInput();
    }

    private void Submit()
    {
        var text = _box.Text.Trim();
        if (text.Length == 0) return;
        var onConfirm = _onConfirm;
        _onConfirm = null;
        Close();
        onConfirm?.Invoke(text);
    }

    public void FocusInput()
    {
        // 同步执行（调用方在 UI 线程）：小秘进程通常不是前台进程，WPF Activate() 会被系统前台锁拒绝，
        // 导致微信输入法把转写文字打进别的窗口 —— 这里用 AttachThreadInput 强制抢前台。
        // 此前这里套了 Dispatcher.BeginInvoke 异步排队，而 BeginListening 的 Thread.Sleep 会阻塞 UI 线程，
        // 结果「按 Ctrl+Win」先于「抢前台」执行 → 第一次语音永远触发不了（真实踩坑）。
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                var fore = GetForegroundWindow();
                _ = GetWindowThreadProcessId(fore, out _);
                var cur = GetCurrentThreadId();
                if (fore != hwnd)
                {
                    _ = AttachThreadInput(GetWindowThreadProcessId(fore, out _), cur, true);
                    _ = ShowWindow(hwnd, 5); // SW_SHOW
                    _ = SetForegroundWindow(hwnd);
                    _ = SetActiveWindow(hwnd);
                    _ = AttachThreadInput(GetWindowThreadProcessId(GetForegroundWindow(), out _), cur, false);
                }
            }
            catch { }
        }
        Activate();
        _box.Focus();
        _box.SelectAll();
    }

    /// <summary>本窗口是否已是系统前台窗口（语音触发前的前置条件）。</summary>
    public bool IsForeground
    {
        get
        {
            var hwnd = Dispatcher.Invoke(() => new WindowInteropHelper(this).Handle);
            return hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    public void Status(string s) => _status.Text = s;
    public string GetText() => Dispatcher.Invoke(() => _box.Text);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);
}
