using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QiangAssistant.App.Picker;
using QiangAssistant.App.Services;
using QiangAssistant.Core;
using QiangAssistant.Windows;
using QiangAssistant.Windows.Native;
using static QiangAssistant.Windows.Native.NativeMethods;

namespace QiangAssistant.App.UI;

public partial class QiangBallWindow : Window
{
    private BallController _controller = null!;
    private TargetPickerController _picker = null!;
    private Action _openSettings = () => { }, _openHistory = () => { }, _exit = () => { }, _openRecordPlan = () => { }, _openChat = () => { };
    private Action<int> _persistBallSize = _ => { };

    /// <summary>悬浮球内部一切几何/热区都按这个设计边长绘制；窗口实际边长可以变，靠 Viewbox 等比缩放。</summary>
    public const double DesignSize = 80.0;
    public const int MinBallSize = 56, MaxBallSize = 140;

    /// <summary>设计坐标系 → 当前窗口坐标系的换算因子：取点后乘它，落回 80×80 设计坐标。</summary>
    private double DesignScale => ActualWidth > 1 ? ActualWidth / DesignSize : 1.0;
    /// <summary>果心在屏幕上的绝对位置（DIP），礼花/流星用它；按比例随之缩放。</summary>
    private Point BallCenterScreen() => new(Left + ActualWidth * 0.475, Top + ActualHeight * 0.60);

    private enum Mode { None, Pressing, Dragging, VoicePending, VoiceActive, PickerDrag }
    private Mode _mode = Mode.None;
    private POINT _downScreen, _lastScreen;
    private DispatcherTimer? _voiceHoldTimer;
    public BallState LastState { get; private set; } = BallState.Idle;

    // ---------------- 表情系统 ----------------
    // 每个状态一张 320×320 表情图（Assets/Expressions，人物与横幅与默认形象一致）。
    // 资源在首次 SetStatus 时按需加载并常驻：一共 7 张解码后约 2.8MB，可忽略。
    private static readonly Dictionary<BallState, ImageSource> _faces = new()
    {
        [BallState.Thinking] = LoadFace("thinking"),
        [BallState.Executing] = LoadFace("executing"),
        [BallState.Success] = LoadFace("success"),
        [BallState.Failed] = LoadFace("failed"),
        [BallState.Listening] = LoadFace("listening"),
        [BallState.WaitingConfirm] = LoadFace("waiting"),
        [BallState.Recording] = LoadFace("recording"),
    };

