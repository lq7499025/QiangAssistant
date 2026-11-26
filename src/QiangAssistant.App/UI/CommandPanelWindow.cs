using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QiangAssistant.App.Services;
using QiangAssistant.Core;

namespace QiangAssistant.App.UI;

/// <summary>
/// 轻量 AI 命令面板：单击小秘弹出。目标模式（叶片松开后）附带建议按钮。
/// </summary>
public sealed class CommandPanelWindow : Window
{
    private readonly QiangBallWindow _ball;
    private readonly TaskExecutor _executor;
    private readonly TargetContext? _target;
    private readonly Button _submit;
    private readonly TextBox _input = new()
    {
        FontSize = 14,
        BorderThickness = new Thickness(0, 0, 0, 1),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x3A, 0x5F)),
        Padding = new Thickness(2, 6, 2, 6),
        AcceptsReturn = false,
    };
    private readonly TextBlock _placeholder = new()
    {
        Text = "想让我帮你做什么？",
        Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
        FontSize = 14,
        IsHitTestVisible = false,
    };

    public CommandPanelWindow(QiangBallWindow ball, TaskExecutor executor, TargetContext? target)
    {
        _ball = ball;
        _executor = executor;
        _target = target;

        var root = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(16),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xDE, 0xE7)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Width = 328,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, Opacity = 0.28, ShadowDepth = 3 },
        };
        var stack = new StackPanel();
        root.Child = stack;

        // 目标 chip（叶片模式）
        if (_target is not null)
        {
            var chip = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xE9)),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxWidth = 300,
            };
            chip.Child = new TextBlock
            {
                Text = $"目标：{_target.Display()}",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32)),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            stack.Children.Add(chip);

            var ask = new TextBlock
            {
                Text = "想对它做什么？",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6),
            };
            stack.Children.Add(ask);
        }

        var inputHost = new Grid();
        inputHost.Children.Add(_input);
        inputHost.Children.Add(_placeholder);
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        stack.Children.Add(inputHost);

        _submit = new Button
        {
            Content = "确定",
            Style = (Style)Application.Current.TryFindResource("PrimaryButton")!,
            Margin = new Thickness(0, 8, 8, 0),
            IsEnabled = false,
        };
        var row = new Grid { Margin = new Thickness(0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cancel = new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.TryFindResource("DangerButton")!,
            Margin = new Thickness(0, 8, 0, 0),
        };
        Grid.SetColumn(_submit, 0);
        Grid.SetColumn(cancel, 1);
        _submit.Click += (_, _) => Submit();
        cancel.Click += (_, _) => Close();
        row.Children.Add(_submit);
        row.Children.Add(cancel);
        stack.Children.Add(row);

        _input.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _submit.IsEnabled = _input.Text.Trim().Length > 0;
        };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Submit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };

        stack.Children.Add(new TextBlock
        {
            Text = "Enter 执行 · Esc 关闭 · 按住小秘上半部说话",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0xB6, 0xBC)),
            Margin = new Thickness(0, 5, 0, 0),
        });

        var sep = new Separator { Margin = new Thickness(0, 10, 0, 10) };
        stack.Children.Add(sep);

        if (_target is not null)
        {
            foreach (var (label, toolId, parameters, say) in BuildSuggestions())
            {
                var btn = new Button
                {
                    Content = label,
                    Style = (Style)Application.Current.TryFindResource("ChipButton")!,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var p = parameters;
                var s = say;
                var t = toolId;
                btn.Click += (_, _) => { Close(); _ = _executor.RunToolDirectAsync(t, new List<TargetContext> { _target }, p, s, label); };
                stack.Children.Add(btn);
            }
        }
        else
        {
            var chips = new WrapPanel();
            foreach (var (label, toolId) in QuickActions())
            {
                var btn = new Button
                {
                    Content = label,
                    Style = (Style)Application.Current.TryFindResource("ChipButton")!,
                    Margin = new Thickness(0, 0, 6, 6),
                };
                var t = toolId;
                var l = label;
                btn.Click += (_, _) => OnQuickAction(t, l);
                chips.Children.Add(btn);
            }
            stack.Children.Add(chips);
        }

        Content = root;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        // 面板不随失焦自动关闭（自动关闭会在输入中途抢焦点时丢指令）；用 Esc / 提交 / 重开来管理。
    }

    public void ActivateInput() => Dispatcher.BeginInvoke(() => { Activate(); _input.Focus(); });

    private void Submit()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        Close();
        _ = _executor.RunTextCommandAsync(text, _target);
    }

    private void OnQuickAction(string toolId, string label)
    {
        Close();
        switch (toolId)
        {
            case "browser.open_url":
                _ = _executor.RunToolDirectAsync(toolId, new(), new() { ["url"] = "about:blank" }, "正在打开 AI 浏览器…", label);
                break;
            case "win.start_recording":
                // 和右键小球菜单同一条路：先问全屏 / 窗口 / 区域，别默认主屏直接开录。
                _ball.StartRecording();
                break;
            case "win.stop_recording":
                _ = _executor.RunToolDirectAsync(toolId, new(), null, "准备停止录屏。", label);
                break;
            default:
                _ball.Dispatcher.BeginInvoke(() => new BubbleWindow().ShowMessage("请先把文件拖到小秘上，再选择该功能。", 3200));
                break;
        }
    }

    private static List<(string Label, string ToolId)> QuickActions() => new()
    {
        ("图片压缩", "file.image.compress"),
        ("视频压缩", "file.video.compress"),
        ("PDF 转 Word", "file.pdf_to_word"),
        ("Word 转 PDF", "file.word_to_pdf"),
        ("录屏", "win.start_recording"),
        ("打开 AI 浏览器", "browser.open_url"),
    };

    private List<(string Label, string ToolId, Dictionary<string, object?> Parameters, string? Say)> BuildSuggestions()
    {
        var list = new List<(string, string, Dictionary<string, object?>, string?)>();
        var t = _target!;
        if (t.TargetType == TargetType.BrowserElement && !string.IsNullOrEmpty(t.ImageUrl))
            list.Add(("下载这张图片", "browser.download_image", new(), "准备下载这张图片。"));
        if (t.TargetType == TargetType.BrowserElement && !string.IsNullOrEmpty(t.VideoUrl))
            list.Add(("下载此视频", "browser.download_resource", new() { ["url"] = t.VideoUrl }, "准备下载此视频（公开资源）。"));
        if (t.TargetType == TargetType.BrowserElement)
        {
            if (string.IsNullOrEmpty(t.ImageUrl) && string.IsNullOrEmpty(t.VideoUrl))
                list.Add(("点击它", "browser.click_dom", new(), "准备通过 DOM 点击该元素。"));
            list.Add(("读取页面正文", "browser.extract_text", new(), null));
        }
        else if (t.TargetType is TargetType.UiElement or TargetType.Window)
        {
            if (!string.IsNullOrEmpty(t.BrowserUrl))
                list.Add(("用 AI 浏览器打开此页", "browser.open_url", new() { ["url"] = t.BrowserUrl }, "准备在 AI 浏览器中打开此页面。"));
            list.Add(("读取窗口文字", t.TargetType == TargetType.Window ? "ocr.read_window_text" : "ocr.read_region_text", new(), null));
        }
        else if (t.TargetType == TargetType.ScreenRegion)
        {
            list.Add(("读取这里的文字", "ocr.read_region_text", new(), null));
        }
        return list;
    }
}
