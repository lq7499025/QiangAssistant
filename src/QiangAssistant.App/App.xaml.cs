using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using QiangAssistant.App.Picker;
using QiangAssistant.App.Services;
using QiangAssistant.App.UI;
using QiangAssistant.App.Voice;
using QiangAssistant.Core;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Tools;
using QiangAssistant.Windows;
using QiangAssistant.Windows.AppManagement;
using QiangAssistant.Windows.Search;
using QiangAssistant.Windows.Shell;

namespace QiangAssistant.App;

public partial class App : Application
{
    /// <summary>设置保存后即时生效的全局开关（悬浮球直接读取）。</summary>
    public static bool GlobalSnapToEdge { get; set; } = true;
    public static int GlobalVoiceHoldMs { get; set; } = 350;
    public static int GlobalBallSize { get; set; } = 80;
    /// <summary>设置页拖动滑块时即时预览悬浮球大小。</summary>
    public static Action<int>? ApplyBallSize;

    private static Mutex? _single;
    private FileLogger _log = null!;
    private DpapiSecretStore _secrets = null!;
    private AppSettings _settings = null!;
    private RecordingChromeService? _chrome;
    private SettingsStore _settingsStore = null!;
    private ToolServices _services = null!;
    private ToolRegistry _registry = null!;
    private TaskRouter _router = null!;
    private TaskHistoryStore _history = null!;
    private UsageStore _usage = null!;
    private AgentClient _agent = null!;
    private FFmpegRecorder _recorder = null!;
    private UiAutomationService _uia = null!;
    private TargetIdentifier _identifier = null!;
    private TaskExecutor _executor = null!;
    private BallController _controller = null!;
    private TargetPickerController _picker = null!;
    private VoiceController _voice = null!;
    private QiangBallWindow _ball = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        _single = new Mutex(true, @"Local\QiangAssistant.SingleInstance", out var isNew);
        if (!isNew)
        {
            MessageBox.Show("强哥小秘已经在运行了（请查看桌面上的小秘）。", "强哥小秘", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        Paths.EnsureAll();
        var debug = Environment.GetEnvironmentVariable("QIANG_DEBUG") == "1";
        _log = new FileLogger(debug);
        _log.Info("==== 强哥小秘启动 ====");

        _secrets = new DpapiSecretStore();
        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();
        _history = new TaskHistoryStore(keepDays: _settings.HistoryKeepDays);
        _usage = new UsageStore();
        _agent = new AgentClient(_settings, _secrets, _log);
        // 联系人模糊音匹配的拼音表：从 Agent /pinyin/table 拉全量（pypinyin 可选依赖，拉不到自动退化）
        PinyinHelper.TableProvider = () =>
        {
            var resp = _agent.Post("pinyin/table", new(), 30);
            if (resp is null || !resp.TryGetValue("table", out var t) || t is not System.Text.Json.JsonElement je
                || je.ValueKind != System.Text.Json.JsonValueKind.Object)
                return null;
            var dict = new Dictionary<char, List<string>>();
            foreach (var prop in je.EnumerateObject())
            {
                if (prop.Name.Length == 0 || prop.Value.ValueKind != System.Text.Json.JsonValueKind.Array)
                    continue;
                var readings = prop.Value.EnumerateArray()
                    .Select(e2 => e2.GetString() ?? "").Where(s2 => s2.Length > 0).ToList();
                if (readings.Count > 0) dict[prop.Name[0]] = readings;
            }
            return dict;
        };

        // 环境变量首次注入 API Key（开发便利，键值落 DPAPI，不进明文）
        var envKey = Environment.GetEnvironmentVariable("QIANG_API_KEY");
        if (!string.IsNullOrWhiteSpace(envKey)) _secrets.SetSecret("llm_key", envKey);

        // 隐藏诊断入口：--pdf-toolbox <watermark|compress|stretch|unlock> <file.pdf...>
        // 直接跑后台执行器、写出成品后退出，用于真机验证；正常双击启动不走这条路径。
        var argv = Environment.GetCommandLineArgs();
        if (argv.Length >= 3 && argv[1] == "--pdf-toolbox")
        {
            var diagFiles = argv.Skip(3).Where(File.Exists).ToList();
            Dispatcher.BeginInvoke(async () =>
            {
                var result = await PdfFastEngine.RunAsync(argv[2], diagFiles, null, null, CancellationToken.None, _log);
                Console.WriteLine("DIAG_RESULT: " + (result.Success ? "OK " + string.Join("|", result.OutputFiles) : "FAIL " + result.Error));
                Shutdown();
            });
            return;
        }

        // 悬浮球（先按设置尺寸建窗口，再在后面 RestorePosition，避免吸边/越界判断用了错的宽度）
        _ball = new QiangBallWindow();
        _ball.SetBallSize(_settings.BallSizeDip);
        _ball.Show();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(_ball).Handle;

        // 平台服务
        var capture = new ScreenCaptureService();
        var input = new InputService();
        _uia = new UiAutomationService(hwnd, _log);
        var shellTargets = new LocalShellTargetResolver(_uia, new ShellWindowPathProvider(_log), _log);
        _identifier = new TargetIdentifier(_uia, shellTargets, hwnd, _log);
        var ffmpeg = ToolFactory.CreateFFmpeg(new ToolServices { Log = _log, Settings = _settings });
        // 桌面收拾服务要在录制器之前建：它负责「录屏期间藏掉桌面图标/任务栏、停止后放回」，
        // 而崩溃自愈必须在任何一次录制之前跑一遍——上次崩在录制中途的话，用户的任务栏现在还缺着。
        _chrome = new RecordingChromeService(_log);
        _chrome.HealFromPreviousRun();
        _recorder = new FFmpegRecorder(ffmpeg, () => capture.GetVirtualScreenRect(), _log, _settings, _chrome);

        _services = new ToolServices
        {
            Log = _log,
            Settings = _settings,
            Capture = capture,
            UiAutomation = _uia,
            UiQuery = _uia,
            Input = input,
            Explorer = new ProcessExplorerLauncher(),
            Recorder = _recorder,
            Agent = _agent,
            WindowManager = new WindowManager(_log),
            AppResolver = new ApplicationResolver(_log),
            SearchBackends = new ISearchBackend[]
            {
                new EverythingSearchBackend(_settings, _log),
                new ManagedSearchBackend(_log),
            },
            RunPdfFastTool = (feature, files, password, progress, ct) =>
                Dispatcher.InvokeAsync(() => PdfFastEngine.RunAsync(feature, files, password, progress, ct, _log)).Task.Unwrap(),
            // 录屏停止后，缩放版/成片在后台生成完成时的追加提示。回调来自工作线程，
            // ShowSuccess 内部已用 Dispatcher.Invoke 切回 UI 线程，这里只做一步 List 转换。
            NotifyBackgroundDone = (text, files) =>
                _controller.ShowSuccess(text, files.ToList()),
        };

        _registry = ToolFactory.CreateDefault(_services);
        var capabilities = FileCapabilityCatalog.CreateDefault(ToolFactory.CreateEngineProbe(_services, ffmpeg));
        var fileMenus = new FileMenuModelBuilder(new FileInspector(), capabilities);
        _router = new TaskRouter(_registry);
        _controller = new BallController(_ball, _registry, fileMenus, _log)
        {
            Executor = null!,
            Recorder = _recorder,
        };
        _executor = new TaskExecutor(_registry, _router, _controller, _history, _usage, _agent, _settings, _log, capabilities);
        _controller.Executor = _executor;
        _picker = new TargetPickerController(_ball, _identifier, _executor, _controller, _log);
        _voice = new VoiceController(_ball, _services.Input!, _executor, _settings, _log);
        _voice.SetUi(_controller);
        _controller.AppVoice = _voice;
        _picker.SetDependencies(_services.Capture!, _agent);
        _agent.SetCatalog(_registry.DescribeForLlm());
        _identifier.BrowserHook = (x, y, hwnd) => _picker.QueryBrowserElement(x, y, hwnd);
        _identifier.BrowserProcessName = "chrome"; // Playwright Chromium（用户自己的 Chrome 命中时由 element_at_point 的窗口范围判定兜底）
        GlobalSnapToEdge = _settings.SnapToEdge;
        GlobalVoiceHoldMs = _settings.VoiceHoldMs;
        GlobalBallSize = _settings.BallSizeDip;
        ApplyBallSize = s => _ball.SetBallSize(s);

        _ball.Init(_controller, _picker, OnOpenSettings, OnOpenHistory, OnExit, OnOpenRecordPlan, PersistBallSize, OnOpenChat);
        _ball.RestorePosition();
        RegisterChatHotkey(hwnd);

        StartAgentIfNeeded();
        _log.Info("初始化完成，悬浮球已显示");

        // GUI 验收后门：QIANG_DEBUG=1 + QIANG_DEMO_MENU=<存在的文件路径> → 启动后直接弹出该文件的拖入菜单。
        // 拖放没法自动化，而这条路径与真实拖放走的是同一个 ShowFileMenu，所以菜单渲染从此可复现检查。
        var demoMenu = Environment.GetEnvironmentVariable("QIANG_DEMO_MENU");
        if (debug && File.Exists(demoMenu))
            Dispatcher.BeginInvoke(() => _controller.ShowFileMenu([demoMenu]),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // GUI 验收后门：QIANG_DEBUG=1 + QIANG_DEMO_TEXT=<一句话> → 启动后原样跑语音那条路
        // （RunTextCommandAsync(text)，一个目标都不带）。语音/指令面板要按住小球、要抢前台、要动鼠标，
        // 而这一分支只吃「说话文字 + 最近登记的文件」，所以留个不碰桌面的入口；
        // 和 QIANG_DEMO_MENU 同时设就是用户真实的用法：把文件拖给小秘（菜单还开着），再说一句话。
        var demoText = Environment.GetEnvironmentVariable("QIANG_DEMO_TEXT");
        if (debug && !string.IsNullOrWhiteSpace(demoText))
            Dispatcher.BeginInvoke(() => _ = RunDemoTextAsync(demoText, File.Exists(demoMenu)),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // GUI 验收后门：QIANG_DEBUG=1 + QIANG_DEMO_STATE=<状态名> → 启动后把小球打到那个状态。
        // 动效只能靠截图逐帧量，而真跑一个任务要等好几秒且随时会失败，所以给状态机留这个口子；
        // 它走的是 TaskExecutor 同一句 SetStatus，动画/裁剪/内嵌资源都是原样。
        var demoState = Environment.GetEnvironmentVariable("QIANG_DEMO_STATE");
        if (debug && Enum.TryParse<BallState>(demoState, true, out var st))
        {
            if (st == BallState.Recording)
            {
                // 红点本身由 BallController 的录制轮询控制显示，后门只打状态的话它是 Collapsed 的，
                // 探针量到的"没动"是探针的假阴性而不是产品的。这里连显示一起打，验的才是用户看到的那一幕。
                Dispatcher.BeginInvoke(() =>
                {
                    _ball.SetRecording(true);
                    _ball.SetStatus(st);
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            else if (st is BallState.Success or BallState.Failed)
            {
                // 这两种是一次性动作，1.5 秒就归位；截图程序启动慢，单次打根本撞不上。
                // 星环那两个态不能循环——SetStatus 每次都会重启动画，亮珠会被打回轨道起点。
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
                timer.Tick += (_, _) => _ball.SetStatus(st);
                timer.Start();
            }
            else
                Dispatcher.BeginInvoke(() => _ball.SetStatus(st),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>QIANG_DEMO_TEXT 后门的执行体：等拖入菜单登记完最近文件，再按语音那条路原样跑一句话。</summary>
    private async Task RunDemoTextAsync(string text, bool waitForDemoMenu)
    {
        await Task.Delay(waitForDemoMenu ? 2500 : 1200);
        _log.Info($"验收后门：按语音路径执行「{text}」");
        await _executor.RunTextCommandAsync(text);
    }

    private void StartAgentIfNeeded()
    {
        Task.Run(() =>
        {
            if (!_agent.EnsureAlive())
                _log.Warn("Agent 服务未运行且自动拉起失败（浏览器/OCR/PDF转Word 不可用；悬浮球其余功能正常）");
        });
    }

    /// <summary>右键菜单/滚轮改尺寸后落盘到设置，并同步给设置页的全局值。</summary>
    private void PersistBallSize(int dip)
    {
        try
        {
            _settings.BallSizeDip = dip;
            GlobalBallSize = dip;
            _settingsStore.Save(_settings);
            if (_settingsWin is { IsLoaded: true }) _settingsWin.SyncBallSize(dip);
        }
        catch (Exception ex) { _log.Warn($"保存悬浮球尺寸失败: {ex.Message}"); }
    }

    private SettingsWindow? _settingsWin;
    private void OnOpenSettings()
    {
        if (_settingsWin is { IsLoaded: true }) { ShowInForeground(_settingsWin); return; }
        _settingsWin = new SettingsWindow(_settings, _settingsStore, _secrets, _agent, _log, _history);
        ShowInForeground(_settingsWin);
    }

    // ---------------- 和小秘聊天（聊天窗 + 全局热键） ----------------

    private ChatWindow? _chatWin;
    private void OnOpenChat()
    {
        // 复用实例：聊天窗开着时热键/菜单再按一次只是把它带到前台，不开第二个
        if (_chatWin is { IsLoaded: true }) { ShowInForeground(_chatWin); return; }
        _chatWin = new ChatWindow(_services, st => SetBallStatusSafe(st));
        ShowInForeground(_chatWin);
    }

    private void SetBallStatusSafe(BallState st) => _ball.Dispatcher.BeginInvoke(() => _ball.SetStatus(st));

    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_CHAT = 0xA11C; // 随意取的不碰撞 ID

    /// <summary>
    /// 全局热键 Alt+Q 唤起聊天窗：双手在键盘上时不必去找鼠标点小球。
    /// 挂在悬浮球的 HWND 上（它是常驻窗，生命周期覆盖全程），退出时注销。
    /// Alt+Space 是窗口系统菜单的保留键，不抢它。
    /// </summary>
    private void RegisterChatHotkey(IntPtr hwnd)
    {
        const uint MOD_ALT = 0x0001;
        const uint VK_Q = 0x51;
        if (!RegisterHotKey(hwnd, HOTKEY_CHAT, MOD_ALT, VK_Q))
        {
            _log.Warn("Alt+Q 全局热键注册失败（可能被其他程序占用），仍可从右键菜单进入聊天。");
            return;
        }
        var src = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
        src?.AddHook(WndProcHook);
        _log.Info("全局热键已注册：Alt+Q 打开聊天窗");
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_CHAT)
        {
            Dispatcher.BeginInvoke(OnOpenChat);
            handled = true;
        }
        return IntPtr.Zero;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private RecordPlanWindow? _planWin;

    /// <summary>
    /// 右键小球「开始录屏」不再直接开录：先问一句录全屏、录哪个窗口、还是自己框一块，
    /// 顺带在这同一屏里勾选收麦克风和隐藏桌面图标/任务栏（这几样都得在按下开始之前定）。
    /// 这扇窗自己就是"会被录进去的东西"，所以它按下去之后立刻关掉，再由拾取层接手。
    /// </summary>
    private void OnOpenRecordPlan()
    {
        if (_recorder.IsRecording)
        {
            _controller.ShowInfo("已经在录了，先右键小球选「停止录屏」。");
            return;
        }
        if (_planWin is { IsLoaded: true }) { BringToFront(_planWin); return; }
        _planWin = new RecordPlanWindow(
            () => _services.Capture!.GetVirtualScreenRect(),
            opt => _executor.RunToolDirectAsync("win.start_recording", new(), opt.ToParameters(), userText: "开始录屏"),
            _settings.RecordingFrameStyle);
        BringToFront(_planWin);
    }

    /// <summary>
    /// 和 <see cref="ShowInForeground"/> 的区别：这扇窗自己声明了常驻 Topmost（跟 FileActionWindow 一样），
    /// 所以只抢前台、不去动它的 Topmost——否则延一拍那次"交还"会把它的置顶摘掉。
    /// </summary>
    private void BringToFront(Window win)
    {
        win.Show();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
        if (hwnd != IntPtr.Zero) _services.WindowManager?.Activate((long)hwnd);
        win.Activate();
    }

    private HistoryWindow? _historyWin;

    private void OnOpenHistory()
    {
        // 复用实例时必须重读：不然刚录完那一条根本不在窗口里（真实踩坑：截图上最新一条停在十分钟前）
        if (_historyWin is { IsLoaded: true }) { _historyWin.Reload(); ShowInForeground(_historyWin); return; }
        _historyWin = new HistoryWindow(_history, _executor);
        ShowInForeground(_historyWin);
    }

    /// <summary>
    /// 右键小球时前台是用户正在用的那个应用（小球是 WS_EX_NOACTIVATE，点它不抢前台），
    /// 而 Show()/Activate() 都会被系统前台锁拒绝：窗口确实开了，却留在别人后面——
    /// 真实踩坑：第一次点「设置」什么都看不见，得点第二次。所以一律走抢前台那条路。
    /// （与 FileActionWindow、语音采集窗同一方案。）
    /// </summary>
    private void ShowInForeground(Window win)
    {
        win.Show();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
        var wm = _services.WindowManager;
        if (hwnd == IntPtr.Zero || wm is null) { win.Activate(); return; }
        var got = wm.Activate((long)hwnd);
        if (!got) _log.Warn($"未抢到前台，改挂 Topmost 顶出: {win.GetType().Name}");
        // 不论第一下成没成，都挂一下 Topmost，并在这一拍过完（菜单收干净、新建窗跑完首轮排版）
        // 之后再确认一次。理由：新建窗口时 Show() 只保证 HWND 建好，第一次"成功"的激活随后仍可能
        // 被正在关闭的 ContextMenu 顶掉——而第二次点之所以好用，是因为窗口已经在那、不用再建。
        // Topmost 不需要前台权限也能让用户立刻看见这扇窗；已经在前台时 Activate 头一句就返回，重试不花钱。
        win.Topmost = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!wm.Activate((long)hwnd) && !got) _log.Warn($"延一拍后仍没抢到前台: {win.GetType().Name}");
            win.Topmost = false;   // 只借这一用来"顶出来让用户看见"，不长期压在桌面上
        }), System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void OnExit()
    {
        try { if (_recorder.IsRecording) _recorder.Stop(); } catch { }
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(_ball).Handle;
            if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, HOTKEY_CHAT);
        }
        catch { }
        CloseAiBrowser();
        _log.Info("强哥小秘退出");
        _uia.Dispose();
        Shutdown();
    }

    /// <summary>
    /// 退出前让 agent 干净关掉 AI 浏览器。agent 是脱离本进程起的（App 退了它还在跑），
    /// 浏览器也就跟着留在用户桌面上，而 Chromium 只在正常 close 时才把 cookie 写进 profile——
    /// 不主动关一次，用户下次打开抖音又要扫码。
    /// 没开过浏览器时它立刻回 closed:false，不白等；真在收尾也只花 0.2 秒，5 秒封顶，不让退出卡住。
    /// </summary>
    private void CloseAiBrowser()
    {
        if (!_agent.HasCapability("browser")) return;
        var resp = _agent.Post("browser/shutdown", new Dictionary<string, object?>(), 5);
        if (resp?["closed"] is true) _log.Info("退出前已关闭 AI 浏览器（登录状态已写入 profile）");
    }
}
