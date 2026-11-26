using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QiangAssistant.App.Services;
using QiangAssistant.Core;

namespace QiangAssistant.App.UI;

/// <summary>
/// 文件拖到小秘后弹出的快捷菜单。
/// 顶部「对它说一句话」走完整指令管线；下面的动作按钮由能力目录生成，
/// 一级平铺成单列——拖进来就能看到全部功能，不折叠、不分组，按常用度从高到低排。
/// 带参数 schema 的动作在按钮区下方展开参数层（本地确定性执行，不经大模型），
/// 缺引擎的动作灰显但仍可点，点了给出原因与安装命令。
/// </summary>
public sealed class FileActionWindow : Window
{
    private static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly Brush ChipOnBack = Brush(0xE8, 0xED, 0xF4);
    private static readonly Brush ChipOnLine = Brush(0xC8, 0xA4, 0x5D);
    private static readonly Brush ChipOffBack = Brush(0xF4, 0xF6, 0xF9);
    private static readonly Brush ChipOffLine = Brush(0xD8, 0xDE, 0xE7);
    private static readonly Brush Muted = Brush(0x5A, 0x6B, 0x7B);
    private static readonly Brush Disabled = Brush(0xBD, 0xBD, 0xBD);
    private static readonly Brush Danger = Brush(0xD3, 0x2F, 0x2F);

    private readonly List<string> _files;
    private readonly TaskExecutor _executor;
    private readonly List<TargetContext> _targets;
    private readonly StackPanel _actionHost = new();
    private readonly Border _layerHost = new();
    private TextBox? _inputBox;
    private TextBlock? _placeholder;
    private FileCapabilityAction? _layerOwner;
    private Button? _submit;

    /// <summary>面板内容净宽：窗口 264 减去 Border 左右各 14 的内边距。一级平铺后整列都是功能按钮。</summary>
    private const double ContentWidth = 236;

    /// <summary>参数层展开后面板变高，宿主窗口要重新贴边定位，否则球靠屏幕边缘时会出屏。</summary>
    public event Action? ContentExpanded;

