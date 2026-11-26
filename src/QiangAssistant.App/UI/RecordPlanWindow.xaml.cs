using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QiangAssistant.Core;
using DpiHelper = QiangAssistant.Windows.DpiHelper;

namespace QiangAssistant.App.UI;

/// <summary>
/// 「开始录屏」前的取景选择窗，照 FocuSee 的那张提示做：全屏 / 自定义区域 / 窗口 三张卡，
/// 默认落在全屏。同一屏里还放收麦克风和「隐藏桌面图标 / 隐藏任务栏」两个快捷开关——
/// 这几样都得在按下开始之前定下来，分开两处放用户就会录完才发现忘了勾。
/// </summary>
public partial class RecordPlanWindow : Window
{
    private readonly Func<RectI> _screenRect;
    private readonly Action<RecordOptions> _onStart;
    private readonly string _frameStyle;

    private RecordMode _mode = RecordMode.Fullscreen;
    private RecordPickOverlay? _pick;

    public RecordPlanWindow(Func<RectI> screenRect, Action<RecordOptions> onStart, string frameStyle)
    {
        InitializeComponent();
        _screenRect = screenRect;
        _onStart = onStart;
        _frameStyle = frameStyle;
        Select(RecordMode.Fullscreen);
        TxtHint.Text = "Esc 或右键取消";
    }

    private void OnPickFullscreen(object sender, MouseButtonEventArgs e) => Select(RecordMode.Fullscreen);
    private void OnPickRegion(object sender, MouseButtonEventArgs e) => Select(RecordMode.Region);
    private void OnPickWindow(object sender, MouseButtonEventArgs e) => Select(RecordMode.Window);

    /// <summary>卡片只是"选中"，真正开录要按右下角那颗——点错一张卡不该立刻把屏幕录走。</summary>
    private void Select(RecordMode mode)
    {
        _mode = mode;
        var cards = new[] { (CardFullscreen, RecordMode.Fullscreen), (CardRegion, RecordMode.Region), (CardWindow, RecordMode.Window) };
        foreach (var (card, m) in cards)
        {
            var on = m == mode;
            card.BorderBrush = on ? new SolidColorBrush(Color.FromRgb(0x1F, 0x3A, 0x5F)) : new SolidColorBrush(Color.FromRgb(0xD8, 0xDE, 0xE7));
            card.Background = on ? new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF9)) : new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF9));
        }
        TxtModeNote.Text = mode switch
        {
            RecordMode.Window => "鼠标停在哪个窗口上就高亮哪个，单击确认（桌面上所有可选窗口都会描出细边）。录完会另出一份把窗口贴在背景上、带圆角边框的成片（样式：" + StyleName() + "，在设置 →「录屏」里换）。",
            RecordMode.Region => "按下开始后拖出一个框，只录框住的那一块。动态缩放照样跟着框里的点击走。",
            _ => "录整块屏幕。",
        };
    }

    private string StyleName() => _frameStyle switch
    {
        "dark" => "深灰",
        "gradient" => "深蓝渐变",
        "none" => "已关闭，不会另出成片",
        _ => "壁纸模糊",
    };

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (_pick is not null) return;
        if (_mode == RecordMode.Fullscreen) { StartWith(_screenRect()); return; }
        // 拾取时这扇窗必须让开：它自己就是一个盖在屏幕上的窗口，留着会被当成目标，也会挡住要录的内容。
        Hide();
        _pick = new RecordPickOverlay(_mode == RecordMode.Window,
            rect => Dispatcher.BeginInvoke(() => { _pick = null; StartWith(rect); }),
            () => Dispatcher.BeginInvoke(() => { _pick = null; Show(); Activate(); }));
        _pick.Show();
    }

    private void StartWith(RectI rect)
    {
        var options = new RecordOptions
        {
            Mode = _mode,
            Rect = rect,
            Microphone = ChkMic.IsChecked == true,
            HideDesktopIcons = ChkHideIcons.IsChecked == true,
            HideTaskbar = ChkHideTaskbar.IsChecked == true,
        };
        Close();
        _onStart(options);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        base.OnKeyDown(e);
    }
}