    private static ImageSource? LoadFace(string name)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/Expressions/{name}.png", UriKind.Absolute);
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = uri;
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null; // 表情图缺失时保持默认形象，不崩
        }
    }

    private ImageSource? _faceCurrent;
    private ImageSource? _defaultFace;
    private static readonly TimeSpan FaceFade = TimeSpan.FromMilliseconds(240);

    /// <summary>按状态换表情：双图层交叉淡化，直接换 Source 会闪一帧空白。
    /// 状态没有专属表情（如 Idle）时回到默认形象，路径与切表情完全一致。</summary>
    private void SetFace(BallState state)
    {
        _faces.TryGetValue(state, out var target);
        if (ReferenceEquals(_faceCurrent, target)) return; // 重复同状态不重播
        _faceCurrent = target;
        _defaultFace ??= BallArt.Source; // 首次换脸前记下默认形象
        var shown = target ?? _defaultFace;
        if (shown is null) return;

        BallArtNext.Source = shown;
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = FaceFade };
        fade.Completed += (_, _) =>
        {
            // 淡入完成，落到底层图；期间若状态又变了（Source 被新一轮覆盖），就不落底
            if (ReferenceEquals(BallArtNext.Source, shown))
            {
                BallArt.Source = shown;
                BallArtNext.BeginAnimation(UIElement.OpacityProperty, null);
                BallArtNext.Opacity = 0;
                BallArtNext.Source = null;
            }
        };
        BallArtNext.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public QiangBallWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MakeToolWindow();
    }

    public void Init(BallController controller, TargetPickerController picker,
        Action openSettings, Action openHistory, Action exit, Action openRecordPlan, Action<int> persistBallSize,
        Action? openChat = null)
    {
        _controller = controller;
        _picker = picker;
        _openSettings = openSettings;
        _openHistory = openHistory;
        _exit = exit;
        _openRecordPlan = openRecordPlan;
        _persistBallSize = persistBallSize;
        _openChat = openChat ?? _openChat;
        StartMeteorClock();
    }

    /// <summary>设置悬浮球边长（DIP）。保持中心不动，越界则夹回屏幕内；Viewbox 自动缩放内部画面。</summary>
    public void SetBallSize(int dip, bool persist = false)
    {
        dip = Math.Max(MinBallSize, Math.Min(MaxBallSize, dip));
        if (Math.Abs(dip - Width) < 0.5) return;
        var oldW = ActualWidth > 0 ? ActualWidth : Width;
        var cx = Left + oldW / 2.0;
        var cy = Top + (ActualHeight > 0 ? ActualHeight : Height) / 2.0;
        Width = Height = dip;
        App.GlobalBallSize = dip;
        if (IsLoaded)
        {
            Left = cx - dip / 2.0;
            Top = cy - dip / 2.0;
            ClampToScreen();
            SavePosition();
        }
        UpdateSizeMenuChecks();
        if (persist) _persistBallSize(dip);
    }

    private void ClampToScreen()
    {
        try
        {
            var vs = DpiHelper.GetVirtualScreenRect();
            var scale = DpiHelper.GetScaleForPoint(vs.X + vs.Width / 2, vs.Y + vs.Height / 2);
            double vx = vs.X / scale, vy = vs.Y / scale, vw = vs.Width / scale, vh = vs.Height / scale;
            Left = Math.Max(vx, Math.Min(Left, vx + vw - Width));
            Top = Math.Max(vy, Math.Min(Top, vy + vh - Height));
        }
        catch { }
    }

    private void UpdateSizeMenuChecks()
    {
        SizeSmall.IsChecked = Math.Abs(Width - 56) < 1;
        SizeMid.IsChecked = Math.Abs(Width - 80) < 1;
        SizeLarge.IsChecked = Math.Abs(Width - 108) < 1;
        SizeHuge.IsChecked = Math.Abs(Width - 140) < 1;
    }

    // ---------------- 外观 ----------------

    public void SetStatus(BallState state)
    {
        // 一次性动效（成功/失败）不能被紧接着的 Idle 掐掉：TaskExecutor 的 finally 在 SetStatus(Success)
        // 之后立刻 SetStatus(Idle)，中间隔着 0 毫秒，礼花和绿环在第一帧就被 StopStateFx 撤干净——
        // 用户看到的"成功的时候好像没有什么状态效果"就是这么来的。让这一下先放完，再补归位。
        if (state is BallState.Idle && _oneShot) { _idleQueued = true; return; }
        LastState = state;
        StopStateFx();
        // 执行中也继续转：Thinking 常常只有一两秒，光带刚起步就停会被看成"卡住了"
        SetOrbit(state is BallState.Thinking or BallState.Executing);
        switch (state)
        {
            // 思考和执行不画实心光环：新美术图自带一条倾斜的轨道环，再套一圈正圆就成了两个对不上的环，
            // 很廉价。这两种状态由跑动的亮珠表态，区别只用速度：想事情 1.9 秒一圈，动手 0.95 秒。
            case BallState.Thinking: SecondComet(false); break;
            case BallState.Executing: SecondComet(true); break;
            case BallState.Listening:
            case BallState.Idle: StartBreath(); break;
            case BallState.WaitingConfirm:
                SetRing("#FFC8A45D", 1.0); StartRingPulse(); break;
            case BallState.Success:
                SetRing("#FF66BB6A"); RingPopThenFade(); HopFruit(); Burst(); OneShot(1.35); break;
            case BallState.Failed:
                SetRing("#FFEF5350"); RingFlashThenFade(); Shake(); OneShot(1.35); break;
            case BallState.Recording:
                SetRing("#FFEF5350", 0.9); StartRecDotPulse(); break;
            default: StatusRing.Opacity = 0; break;
        }
        // 表情跟状态走：在动效分派完之后换脸，交叉淡化不与光环动画抢帧
        SetFace(state);
    }

    private bool _oneShot, _idleQueued;
    private BallFxWindow? _burst, _meteor;
    private DispatcherTimer? _meteorTimer;

    /// <summary>给一次性动效撑一个"别打断"的窗口期，到点如果中途有人要 Idle 就补上那句。</summary>
    private void OneShot(double seconds)
    {
        _oneShot = true;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            _oneShot = false;
            if (!_idleQueued) return;
            _idleQueued = false;
            SetStatus(BallState.Idle);
        };
        t.Start();
    }

    /// <summary>成功：在果子外面炸一发小礼花。单独一层点击穿透的窗，理由见 <see cref="BallFxWindow"/>。</summary>
    private void Burst()
    {
        _burst?.Close();
        var w = BallFxWindow.Burst(BallCenterScreen());
        w.Closed += (_, _) => { if (ReferenceEquals(_burst, w)) _burst = null; };
        _burst = w;
        w.Show();
    }

    /// <summary>空闲时划过一颗流星：2~5 秒随机一次，只在静止、且上一次还没放完时划，
    /// 免得和礼花/报错抖在同一帧里互相盖掉。不挂状态机是因为流星不属于任何一种状态——
    /// 它的作用就是让"挂着不动"的桌面持续有东西经过，纯氛围。</summary>
    private void StartMeteorClock()
    {
        _meteorTimer = new DispatcherTimer { Interval = NextMeteorGap() };
        _meteorTimer.Tick += (_, _) =>
        {
            _meteorTimer!.Interval = NextMeteorGap();
            if (LastState != BallState.Idle || _oneShot || _meteor != null) return;
            var w = BallFxWindow.Meteor(BallCenterScreen());
            w.Closed += (_, _) => { if (ReferenceEquals(_meteor, w)) _meteor = null; };
            _meteor = w;
            w.Show();
        };
        _meteorTimer.Start();
    }

    private static TimeSpan NextMeteorGap() => TimeSpan.FromSeconds(2 + Random.Shared.NextDouble() * 3);

    private bool _orbitOn;

    /// <summary>轨道光带的跑动开关。停的时候先淡出再撤动画——先撤的话亮珠会瞬间跳回轨道起点，在淡出途中闪一下。</summary>
    private void SetOrbit(bool on)
    {
        if (on == _orbitOn) return;
        _orbitOn = on;
        var sb = (Storyboard)FindResource("OrbitSpin");
        if (on)
        {
            sb.Begin(this, true);
            OrbitLayer.BeginAnimation(OpacityProperty, new DoubleAnimation { To = 1, Duration = TimeSpan.FromMilliseconds(220) });
            return;
        }
        var fade = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(320) };
        fade.Completed += (_, _) => { if (!_orbitOn) sb.Stop(this); };
        OrbitLayer.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>执行中多点：轨道对面再亮一颗珠。只用亮灭区分状态，不改星环速度——
    /// 换速度就得换故事板，切换那一瞬亮珠会瞬移到轨道起点。</summary>
    private void SecondComet(bool on) => OrbitHead2.BeginAnimation(OpacityProperty, new DoubleAnimation
    {
        To = on ? 1.0 : 0.0, Duration = TimeSpan.FromMilliseconds(180)
    });

    // ---- 各状态的动作 ----
    // 一律用 target.BeginAnimation 直接打在具名变换上，不走 Storyboard：
    // 目标是 ScaleTransform/TranslateTransform 这种 Freezable 时，Storyboard 得靠 NameScope 里的
    // PropertyPath 找它，写错一个括号就是静默不动画；BeginAnimation 编译期就能查出来。

    private void StopStateFx()
    {
        Clear(StatusRing, UIElement.OpacityProperty);
        Clear(BreathScale, ScaleTransform.ScaleXProperty);
        Clear(BreathScale, ScaleTransform.ScaleYProperty);
        Clear(RingScale, ScaleTransform.ScaleXProperty);
        Clear(RingScale, ScaleTransform.ScaleYProperty);
        Clear(ShakeX, TranslateTransform.XProperty);
        Clear(ShakeX, TranslateTransform.YProperty);
        Clear(RecDot, UIElement.OpacityProperty);
    }

    // BeginAnimation 在 UIElement 和 Animatable（变换那一系）上各有一份、没有共同接口，只能分两个重载。
    // 局部函数不能重载，所以写成类型成员。
    private static void Clear(UIElement target, DependencyProperty p) => target.BeginAnimation(p, null);
    private static void Clear(Animatable target, DependencyProperty p) => target.BeginAnimation(p, null);

    /// <summary>听人说话：整个球缓慢地一鼓一收、同时微微上抬，像屏息在听。
    /// 幅度只有 3.2%：再大轨道环的两端就会被 80 的窗口切掉。光有缩放其实看不太出来（截图验过），
    /// 所以配一个同周期的 2px 上浮，两个一起才读得出"它在动"。</summary>
    private void StartBreath()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            BreathScale.BeginAnimation(p, new DoubleAnimation
            {
                From = 1.0, To = 1.032, Duration = TimeSpan.FromMilliseconds(700),
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease
            });
        // 只往上、不往下：果子下缘本来就贴着 78，往下挪会把底边切掉一线
        ShakeX.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
        {
            From = 0.0, To = -2.0, Duration = TimeSpan.FromMilliseconds(700),
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease
        });
    }

    /// <summary>只换环的颜色、不动明暗：成功/失败这两种环的亮灭由自己的关键帧管，
    /// 这里再补一个淡出动画只会跟它们抢同一个属性。</summary>
    private void SetRing(string color) => StatusRing.Stroke = (Brush)new BrushConverter().ConvertFromString(color)!;

    private void SetRing(string color, double opacity)
    {
        SetRing(color);
        StatusRing.BeginAnimation(OpacityProperty, new DoubleAnimation { To = opacity, Duration = TimeSpan.FromMilliseconds(120) });
    }

    /// <summary>等你确认：橙环在 0.45↔1 之间慢慢喘，比常亮更"在叫人"。</summary>
    private void StartRingPulse() => StatusRing.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
    {
        From = 0.45, To = 1.0, Duration = TimeSpan.FromMilliseconds(620),
        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
    });

    /// <summary>成功：绿环从果子身上撑开一圈并淡掉，同时果子往上顶一下。做完就归位，不留常亮环——
    /// 环一直亮着会让人以为事情还没完。</summary>
    private void RingPopThenFade()
    {
        StatusRing.BeginAnimation(UIElement.OpacityProperty, KeyFrames((0, 0.95), (0.12, 0.95), (0.62, 0.0)));
        RingScale.BeginAnimation(ScaleTransform.ScaleXProperty, KeyFrames((0, 0.86), (0.62, 1.18)));
        RingScale.BeginAnimation(ScaleTransform.ScaleYProperty, KeyFrames((0, 0.86), (0.62, 1.18)));
    }

    private void HopFruit()
    {
        foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            BreathScale.BeginAnimation(p, KeyFrames((0, 1.0), (0.16, 1.12), (0.42, 1.0)));
    }

    /// <summary>失败：红环亮两下再淡掉。两下各有一个 0.2 秒的平台——
    /// 原来写成 0.16 秒的尖峰，截图逐帧验下来根本撞不上亮的时刻，用户更看不见"闪"，只看到没反应。</summary>
    private void RingFlashThenFade() =>
        StatusRing.BeginAnimation(UIElement.OpacityProperty,
            KeyFrames((0, 1.0), (0.2, 1.0), (0.32, 0.12), (0.46, 1.0), (0.66, 1.0), (1.25, 0.0)));

    private void Shake() =>
        ShakeX.BeginAnimation(TranslateTransform.XProperty,
            KeyFrames((0, 0.0), (0.07, -3.2), (0.16, 3.0), (0.25, -2.2), (0.33, 1.6), (0.42, 0.0)));

    private void StartRecDotPulse() => RecDot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
    {
        From = 0.35, To = 1.0, Duration = TimeSpan.FromMilliseconds(900),
        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
    });

    /// <summary>关键帧动画小工具：每个点是「第几秒 → 取值」，段末用 EaseOut 收住。</summary>
    private static DoubleAnimationUsingKeyFrames KeyFrames(params (double at, double value)[] samples)
    {
        var anim = new DoubleAnimationUsingKeyFrames();
        for (int i = 0; i < samples.Length; i++)
        {
            var kf = new EasingDoubleKeyFrame(samples[i].value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(samples[i].at)));
            if (i > 0) kf.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            anim.KeyFrames.Add(kf);
        }
        return anim;
    }

    public void SetRecording(bool on) => RecDot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>气泡/面板的锚点（小秘右侧中部，DIP 坐标）。</summary>
    public Point AnchorPointDip() => new(Left + ActualWidth + 4, Top + 12);

    // ---------------- 鼠标区域 ----------------

    private bool InLeafZone(Point p) => p.X > 42 && p.Y < 36;
    private bool InBall(Point p)
    {
        var cx = 38.0; var cy = 48.0; var r = 30.0;
        return (p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy) <= r * r;
    }
    private bool InUpperHalf(Point p) => p.Y < 48;

    /// <summary>红点的圆心在 (19.5, 27.5)、半径约 6（含描边）；判定放宽到 9，点偏一点也算点在它身上。</summary>
    private static bool HitRecDot(Point p) => (p.X - 19.5) * (p.X - 19.5) + (p.Y - 27.5) * (p.Y - 27.5) <= 81;

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 放大后取点换算回 80×80 设计坐标系，下面的叶子/球体/红点判定全部保持原样。
        var raw = e.GetPosition(this);
        var p = new Point(raw.X / DesignScale, raw.Y / DesignScale);
        // 红点是纯指示灯：开始/结束录屏一律走右键菜单。以前落在它身上的按下会被当成点了球的上半部，
        // 于是"想停录屏却弹出了指令框"——看起来就像红点没效果。
        if (RecDot.Visibility == Visibility.Visible && HitRecDot(p)) { e.Handled = true; return; }
        GetCursorPos(out var cur);
        _downScreen = _lastScreen = cur;

        if (InLeafZone(p))
        {
            _mode = Mode.PickerDrag;
            _picker.Begin();
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (InBall(p))
        {
            if (InUpperHalf(p))
            {
                _mode = Mode.VoicePending;
                StartVoiceHoldTimer();
            }
            else
            {
                _mode = Mode.Pressing;
            }
            CaptureMouse();
            e.Handled = true;
        }
    }

    private void StartVoiceHoldTimer()
    {
        _voiceHoldTimer?.Stop();
        _voiceHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(200, App.GlobalVoiceHoldMs)) };
        _voiceHoldTimer.Tick += (_, _) =>
        {
            _voiceHoldTimer?.Stop();
            if (_mode == Mode.VoicePending)
            {
                _mode = Mode.VoiceActive;
                SetStatus(BallState.Listening);
                _controller.AppVoice?.BeginListening();
            }
        };
        _voiceHoldTimer.Start();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        switch (_mode)
        {
            case Mode.PickerDrag:
                _picker.OnMove();
                e.Handled = true;
                break;
            case Mode.Pressing or Mode.VoicePending:
            {
                GetCursorPos(out var cur);
                if (Math.Abs(cur.X - _downScreen.X) + Math.Abs(cur.Y - _downScreen.Y) > 8)
                {
                    if (_mode == Mode.VoicePending) { _voiceHoldTimer?.Stop(); }
                    _mode = Mode.Dragging;
                }
                break;
            }
            case Mode.Dragging:
            {
                GetCursorPos(out var cur);
                var scale = DpiHelper.GetScaleForPoint(cur.X, cur.Y);
                Left += (cur.X - _lastScreen.X) / scale;
                Top += (cur.Y - _lastScreen.Y) / scale;
                _lastScreen = cur;
                e.Handled = true;
                break;
            }
        }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        switch (_mode)
        {
            case Mode.PickerDrag:
                _picker.End();
                break;
            case Mode.VoicePending:
                _voiceHoldTimer?.Stop();
                OpenCommandPanel();
                break;
            case Mode.VoiceActive:
                _controller.AppVoice?.FinishListening();
                // 松手不等于结束：VoiceController 还要轮询 400ms×N 等识别文字稳定，这段用 Thinking 表态，
                // 回到 Idle 会让人以为话没被收到。
                SetStatus(BallState.Thinking);
                break;
            case Mode.Dragging:
                SavePosition();
                SnapToEdge();
                break;
        }
        _mode = Mode.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    // ---------------- 悬停反馈 / 拖放 ----------------

    private void OnMouseEnter(object sender, MouseEventArgs e) => AnimateScale(1.07);
    private void OnMouseLeave(object sender, MouseEventArgs e) => AnimateScale(1.0);
    private void OnDragEnter(object sender, DragEventArgs e) => AnimateScale(1.14);
    private void OnDragLeave(object sender, DragEventArgs e) => AnimateScale(1.0);

    private void AnimateScale(double to)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        HoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        HoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        AnimateScale(1.0);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            // 最近文件登记在 ShowFileMenu 里（三条入口共用）
            _controller.ShowFileMenu(files.ToList());
            e.Handled = true;
        }
    }

    // ---------------- 位置记忆 / 吸边 ----------------

    public void SavePosition()
    {
        try
        {
            File.WriteAllText(Paths.BallPosFile, Json.Serialize(new { x = Left, y = Top, size = (int)Math.Round(Width) }));
        }
        catch { }
    }

    public void RestorePosition()
    {
        try
        {
            double x = double.NaN, y = double.NaN;
            if (File.Exists(Paths.BallPosFile))
            {
                var el = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Paths.BallPosFile)).RootElement;
                if (el.TryGetProperty("x", out var ex)) x = ex.GetDouble();
                if (el.TryGetProperty("y", out var ey)) y = ey.GetDouble();
                if (el.TryGetProperty("size", out var es) && es.TryGetInt32(out var sz))
                    SetBallSize(sz); // 文件里的尺寸优先；旧文件没有 size 则保留启动时的设置值
            }
            var vs = DpiHelper.GetVirtualScreenRect();
            var scale = DpiHelper.GetScaleForPoint(vs.X + vs.Width / 2, vs.Y + vs.Height / 2);
            double dipVx = vs.X / scale, dipVy = vs.Y / scale, dipVw = vs.Width / scale, dipVh = vs.Height / scale;
            if (double.IsNaN(x) || double.IsNaN(y) ||
                x < dipVx || x > dipVx + dipVw - Width || y < dipVy || y > dipVy + dipVh - Height)
            {
                x = dipVx + dipVw - Width - Width; // 默认右上角（留出一个球宽）
                y = dipVy + dipVh * 0.28;
            }
            Left = x; Top = y;
        }
        catch
        {
            Left = 1200; Top = 260;
        }
    }

    private void SnapToEdge()
    {
        var vs = DpiHelper.GetVirtualScreenRect();
        var scale = DpiHelper.GetScaleForPoint(vs.X + vs.Width / 2, vs.Y + vs.Height / 2);
        double dipVx = vs.X / scale, dipVw = vs.Width / scale, dipVy = vs.Y / scale, dipVh = vs.Height / scale;
        const double threshold = 26;
        if (App.GlobalSnapToEdge)
        {
            if (Left - dipVx < threshold) Left = dipVx + 2;
            else if (dipVx + dipVw - (Left + ActualWidth) < threshold) Left = dipVx + dipVw - ActualWidth - 2;
        }
        SavePosition();
    }

    // ---------------- 命令面板 / 菜单 ----------------

    private CommandPanelWindow? _panel;
    public bool HasOpenPanel => _panel is { IsLoaded: true };
    public void OpenCommandPanel(TargetContext? target = null)
    {
        ClosePanel();
        _panel = new CommandPanelWindow(this, _controller.Executor, target);
        _controller.PositionNearBall(_panel);
        _panel.Show();
        _panel.ActivateInput();
    }

    public void ClosePanel() { _panel?.Close(); _panel = null; }

    private void OnMenuOpenBrowser(object sender, RoutedEventArgs e) =>
        _controller.Executor.RunToolDirectAsync("browser.open_url", new(), new() { ["url"] = "about:blank" }, "正在打开 AI 浏览器…", "打开 AI 浏览器");

    /// <summary>
    /// 菜单每次打开时按录制状态只留一项。两项并列时，正在录的人还是会去点「开始录屏」，
    /// 然后被"已经在录了"挡回来——那是我们没读懂自己已经显示在球上的红点。
    /// </summary>
    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        var recording = _controller.Recorder?.IsRecording == true;
        MenuStartRecord.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        MenuStopRecord.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        UpdateSizeMenuChecks();
        RebuildDynamicMenus();
    }

    private void OnMenuBallSize(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem mi) return;
        if (int.TryParse(mi.Tag?.ToString(), out var dip))
            SetBallSize(dip, persist: true);
    }

    /// <summary>鼠标悬停在球上滚轮：向上调大、向下调小，每格 8 DIP，落盘做防抖交给菜单/设置。</summary>
    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_mode is Mode.Dragging or Mode.PickerDrag) { e.Handled = true; return; }
        if (e.Delta == 0) return;
        const int step = 8;
        var next = (int)Math.Round((Width + (e.Delta > 0 ? step : -step)) / step) * step;
        SetBallSize(next, persist: true);
        e.Handled = true;
    }

    private void OnMenuStartRecord(object sender, RoutedEventArgs e) => StartRecording();
    private void OnMenuStopRecord(object sender, RoutedEventArgs e) => StopRecording();

    /// <summary>菜单/面板上的「开始录屏」：先弹取景向导，用户点确认才真的开录。</summary>
    public void StartRecording() => _openRecordPlan();
    public void StopRecording() => _controller.Executor.RunToolDirectAsync("win.stop_recording", new(), userText: "停止录屏");

    private void OnMenuHistory(object sender, RoutedEventArgs e) => _openHistory();
    private void OnMenuSettings(object sender, RoutedEventArgs e) => _openSettings();
    private void OnMenuChat(object sender, RoutedEventArgs e) => _openChat();
    private void OnMenuExit(object sender, RoutedEventArgs e) => _exit();

    /// <summary>菜单每次打开时动态填充「常用」与「全部功能」：常用来自 usage.json 置顶，全部按前缀分组浏览。</summary>
    private void RebuildDynamicMenus()
    {
        // ---- 常用：按真实使用次数置顶 5 个（排除会弹确认窗的系统性入口）----
        try
        {
            var usage = new QiangAssistant.Core.UsageStore();
            var top = _controller.Registry.All
                .Where(t => usage.Count(t.Id) > 0)
                .OrderByDescending(t => usage.Count(t.Id))
                .Take(5)
                .ToList();
            var frequent = (System.Windows.Controls.MenuItem?)BallMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                .FirstOrDefault(m => m.Name == "MenuFrequent");
            if (frequent is not null)
            {
                frequent.Visibility = top.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                frequent.Items.Clear();
                foreach (var t in top)
                    frequent.Items.Add(MakeToolMenuItem($"[{usage.Count(t.Id)}] {t.Name}", t.Id, t.Name));
            }
        }
        catch { }

        // ---- 全部功能：按前缀分组，只建一次 ----
        try
        {
            var all = (System.Windows.Controls.MenuItem?)BallMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                .FirstOrDefault(m => m.Name == "MenuAllTools");
            if (all is { HasItems: false })
            {
                foreach (var (group, prefixes) in ToolGroups)
                {
                    var tools = _controller.Registry.All
                        .Where(t => prefixes.Any(p => t.Id.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                    if (tools.Count == 0) continue;
                    var sub = new System.Windows.Controls.MenuItem { Header = $"{group}（{tools.Count}）" };
                    foreach (var t in tools.OrderBy(t => t.Id))
                        sub.Items.Add(MakeToolMenuItem(t.Name, t.Id, t.Name));
                    all.Items.Add(sub);
                }
            }
        }
        catch { }
    }

    /// <summary>工具分组表：右键菜单「全部功能」的浏览结构。兜底组放最后。</summary>
    private static readonly (string Group, string[] Prefixes)[] ToolGroups =
    {
        ("文件处理", new[] { "file." }),
        ("微信", new[] { "wechat." }),
        ("网页与抖音", new[] { "browser.", "douyin." }),
        ("屏幕与识别", new[] { "ocr.", "screen.", "vision." }),
        ("电脑操作", new[] { "win.", "ui.", "app.", "sys." }),
        ("音乐", new[] { "netmusic." }),
        ("对话与剪贴板", new[] { "assistant.", "clip." }),
    };

    private System.Windows.Controls.MenuItem MakeToolMenuItem(string header, string toolId, string toolName)
    {
        var mi = new System.Windows.Controls.MenuItem { Header = header, Tag = (toolId, toolName) };
        mi.Click += OnRunToolFromMenu;
        return mi;
    }

    /// <summary>「常用/全部功能」里点一个工具：没拖目标就按纯指令跑，缺目标的工具自己会说要文件。</summary>
    private void OnRunToolFromMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem mi || mi.Tag is not (string toolId, string toolName)) return;
        _controller.Executor.RunToolDirectAsync(toolId, new(), new(), $"正在{toolName}…", toolName);
    }

    // ---------------- 工具窗口样式 ----------------

    private void MakeToolWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE);
    }

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    protected override void OnClosed(EventArgs e)
    {
        _voiceHoldTimer?.Stop();
        _meteorTimer?.Stop();
        _burst?.Close();
        _meteor?.Close();
        base.OnClosed(e);
    }
}
