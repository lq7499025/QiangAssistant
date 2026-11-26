namespace QiangAssistant.Core;

/// <summary>录屏取景方式。对齐 FocuSee 的三张卡：全屏 / 某个窗口 / 自己框一块。</summary>
public enum RecordMode
{
    Fullscreen,
    Window,
    Region,
}

/// <summary>
/// 一次录屏的全部选择。由「开始录屏」向导产出，经工具参数（纯基元类型，见 <see cref="ToParameters"/>）
/// 传给 <c>win.start_recording</c>，再由录制器在停止后用来决定要不要出带边框的成片。
/// </summary>
public sealed record RecordOptions
{
    public RecordMode Mode { get; init; } = RecordMode.Fullscreen;

    /// <summary>
    /// 采集区域，物理像素、虚拟屏坐标（多屏时 X/Y 可为负）。全屏模式就是整块虚拟屏。
    /// 宽高一律收敛到偶数：真机踩坑，DWM 给的窗口矩形可以是 1322x801，而 x264 的 yuv420p
    /// 要求两边都能被 2 整除，奇数高度会让 ffmpeg 在写出第一帧之前就退出（"录屏没能开始"）。
    /// </summary>
    public RectI Rect
    {
        get => _rect;
        init => _rect = new RectI(value.X, value.Y, value.Width & ~1, value.Height & ~1);
    }

    private RectI _rect;

    /// <summary>收不收麦克风。默认不收——录屏最怕把环境噪音一起录进去。</summary>
    public bool Microphone { get; init; }

    /// <summary>dshow 设备名；null = 自动取第一个音频输入设备。</summary>
    public string? MicDevice { get; init; }

    /// <summary>录制期间临时隐藏桌面图标，停止后恢复。</summary>
    public bool HideDesktopIcons { get; init; }

    /// <summary>录制期间临时隐藏任务栏，停止后恢复。</summary>
    public bool HideTaskbar { get; init; }

    /// <summary>只有窗口模式才出带背景边框的成片：另两种模式录的就是整屏，包边框没有意义。</summary>
    public bool WantsFramedOutput => Mode == RecordMode.Window;

    public static RecordOptions ForScreen(RectI screen) => new() { Mode = RecordMode.Fullscreen, Rect = screen };

    public string ModeKey => Mode switch
    {
        RecordMode.Window => "window",
        RecordMode.Region => "region",
        _ => "fullscreen",
    };

    /// <summary>向导 → 工具之间只走基元类型：参数表可能被序列化，塞结构体进去会翻车。</summary>
    public Dictionary<string, object?> ToParameters() => new()
    {
        ["rec_mode"] = ModeKey,
        ["rec_x"] = Rect.X,
        ["rec_y"] = Rect.Y,
        ["rec_w"] = Rect.Width,
        ["rec_h"] = Rect.Height,
        ["rec_mic"] = Microphone,
        ["rec_mic_device"] = MicDevice ?? "",
        ["rec_hide_icons"] = HideDesktopIcons,
        ["rec_hide_taskbar"] = HideTaskbar,
    };

    public static RecordOptions FromParameters(Dictionary<string, object?> p, RectI fallbackScreen)
    {
        var mode = Str(p, "rec_mode") switch
        {
            "window" => RecordMode.Window,
            "region" => RecordMode.Region,
            _ => RecordMode.Fullscreen,
        };
        var rect = FromParts(p);
        var device = Str(p, "rec_mic_device");
        return new RecordOptions
        {
            Mode = mode,
            Rect = rect.IsEmpty ? fallbackScreen : rect,
            Microphone = Bl(p, "rec_mic"),
            MicDevice = string.IsNullOrWhiteSpace(device) ? null : device,
            HideDesktopIcons = Bl(p, "rec_hide_icons"),
            HideTaskbar = Bl(p, "rec_hide_taskbar"),
        };
    }

    private static RectI FromParts(Dictionary<string, object?> p)
    {
        var x = In(p, "rec_x");
        var y = In(p, "rec_y");
        var w = In(p, "rec_w");
        var h = In(p, "rec_h");
        return w > 1 && h > 1 ? new RectI(x, y, w, h) : default;
    }

    private static string Str(Dictionary<string, object?> p, string key) =>
        p.TryGetValue(key, out var v) ? v?.ToString() ?? "" : "";

    private static int In(Dictionary<string, object?> p, string key) =>
        p.TryGetValue(key, out var v) && int.TryParse(v?.ToString(), out var i) ? i : 0;

    /// <summary>布尔只认 "true"/"1"：参数表可能被序列化成字符串，不能只判强类型。</summary>
    private static bool Bl(Dictionary<string, object?> p, string key) =>
        p.TryGetValue(key, out var v) && (v is bool b ? b : string.Equals(v?.ToString(), "true", StringComparison.OrdinalIgnoreCase) || v?.ToString() == "1");
}

/// <summary>
/// 录制期间对桌面本身动的手（隐藏桌面图标 / 任务栏）。实现放在 Windows 层，
/// 由录制器在 ffmpeg 起来之前调 <see cref="Apply"/>、进程退出之后调 <see cref="Restore"/>，
/// 顺序很关键：早于第一帧、晚于最后一帧，否则隐藏动作本身会被录进画面。
/// </summary>
public interface IRecordingChrome
{
    void Apply(bool hideDesktopIcons, bool hideTaskbar);
    void Restore();

    /// <summary>上一次进程退出时没来得及恢复的东西，启动时补一次。</summary>
    void HealFromPreviousRun();
}
