using System.Text.Json;

namespace QiangAssistant.Core;

/// <summary>屏幕截图能力（由 QiangAssistant.Windows 实现）。</summary>
public interface IScreenCapture
{
    /// <summary>截取物理像素区域，返回 PNG 字节。</summary>
    byte[] CaptureRegionPng(RectI physicalRect);
    /// <summary>截取整个窗口（含标题栏），返回 PNG 字节。</summary>
    byte[] CaptureWindowPng(long hwnd);
    /// <summary>
    /// 截取窗口的子区域（坐标相对窗口客户区原点）。基于 PrintWindow 抓窗口自身内容，
    /// **不受遮挡/前台状态影响**（微信后台搜索读候选必须用它——CopyFromScreen 会截到盖在上面的别的窗口）。
    /// 窗口无效/最小化返回空区域截图的调用方应自行跳过。
    /// </summary>
    byte[] CaptureWindowSubPng(long hwnd, RectI windowRelativeRect);
    RectI GetWindowRect(long hwnd);
    RectI GetVirtualScreenRect();
}

/// <summary>Windows UI Automation 能力（由 QiangAssistant.Windows 实现，FlaUI UIA3）。</summary>
public interface IUiAutomation
{
    /// <summary>Level 2：根据物理屏幕坐标取 UI 控件信息。找不到有效控件返回 null。</summary>
    TargetContext? ElementFromPoint(int x, int y);
    /// <summary>优先 InvokePattern，否则中心点鼠标点击。</summary>
    bool ClickElement(TargetContext target);
    /// <summary>优先 ValuePattern，否则聚焦 + 键盘输入。返回是否成功。</summary>
    bool InputText(TargetContext target, string text);
    string? GetElementText(TargetContext target);
    /// <summary>激活窗口到前台。</summary>
    bool FocusWindow(long hwnd);
    /// <summary>获取窗口所属进程名。</summary>
    string? GetWindowProcessName(long hwnd);
}

/// <summary>UIA 控件查询条件。所有条件为 AND；不设的条件不参与匹配。</summary>
public sealed class UiElementQuery
{
    public string? Name { get; init; }
    public string? NameContains { get; init; }
    /// <summary>FlaUI ControlType 名称，如 Button/Edit/ListItem/Document。</summary>
    public string? ControlType { get; init; }
    public string? AutomationId { get; init; }
    public string? ClassName { get; init; }
    public string? ValueContains { get; init; }
    public bool RequireVisible { get; init; } = true;
    public bool RequireEnabled { get; init; }
    public int MaxResults { get; init; } = 10;
}

/// <summary>UIA 控件快照（结构化、可序列化、可比较）。</summary>
public sealed record UiElementInfo(
    string Name,
    string ControlType,
    string AutomationId,
    string ClassName,
    bool IsVisible,
    bool IsEnabled,
    RectI Bounds,
    string? Value,
    string ParentPath);

/// <summary>
/// 通用 UIA 查询能力（独立于 IUiAutomation，避免破坏既有实现）：
/// 按条件查找、子树检查、等待、验证。由 QiangAssistant.Windows 的 UiAutomationService 实现。
/// </summary>
public interface IUiQueryAutomation
{
    /// <summary>在窗口子树内按条件查找控件（深度与数量有上限）。窗口不存在返回空列表。</summary>
    IReadOnlyList<UiElementInfo> FindElements(long hwnd, UiElementQuery query);
    /// <summary>导出窗口控件树（有界）。</summary>
    IReadOnlyList<UiElementInfo> Inspect(long hwnd, int maxNodes = 120);
    /// <summary>点击控件：Invoke/Toggle/SelectionItem 优先，回退中心点鼠标。</summary>
    bool ClickUiElement(long hwnd, UiElementInfo element);
    /// <summary>向控件写入文本：ValuePattern 优先，回退聚焦+键入。</summary>
    bool TypeInto(long hwnd, UiElementInfo element, string text);
    /// <summary>选择控件条目（组合框/列表项）。</summary>
    bool SelectUiItem(long hwnd, UiElementInfo element, string? itemText);
    /// <summary>读取控件值（ValuePattern 或 Name）。</summary>
    string? GetUiValue(long hwnd, UiElementInfo element);
}

