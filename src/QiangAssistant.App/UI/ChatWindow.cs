using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QiangAssistant.App.Services;
using QiangAssistant.Core;
using QiangAssistant.Tools.Tools;

namespace QiangAssistant.App.UI;

/// <summary>
/// 聊天式对话窗：和小秘像微信一样聊。可滚动回看、连续追问、长期记忆一目了然。
/// 气泡只放短提示，长对话在这里看——聊天回复 20 秒就消失、多轮上下文看不见，是之前最大的体验短板。
/// 复用 ChatTool（人设、多轮上下文、长期记忆提炼都在它里面），这里只管展示与输入。
/// </summary>
public sealed class ChatWindow : Window
{
    private readonly ToolServices _services;
    private readonly ChatTool _chat;
    private readonly Action<BallState>? _setBallState;
    private readonly StackPanel _stream = new();
    private readonly TextBox _input = new()
    {
        FontSize = 13.5,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        AcceptsReturn = false,
    };
    private readonly Button _send;
    private readonly TextBlock _placeholder = new()
    {
        Text = "想跟小秘说点什么？（Enter 发送）",
        Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
        FontSize = 13,
        IsHitTestVisible = false,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0),
    };
    private bool _busy;

    public ChatWindow(ToolServices services, Action<BallState>? setBallState = null)
    {
        _services = services;
        _chat = new ChatTool(services);
        _setBallState = setBallState;

        Title = "强哥小秘 · 和小秘聊天";
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/ball.png")); } catch { }
        Width = 380;
        Height = 520;
        MinWidth = 320;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF8));

        var root = new Grid { Margin = new Thickness(0) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 顶栏
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 消息流
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 输入条

        // ---- 顶栏 ----
        var top = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x3A, 0x5F)),
            Padding = new Thickness(14, 10, 14, 10),
            Child = MakeTopBar(),
        };
        Grid.SetRow(top, 0);
        root.Children.Add(top);

        // ---- 消息流 ----
        var scroll = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(12, 10, 12, 4), Child = _stream },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        scroll.SizeChanged += (_, _) => scroll.ScrollToEnd();
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // ---- 输入条 ----
        var inputRow = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xDE, 0xE7)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 8, 10, 8),
        };
        var inputHost = new Grid();
        inputHost.Children.Add(_input);
        inputHost.Children.Add(_placeholder);
        _send = new Button
        {
            Content = "发送",
            Style = (Style)Application.Current.TryFindResource("PrimaryButton")!,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(8, 0, 0, 0),
            IsEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_send, Dock.Right);
        dock.Children.Add(_send);
        dock.Children.Add(inputHost);
        inputRow.Child = dock;
        Grid.SetRow(inputRow, 2);
        root.Children.Add(inputRow);

        Content = root;

        _input.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _send.IsEnabled = _input.Text.Trim().Length > 0;
        };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !_busy)
            {
                Send();
                e.Handled = true;
            }
        };
        _send.Click += (_, _) => Send();

        // 开场白 + 既有历史摘要提示
        AddAssistant("强哥，我在。有事直说，也能闲聊几句。");
        var facts = AssistantMemory.Facts().Trim();
        if (facts.Length > 0)
            AddSystem($"小秘记着 {facts.Count(c => c == '\n') + 1} 件事（点右上角「记忆」可查看）");
    }

    private UIElement MakeTopBar()
    {
        var dock = new DockPanel { LastChildFill = true };

        var close = new Button
        {
            Content = "✕",
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 13,
            Cursor = Cursors.Hand,
            Padding = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(close, Dock.Right);
        close.Click += (_, _) => Close();
        dock.Children.Add(close);

        var memBtn = new Button
        {
            Content = "记忆",
            Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xA4, 0x5D)),
            Background = Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xA4, 0x5D)),
            BorderThickness = new Thickness(1),
            FontSize = 11.5,
            Cursor = Cursors.Hand,
            Padding = new Thickness(8, 1, 8, 1),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = AssistantMemory.FactsFile,
        };
        DockPanel.SetDock(memBtn, Dock.Right);
        memBtn.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(AssistantMemory.MemoryDir);
                if (!File.Exists(AssistantMemory.FactsFile)) File.WriteAllText(AssistantMemory.FactsFile, "", new System.Text.UTF8Encoding(false));
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AssistantMemory.FactsFile) { UseShellExecute = true });
            }
            catch { }
        };
        dock.Children.Add(memBtn);

        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock
        {
            Text = "小秘在线",
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
        });
        title.Children.Add(new TextBlock
        {
            Text = "交代过的事它会记住；重启也不忘",
            Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xC4, 0xD4)),
            FontSize = 10.5,
            Margin = new Thickness(0, 2, 0, 0),
        });
        dock.Children.Add(title);
        return dock;
    }

    private async void Send()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || _busy) return;
        _input.Clear();
        _busy = true;
        _send.IsEnabled = false;
        _send.Content = "…";
        _setBallState?.Invoke(BallState.Thinking);

        AddUser(text);
        var thinking = AddThinking();

        try
        {
            var req = new ToolRequest { ToolId = "assistant.chat", Parameters = new(), UserText = text };
            var result = await Task.Run(() => _chat.ExecuteAsync(req, null, CancellationToken.None));
            thinking.Visibility = Visibility.Collapsed;
            if (result.Success)
                AddAssistant(result.Message);
            else
                AddSystem($"（出错了）{result.FailureText()}");
        }
        catch (Exception ex)
        {
            thinking.Visibility = Visibility.Collapsed;
            AddSystem($"（出错了）{ex.Message}");
        }
        finally
        {
            _busy = false;
            _send.IsEnabled = _input.Text.Trim().Length > 0;
            _send.Content = "发送";
            _setBallState?.Invoke(BallState.Idle);
            _input.Focus();
        }
    }

    // ---- 消息气泡 ----

    private Border AddUser(string text)
    {
        var b = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x62, 0xB0)),
            CornerRadius = new CornerRadius(12, 12, 3, 12),
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(56, 3, 0, 3),
            MaxWidth = 300,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        b.Child = new TextBlock
        {
            Text = text,
            Foreground = Brushes.White,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        };
        _stream.Children.Add(b);
        return b;
    }

    private Border AddAssistant(string text)
    {
        var b = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12, 12, 12, 3),
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(0, 3, 56, 3),
            MaxWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Left,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE7, 0xEE)),
            BorderThickness = new Thickness(1),
        };
        b.Child = new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0x30, 0x41)),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        };
        _stream.Children.Add(b);
        return b;
    }

    private Border AddThinking()
    {
        var b = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11, 6, 11, 6),
            Margin = new Thickness(0, 3, 56, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Opacity = 0.75,
        };
        b.Child = new TextBlock
        {
            Text = "小秘在想…",
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9C)),
            FontSize = 12,
        };
        _stream.Children.Add(b);
        return b;
    }

    private void AddSystem(string text)
    {
        var t = new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(20, 5, 20, 5),
        };
        _stream.Children.Add(t);
    }
}