    public FileActionWindow(List<string> files, FileMenuModel model, TaskExecutor executor)
    {
        _files = files;
        _executor = executor;

        var root = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(14),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xDE, 0xE7)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Width = 264,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, Opacity = 0.25, ShadowDepth = 3 },
        };

        var stack = new StackPanel();
        root.Child = stack;

        var title = new TextBlock
        {
            Text = model.Title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        // 标题是最先看不全的一行：下载来的文件名尾巴比正题长，截断后根本认不出是哪个文件。
        title.ToolTip = Tip(string.Join("\n", model.Files.Select(file => file.Path)));
        stack.Children.Add(title);

        var warning = string.Join("；", model.Files
            .Select(file => file.Warning)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct());
        if (!string.IsNullOrWhiteSpace(warning))
        {
            stack.Children.Add(new TextBlock
            {
                Text = warning,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x6A, 0x2A)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        if (files.Count > 1)
        {
            stack.Children.Add(new TextBlock
            {
                Text = string.Join("、", files.Select(Path.GetFileName).Take(3)) + (files.Count > 3 ? " …" : ""),
                FontSize = 11,
                Foreground = Muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
                ToolTip = Tip(string.Join("\n", files.Select(Path.GetFileName))),
            });
        }

        stack.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8) });

        // ---- 一句话指令输入框 ----
        var first = files[0];
        _targets = new List<TargetContext>
        {
            new()
            {
                TargetType = model.Files[0].IsDirectory ? TargetType.Folder : TargetType.File,
                FilePath = first,
                FilePaths = files,
            },
        };

        _inputBox = new TextBox
        {
            FontSize = 13,
            Padding = new Thickness(8, 6, 8, 6),
        };
        var inputBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF7, 0xF7)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xDE, 0xE7)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = _inputBox,
            Margin = new Thickness(0, 0, 0, 8),
        };
        // 占位提示（TextBox 原生没有 placeholder，用覆盖层模拟）
        _placeholder = new TextBlock
        {
            Text = model.Hint,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
            Margin = new Thickness(10, 7, 0, 0),
            IsHitTestVisible = false,
        };
        var inputHost = new Grid();
        inputHost.Children.Add(inputBorder);
        inputHost.Children.Add(_placeholder);
        _inputBox.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = _inputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_submit is not null) _submit.IsEnabled = _inputBox.Text.Trim().Length > 0;
        };
        _inputBox.KeyDown += (_, e2) =>
        {
            if (e2.Key == Key.Enter && _inputBox.Text.Trim().Length > 0)
            {
                e2.Handled = true;
                SubmitText();
            }
            else if (e2.Key == Key.Escape)
            {
                Close();
            }
        };
        stack.Children.Add(inputHost);

        // ---- 能力目录生成的快捷动作：一级平铺单列 ----
        BuildActionButtons(model.Actions);

        _actionHost.Width = ContentWidth;

        _layerHost.Background = Brush(0xF4, 0xF6, 0xF9);
        _layerHost.BorderBrush = Brush(0xC8, 0xA4, 0x5D);
        _layerHost.BorderThickness = new Thickness(1);
        _layerHost.CornerRadius = new CornerRadius(10);
        _layerHost.Padding = new Thickness(10, 8, 10, 4);
        _layerHost.Margin = new Thickness(0, 2, 0, 6);
        _layerHost.Visibility = Visibility.Collapsed;

        var actionArea = new StackPanel();
        actionArea.Children.Add(_actionHost);
        actionArea.Children.Add(_layerHost);

        stack.Children.Add(new ScrollViewer
        {
            MaxHeight = 430,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = actionArea,
        });

        // 底部：确定（把输入框那句话交出去）+ 取消。只有取消时，用户打完字找不到提交入口，只能记得按 Enter。
        var bottom = new Grid();
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _submit = new Button
        {
            Content = "确定",
            Style = (Style)Application.Current.TryFindResource("PrimaryButton")!,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = false,
        };
        Grid.SetColumn(_submit, 0);
        var cancel = new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.TryFindResource("DangerButton")!,
        };
        Grid.SetColumn(cancel, 1);
        _submit.Click += (_, _) => SubmitText();
        cancel.Click += (_, _) => Close();
        bottom.Children.Add(_submit);
        bottom.Children.Add(cancel);
        stack.Children.Add(bottom);

        Content = root;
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
            // 注意：不能加 WS_EX_NOACTIVATE —— 输入框和参数层需要键盘焦点（真实踩坑：加了以后打不了字）
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) =>
        {
            // 拖放释放后前台是资源管理器，普通 Activate() 会被系统前台锁拒绝 → 输入框打不了字。
            // 用 AttachThreadInput 强制抢前台（与语音采集窗同一方案）。
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    var fore = GetForegroundWindow();
                    var cur = GetCurrentThreadId();
                    _ = AttachThreadInput(GetWindowThreadProcessId(fore, out _), cur, true);
                    _ = SetForegroundWindow(hwnd);
                    _ = SetActiveWindow(hwnd);
                    _ = AttachThreadInput(GetWindowThreadProcessId(GetForegroundWindow(), out _), cur, false);
                }
                catch { }
            }
            Activate();
            _inputBox?.Focus();
        };
        Deactivated += (_, _) => { };
    }

    /// <summary>输入框那句话交给完整指令管线（Enter 与「确定」共用这一条出口）。</summary>
    private void SubmitText()
    {
        var text = _inputBox!.Text.Trim();
        if (text.Length == 0) return;
        Close();
        _ = _executor.RunTextCommandAsync(text, _targets[0]);
    }

    // ============================ 动作按钮 ============================

    private void BuildActionButtons(IReadOnlyList<FileCapabilityAction> actions)
    {
        foreach (var entry in FileMenuLayout.Arrange(actions))
            _actionHost.Children.Add(MakeButton(entry.Items[0]));
    }

    private Button MakeButton(FileCapabilityAction action)
    {
        // 名字结尾那个「…」本意是「点开还要填一项」，但和「字太多被截了」长得一模一样，用户会以为显示不全。
        // 所以悬停时把要填的字段列出来，一眼就分得开。
        string? hint = action.State == FileCapabilityState.Unavailable
            ? action.UnavailableReason ?? "当前不可用"
            : action.NeedsParameters ? "点开要填：" + string.Join("、", action.Fields.Select(f => f.Label)) : null;
        var btn = ColumnChip(action.Label, hint);
        if (action.State == FileCapabilityState.Unavailable)
            btn.Foreground = Disabled;   // 保持 IsEnabled=true：禁用会吞掉鼠标事件，点了就拿不到「为什么不行」
        btn.Click += (_, _) => OnActionClicked(action);
        return btn;
    }

    private void OnActionClicked(FileCapabilityAction action)
    {
        if (action.State == FileCapabilityState.Unavailable)
        {
            ToggleLayer(action, BuildEngineHint(action));
            return;
        }
        if (action.NeedsParameters)
        {
            ToggleLayer(action, BuildParamPanel(action));
            return;
        }
        if (!string.IsNullOrWhiteSpace(action.Prefill) && _inputBox is not null && _placeholder is not null)
        {
            _placeholder.Visibility = Visibility.Collapsed;
            _inputBox.Text = action.Prefill;
            _inputBox.CaretIndex = _inputBox.Text.Length;
            _inputBox.Focus();
            return;
        }
        Close();
        Execute(action, action.Parameters);
    }

    // ============================ 参数层 / 引擎提示 ============================

    /// <summary>参数层与引擎提示铺在两列下方：内联在小列里会挤得填不下字段。</summary>
    private void ToggleLayer(FileCapabilityAction action, UIElement content)
    {
        if (ReferenceEquals(_layerOwner, action))
        {
            CloseLayer();
            return;
        }
        CloseLayer();
        _layerHost.Child = content;
        _layerHost.Visibility = Visibility.Visible;
        _layerOwner = action;
        ContentExpanded?.Invoke();
    }

    private void CloseLayer()
    {
        _layerHost.Child = null;
        _layerHost.Visibility = Visibility.Collapsed;
        _layerOwner = null;
    }

    private UIElement BuildEngineHint(FileCapabilityAction action)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = action.UnavailableReason ?? EngineHints.Describe(action.Requires),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Muted,
        });

        var command = EngineHints.InstallCommand(action.Requires);
        if (command is null) return panel;

        panel.Children.Add(new TextBlock
        {
            Text = command,
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Muted,
            Margin = new Thickness(0, 4, 0, 0),
        });
        var copy = MakeChip("复制安装命令");
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.HorizontalContentAlignment = HorizontalAlignment.Center;
        copy.Margin = new Thickness(0, 6, 0, 2);
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(command); copy.Content = "已复制到剪贴板"; }
            catch { copy.Content = "复制失败，请手动输入"; }
        };
        panel.Children.Add(copy);
        return panel;
    }

    private UIElement BuildParamPanel(FileCapabilityAction action)
    {
        var panel = new StackPanel();
        var error = new TextBlock
        {
            FontSize = 11,
            Foreground = Danger,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 2, 0, 2),
        };
        var inputs = new List<(string Key, Func<ReadResult> Read)>();
        foreach (var field in action.Fields)
            panel.Children.Add(BuildField(field, inputs));
        panel.Children.Add(error);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 2, 0, 2),
        };
        var start = MakeChip("开始");
        start.Style = (Style)Application.Current.TryFindResource("PrimaryButton")!;
        start.HorizontalAlignment = HorizontalAlignment.Left;
        start.HorizontalContentAlignment = HorizontalAlignment.Center;
        start.Margin = new Thickness(0, 0, 8, 0);
        var hide = MakeChip("收起");
        hide.HorizontalAlignment = HorizontalAlignment.Left;
        hide.HorizontalContentAlignment = HorizontalAlignment.Center;
        buttons.Children.Add(start);
        buttons.Children.Add(hide);
        panel.Children.Add(buttons);

        start.Click += (_, _) =>
        {
            var values = new Dictionary<string, object?>(action.Parameters);
            foreach (var (key, read) in inputs)
            {
                var result = read();
                if (!result.Ok)
                {
                    // 校验失败只在层内提示，不关窗也不执行
                    error.Text = result.Error;
                    error.Visibility = Visibility.Visible;
                    return;
                }
                if (result.Value is not null) values[key] = result.Value;
            }
            Close();
            Execute(action, values);
        };
        hide.Click += (_, _) => CloseLayer();
        return panel;
    }

    private sealed record ReadResult(bool Ok, string? Error, string? Value);

    private static UIElement BuildField(ParamField field, List<(string Key, Func<ReadResult> Read)> inputs)
    {
        switch (field.Kind)
        {
            case ParamKind.Bool:
            {
                var box = new CheckBox
                {
                    Content = field.Label,
                    FontSize = 12.5,
                    IsChecked = field.Default == "true",
                    Margin = new Thickness(0, 2, 0, 6),
                };
                inputs.Add((field.Key, () => new(true, null, box.IsChecked == true ? "true" : "false")));
                return box;
            }

            case ParamKind.Choice:
                return BuildChoice(field, inputs);

            case ParamKind.Text:
            {
                var box = new TextBox
                {
                    FontSize = 12,
                    Padding = new Thickness(6, 4, 6, 4),
                    Text = field.Default ?? "",
                };
                inputs.Add((field.Key, () =>
                {
                    var text = box.Text.Trim();
                    return new(true, null, text.Length == 0 ? null : text);
                }));
                return Labeled(field, box);
            }

            case ParamKind.Int:
            case ParamKind.Double:
            {
                bool isInt = field.Kind == ParamKind.Int;
                var box = NumericBox(isInt);
                box.Text = field.Default ?? "";
                inputs.Add((field.Key, () =>
                {
                    var text = box.Text.Trim();
                    // 留空 = 不下发这个参数，让工具用它自己的默认值
                    if (text.Length == 0) return new(true, null, null);
                    if (isInt)
                    {
                        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                            return new(false, $"「{field.Label}」要填整数{WithUnit(field)}。", null);
                        return OutOfRange(field, i) ?? new(true, null, i.ToString(CultureInfo.InvariantCulture));
                    }
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                        return new(false, $"「{field.Label}」要填数字{WithUnit(field)}。", null);
                    return OutOfRange(field, d) ?? new(true, null, d.ToString(CultureInfo.InvariantCulture));
                }));
                return Labeled(field, box);
            }

            default:
                return new TextBlock();
        }
    }

    private static UIElement BuildChoice(ParamField field, List<(string Key, Func<ReadResult> Read)> inputs)
    {
        var choices = field.Choices ?? [];
        if (choices.Count == 0)
        {
            inputs.Add((field.Key, () => new(true, null, null)));
            return new StackPanel();
        }
        var selected = field.Default ?? choices[0].Value;

        if (choices.Count > 6)
        {
            // 选项太多时 chip 会把 264px 的面板挤成好几行，改用下拉
            var combo = new ComboBox
            {
                FontSize = 12,
                ItemsSource = choices,
                DisplayMemberPath = nameof(ParamChoice.Label),
                Margin = new Thickness(0, 0, 0, 4),
            };
            combo.SelectedItem = choices.FirstOrDefault(c => c.Value == selected);
            inputs.Add((field.Key, () => new ReadResult(true, null, (combo.SelectedItem as ParamChoice)?.Value)));
            return Labeled(field, combo);
        }

        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        var chips = new List<(Button Btn, string Value)>();
        void Refresh()
        {
            foreach (var (btn, value) in chips)
            {
                bool on = value == selected;
                btn.Background = on ? ChipOnBack : ChipOffBack;
                btn.BorderBrush = on ? ChipOnLine : ChipOffLine;
                btn.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        foreach (var choice in choices)
        {
            var chip = MakeChip(choice.Label);
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            chip.HorizontalContentAlignment = HorizontalAlignment.Center;
            chip.Padding = new Thickness(8, 3, 8, 3);
            chip.Margin = new Thickness(0, 0, 6, 4);
            chip.Click += (_, _) => { selected = choice.Value; Refresh(); };
            chips.Add((chip, choice.Value));
            wrap.Children.Add(chip);
        }
        Refresh();
        inputs.Add((field.Key, () => new(true, null, selected)));
        return Labeled(field, wrap);
    }

    private static FrameworkElement Labeled(ParamField field, UIElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        panel.Children.Add(new TextBlock
        {
            Text = field.Unit is { Length: > 0 } unit ? $"{field.Label}（{unit}）" : field.Label,
            FontSize = 11,
            Foreground = Muted,
            Margin = new Thickness(0, 0, 0, 2),
        });
        panel.Children.Add(control);
        return panel;
    }

    private static TextBox NumericBox(bool allowDot)
    {
        var box = new TextBox { FontSize = 12, Padding = new Thickness(6, 4, 6, 4) };
        box.PreviewTextInput += (_, e) =>
        {
            foreach (var ch in e.Text)
                if (!char.IsDigit(ch) && !(allowDot && ch is '.' or ','))
                {
                    e.Handled = true;
                    return;
                }
        };
        return box;
    }

    private static ReadResult? OutOfRange(ParamField field, double value)
    {
        if (field.Min is not null && value < field.Min || field.Max is not null && value > field.Max)
            return new(false, $"「{field.Label}」{LimitText(field)}。", null);
        return null;
    }

    private static string WithUnit(ParamField field) =>
        field.Unit is { Length: > 0 } ? $"（{field.Unit}）" : "";

    private static string LimitText(ParamField field) => (field.Min, field.Max) switch
    {
        (not null, not null) => $"只能在 {Num(field.Min)}~{Num(field.Max)}{field.Unit} 之间",
        (not null, _) => $"不能小于 {Num(field.Min)}{field.Unit}",
        (_, not null) => $"不能大于 {Num(field.Max)}{field.Unit}",
        _ => "不合法",
    };

    private static string Num(double? value) => (value ?? 0).ToString("0.##", CultureInfo.InvariantCulture);

    private static Button MakeChip(string text) => new()
    {
        Content = text,
        Style = (Style)Application.Current.TryFindResource("ChipButton")!,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Margin = new Thickness(0, 0, 0, 6),
    };

    /// <summary>
    /// 单列按钮宽 236px，绝大多数动作名都能显示全，所以名字长了才挂「完整名字」的 ToolTip。
    /// hint 是另一回事——它补的是名字之外的信息，能显示全也照样值得提示。
    /// </summary>
    private static Button ColumnChip(string text, string? hint = null)
    {
        var chip = MakeChip("");
        chip.Padding = new Thickness(6, 5, 6, 5);
        var label = new TextBlock
        {
            Text = text,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        chip.Content = label;
        chip.SizeChanged += (_, _) =>
        {
            // 量的是按钮自己的可用宽度：SizeChanged 触发时子元素可能还没排版，读 label.ActualWidth 会拿到 0，
            // 那样每个按钮都会被判定成截断。14 = 左右内边距 6+6 加左右边框 1+1。
            if (chip.ToolTip is not null || chip.ActualWidth <= 0) return;
            var tip = TrimmedWidth(text, label) > chip.ActualWidth - 14 + .5
                ? hint is null ? text : text + "\n" + hint
                : hint;
            if (tip is not null) chip.ToolTip = Tip(tip);
        };
        return chip;
    }

    /// <summary>这段字不限宽要占多少 px。WPF 的 TextBlock 没有「是否被截断」可问，只能量。</summary>
    private static double TrimmedWidth(string text, TextBlock from) =>
        new FormattedText(text, CultureInfo.CurrentUICulture, from.FlowDirection,
            new Typeface(from.FontFamily, from.FontStyle, from.FontWeight, from.FontStretch),
            from.FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(from).PixelsPerDip).WidthIncludingTrailingWhitespace;

    /// <summary>提示条里的字要能换行，不然长路径会把浮窗撑得比菜单还宽。</summary>
    private static ToolTip Tip(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 300 },
    };

    // ============================ 执行 ============================

    private void Execute(FileCapabilityAction action, IReadOnlyDictionary<string, object?> values)
    {
        var parameters = new Dictionary<string, object?>(values);
        string? say = action.ConfirmTemplate is null
            ? null
            : ConfirmText.Expand(action.ConfirmTemplate, _files.Count, Path.GetFileName(_files[0]), parameters);
        _ = _executor.RunToolDirectAsync(action.ToolId, _targets, parameters, say, "文件菜单: " + action.ToolId);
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
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);
}