/// <summary>窗口管理：枚举/激活/状态/优雅关闭。</summary>
public interface IWindowManager
{
    /// <summary>枚举顶层窗口；传进程名则过滤。includeHidden=true 时包含缩进托盘的隐藏主窗口。</summary>
    IReadOnlyList<AppInstance> ListWindows(string? processNameFilter = null, bool includeHidden = false);
    /// <summary>
    /// 枚举某进程的**全部**可见顶层窗口（不要求标题栏样式——微信 4.x 的搜索弹窗
    /// 是无标题栏的 Qt 工具窗，会被 ListWindows 漏掉）。
    /// </summary>
    IReadOnlyList<AppInstance> ListProcessWindows(string processName);
    AppInstance? GetWindow(long hwnd);
    /// <summary>窗口边界（物理像素，DWM 扩展框）；窗口不存在/最小化离屏时返回空或离屏值。</summary>
    RectI GetBounds(long hwnd);
    /// <summary>把窗口带到前台（AttachThreadInput 方案，绕过前台锁）。</summary>
    bool Activate(long hwnd);
    /// <summary>优雅关闭（WM_CLOSE）。返回是否已投递。</summary>
    bool Close(long hwnd);
    /// <summary>normal / minimized / maximized / hidden / closed。</summary>
    string GetState(long hwnd);
}

/// <summary>应用解析：目录 → 已安装/运行实例/启动。</summary>
public interface IApplicationResolver
{
    ApplicationDescriptor? FindDescriptor(string nameOrAliasOrId);
    IReadOnlyList<ApplicationDescriptor> ListDescriptors();
    /// <summary>综合进程名/窗口标题/类名找运行中的窗口。不唯一时返回全部候选。</summary>
    AppMatchResult FindRunning(ApplicationDescriptor descriptor);
    bool IsInstalled(ApplicationDescriptor descriptor);
    /// <summary>启动应用（已知路径/开始菜单）。不抛异常，失败返回 false。</summary>
    bool Launch(ApplicationDescriptor descriptor);
}

/// <summary>鼠标键盘模拟（SendInput）。</summary>
public interface IInputService
{
    void MoveTo(int x, int y);
    void Click(int x, int y, bool right = false, bool doubleClick = false);
    void Drag(int x1, int y1, int x2, int y2, int stepDelayMs = 8);
    void TypeText(string text);
    void SendHotkey(string combo);
    /// <summary>按下组合键并保持（不松开），配合 ReleaseHotkey 用于「按住说话」类输入法。</summary>
    void HoldHotkey(string combo);
    /// <summary>松开 HoldHotkey 按下的组合键。</summary>
    void ReleaseHotkey(string combo);
    void Scroll(int x, int y, int wheelDelta);
}

/// <summary>FFmpeg 录屏控制器。</summary>
public interface IRecorder
{
    bool IsRecording { get; }
    string? CurrentFile { get; }
    /// <summary>上一次 Stop() 攒下了可放大的动作，等着 BuildZoomAsync 消费。</summary>
    bool ZoomPending { get; }
    /// <summary>最近一次生成的动态缩放版（没有则为 null）。</summary>
    string? LastZoomFile { get; }
    /// <summary>当前（或最近一次）录制用的取景参数。停止后还要靠它决定出不出带边框的成片。</summary>
    RecordOptions Options { get; }
    string Start(RecordOptions options);
    string Stop();
    /// <summary>Stop() 之后调用：另存一份带动态缩放的 MP4，原片不改。返回新文件路径，无需/失败时 null。</summary>
    Task<string?> BuildZoomAsync(IProgress<ToolProgress>? progress, CancellationToken ct);
    /// <summary>窗口取景时另存一份「贴在背景上、带圆角边框阴影」的成片。其它取景方式直接返回 null。</summary>
    Task<string?> BuildFramedAsync(IProgress<ToolProgress>? progress, CancellationToken ct);
    /// <summary>
    /// Stop() 之后调用：把缩放版/成片版的整段重压放到后台，立即返回不阻塞用户拿母带。
    /// 完成时用 onDone（文本、产物列表）追加提示；没有需要生成的增强版时返回 false。
    /// </summary>
    bool BeginBackgroundFinalize(Action<string, IReadOnlyList<string>>? onDone);
}

/// <summary>通过 Windows 文件资源管理器打开目录或选中文件。</summary>
public interface IExplorerLauncher
{
    void OpenDirectory(string path);
    void SelectFile(string path);
}

public sealed record OcrItem(string Text, double Confidence, int[] Box);

/// <summary>Python Agent Service (127.0.0.1) 客户端抽象。</summary>
public interface IAgentApi
{
    bool IsAlive();
    /// <summary>探活；不可达时尝试拉起 Agent 服务并等待（浏览器等功能依赖）。</summary>
    bool EnsureAlive();
    bool LlmConfigured();
    /// <summary>用 LLM 解析自然语言意图；失败返回 null。</summary>
    ParsedIntent? LlmIntent(string text, TargetContext? target, List<string> files);
    /// <summary>区域截图 OCR（RapidOCR 本地模型，图片不离开本机，除非用户允许上传模型）。</summary>
    List<OcrItem>? OcrRegion(byte[] pngBytes);
    /// <summary>浏览器 / 文档 / 视觉等通用操作。返回服务端 JSON，失败返回 null。</summary>
    Dictionary<string, object?>? Post(string path, Dictionary<string, object?> payload, int timeoutSec = 120);
    /// <summary>带外部取消令牌的 Post：工具被取消/超时时能断开请求，避免服务端孤儿任务。</summary>
    Dictionary<string, object?>? Post(string path, Dictionary<string, object?> payload, int timeoutSec, CancellationToken ct);
}

/// <summary>日志接口。</summary>
public interface ILog
{
    void Debug(string msg);
    void Info(string msg);
    void Warn(string msg);
    void Error(string msg, Exception? ex = null);
}

/// <summary>
/// Tool 运行所需的全部外部能力。Core 不依赖具体 UI / Win32 / 网络实现，
/// 由 App（GUI 模式）或 Cli（命令行模式）在组合根注入。
/// </summary>
public sealed class ToolServices
{
    public required ILog Log { get; init; }
    public required AppSettings Settings { get; init; }
    public IScreenCapture? Capture { get; init; }
    public IUiAutomation? UiAutomation { get; init; }
    public IInputService? Input { get; init; }
    public IRecorder? Recorder { get; init; }
    public IExplorerLauncher? Explorer { get; init; }
    public IAgentApi? Agent { get; init; }
    /// <summary>窗口管理（枚举/激活/状态/关闭）。CLI 与 App 均可注入。</summary>
    public IWindowManager? WindowManager { get; init; }
    /// <summary>应用解析（目录/运行实例/安装探测/启动）。可空。</summary>
    public IApplicationResolver? AppResolver { get; init; }
    /// <summary>通用 UIA 查询。可空（无平台实现时相关工具诚实报错）。</summary>
    public IUiQueryAutomation? UiQuery { get; init; }
    /// <summary>文件搜索后端（Everything 优先、托管枚举回退）。可空。</summary>
    public IReadOnlyList<ISearchBackend>? SearchBackends { get; init; }
    /// <summary>
    /// 后台执行 PDF 极速工具。参数：功能键（watermark/compress/stretch/unlock）、源文件、可选打开密码、
    /// 进度回调、取消令牌；返回执行结果与成品路径。
    /// HTML 引擎在屏幕外的 WebView2 中本地执行，不经 Python agent，也不弹窗。
    /// </summary>
    public Func<string, IReadOnlyList<string>, string?, IProgress<ToolProgress>?, CancellationToken, Task<ToolResult>>? RunPdfFastTool { get; init; }
    /// <summary>
    /// 后台任务完成后的追加通知（如录屏停止后异步生成的缩放版/成片）。参数：提示文本、产物文件。
    /// 由 GUI 注入；CLI 可不注入。实现内部需自行切回 UI 线程。
    /// </summary>
    public Action<string, IReadOnlyList<string>>? NotifyBackgroundDone { get; init; }
}

public static class Json
{
    /// <summary>判断 Agent 返回的 JSON 布尔字段。值经反序列化是装箱 JsonElement，
    /// 直接 `is true` 永远为 false（真实冒烟抓到的 bug）——统一走这里。</summary>
    public static bool IsTrue(object? value) => value switch
    {
        bool b => b,
        JsonElement e when e.ValueKind == JsonValueKind.True => true,
        JsonElement e when e.ValueKind == JsonValueKind.False => false,
        string s => s.Equals("true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T obj) => JsonSerializer.Serialize(obj, Options);

    /// <summary>单行紧凑 JSON（JSONL / 机器读的文件用）。</summary>
    public static string SerializeCompact<T>(T obj) => JsonSerializer.Serialize(obj, Compact);

    public static T? Deserialize<T>(string json) =>
        string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}
