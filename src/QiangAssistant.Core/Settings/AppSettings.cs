using System.Text.Json;

namespace QiangAssistant.Core;

/// <summary>应用设置。API Key 不存这里（DPAPI 单独加密）。</summary>
public sealed class AppSettings
{
    // ---- 通用 ----
    public bool SnapToEdge { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    /// <summary>悬浮球边长（DIP）。80 = 原始设计尺寸；56/80/108/140 为右键菜单四档。</summary>
    public int BallSizeDip { get; set; } = 80;

    // ---- AI 模型 ----
    public string LlmBaseUrl { get; set; } = "https://open.bigmodel.cn/api/paas/v4";
    public string LlmModel { get; set; } = "glm-4-flash";
    /// <summary>视觉模型（「问屏幕」用）；走同一个 Base URL 和 Key。
    /// 由设置里的厂商预设带出（见 LlmVendor），留空 = 这家没有视觉模型，「问屏幕」会直接说明而不是拿文本模型硬凑。</summary>
    public string VisionModel { get; set; } = "glm-4v-flash";
    public bool UseLlmRouter { get; set; } = true;

    // ---- 语音 ----
    /// <summary>windows = Windows 自带语音输入(Win+H)；external_ime = 外部输入法（如微信输入法）；whisper = 本地 Whisper（未实现）</summary>
    public string VoiceMode { get; set; } = "external_ime";
    /// <summary>外部输入法的语音输入快捷键。微信输入法默认「按住 Ctrl+Win 说话」。不硬编码。</summary>
    public string VoiceHotkey { get; set; } = "ctrl+win";
    /// <summary>press_hold = 按住快捷键说话（微信输入法方式）；toggle = 按一下开始</summary>
    public string VoiceTriggerMode { get; set; } = "press_hold";
    public int VoiceHoldMs { get; set; } = 350;

    // ---- 录屏 ----
    /// <summary>录屏结束后另存一份「点击/打字处放大」的版本。</summary>
    public bool RecordingZoom { get; set; } = true;
    /// <summary>采集与成片的帧率。30 留给跑不动 60fps 采集的机器（丢帧会直接把画面抽成 28fps 左右）。</summary>
    public int RecordingFps { get; set; } = 60;
    /// <summary>
    /// 放大倍率上限。市场区间：1080p 源 1.5~2.0 倍，2K 源 2 倍，4K 源 3 倍——
    /// 倍率超过「源像素够得着的范围」就开始糊，所以这里还会按录制分辨率再封一次顶（见 ZoomOptions）。
    /// </summary>
    public double RecordingZoomLevel { get; set; } = 1.5;
    /// <summary>镜头比动作早多少秒开始移动。等于推进时长时，正好在动作那一刻到位。</summary>
    public double RecordingLeadSec { get; set; } = 0.75;
    /// <summary>运镜风格：2d = 纯平面推近平移；3d = 放大时带一点透视倾斜。</summary>
    public string RecordingZoomStyle { get; set; } = "2d";
    /// <summary>动态模糊（按时域超采样实现）。关掉出片快一倍，但推近那零点几秒会有频闪感。</summary>
    public bool RecordingMotionBlur { get; set; } = true;
    /// <summary>
    /// 3D 档的倾角强度，单位「画面高度的百分之几」，也就是镜头推到目标点上停住时的收边量
    /// （顶边和左右边各自向内收这个量，推近/平移/退回时按放大程度和水平瞄准连续缓入缓出，全景严格不倾）。
    /// 早先固定 1.7%（1080p 下 18px）用户反馈"跟 2D 没区别"；改成窗内恒定、窗外平坦后头尾各硬跳一次，
    /// 判为"像在抽搐"；再改成只落停留窗、峰值再对折，判为"呆"。对 FocuSee 参考片逐帧解单应量到的
    /// 是持续形变：停在目标点上时顶/底边长比 0.831、左/右边长比 0.79~1.34，本值 8% 正好落在那个点上。
    /// 只在 RecordingZoomStyle == "3d" 时参与计算。
    /// </summary>
    public double RecordingTiltPercent { get; set; } = 8;
    /// <summary>录屏落盘目录（空 = 默认的「视频\QiangAssistant」）。只影响录屏，文件转换仍落在源文件旁边的 _小秘 目录。</summary>
    public string RecordingOutputDir { get; set; } = "";
    /// <summary>
    /// 「窗口录制」成片（<c>_成片.mp4</c>）的背景样式：blur = 桌面壁纸铺满再高斯模糊（FocuSee 那种），
    /// dark = 深灰纯色，gradient = 深蓝到黑的渐变，none = 不包边框（不出这一份）。
    /// 只有选了「窗口」取景才用得上；全屏和自定义区域录的就是整屏，包边框没有意义。
    /// </summary>
    public string RecordingFrameStyle { get; set; } = "blur";
    /// <summary>
    /// 4K 导出：只把录完之后那两遍离线加工（<c>_缩放.mp4</c> / <c>_成片.mp4</c>）的画布整个放大一倍，
    /// 出 3840×2160；母带照旧按屏幕真实分辨率采集，一个字都不改。
    /// **为什么这样能更清楚**：量过糊在哪一层——推到最深处时亮度通道 53.0dB、色度只有 46.5/47.2dB，
    /// 而母带从 crf12 加到 crf8 色度只动 0.04dB，也就是色度密度买不到（见 HANDOFF 3.50）。
    /// 屏幕上的小字靠 ClearType 的子像素着色活着，那些细节正好在色度里。画布翻倍<b>不会新增细节</b>：
    /// 拿同一条真母带、同一个镜头做同源 A/B，两档各自"无损渲染到显示尺寸"的色度天花板是一样的
    /// （0.033/0.026 对 0.032/0.025，见 HANDOFF 3.54）——母带本来就是 4:2:0，摊开不等于凭空多出来。
    /// 它真正赚的是<b>编码那一刀少切一点</b>：同样的构图在 4K 容器里色度量化损伤更小，
    /// 缩回 1080 看，色度保留率从 73%/65% 抬到 78%/80%。
    /// <b>色度这条路到 4K 就量到顶了</b>：4K 成片的 4:2:0 色度平面正好等于显示尺寸，再往上游加密度
    /// 都会被折回 1080 那一步平均掉——母带改 4:4:4 试过，走装机版原样那条链只涨色度 5%/7%、亮度不动，
    /// 代价却是母带变 High 4:4:4 Predictive（硬件解码不认）+ 体积一成半，已收回（HANDOFF 3.55）。
    /// <b>但亮度这一维 4K 本身不赚</b>——播放时缩回 1080 会把它平均掉一档，所以锐化核必须跟着画布一起翻
    /// （<c>ZoomOptions.SharpenRenderScale</c>，HANDOFF 3.53 量过：
    /// 不翻的话 4K 档比 1080 档还软 10%）。
    /// 代价：出片更慢、文件大好几倍；播放端无风险（还是 High/yuv420p）。
    /// </summary>
    public bool RecordingExport4K { get; set; } = false;

    // ---- 工具路径（空 = 自动检测） ----
    public string FFmpegPath { get; set; } = "";
    public string SevenZipPath { get; set; } = "";
    public string LibreOfficePath { get; set; } = "";
    public string GhostscriptPath { get; set; } = "";
    /// <summary>voidtools Everything 命令行 es.exe 路径（空=自动检测；不可用时回退托管搜索）。</summary>
    public string EverythingPath { get; set; } = "";
    /// <summary>允许搜索的根目录。空 = 仅默认根（用户目录）；配置后只允许列表内的根。</summary>
    public List<string> AllowedSearchRoots { get; set; } = [];

    // ---- OpenCLI（可选外部浏览器后端，默认关闭） ----
    public bool OpenCliEnabled { get; set; } = false;
    public string OpenCliExecutablePath { get; set; } = "";
    public string OpenCliProfile { get; set; } = "";
    public int OpenCliTimeoutSeconds { get; set; } = 30;
    /// <summary>域名白名单（如 example.com）。空 = 仅允许第一方站点探测，不放行任何第三方域。</summary>
    public List<string> AllowedDomains { get; set; } = [];
    /// <summary>OpenCLI 允许操作的应用白名单。</summary>
    public List<string> AllowedApplications { get; set; } = [];

    // ---- 隐私与安全 ----
    /// <summary>截图是否允许上传模型（视觉 Agent 用）。OCR 始终本地。</summary>
    public bool AllowUploadScreenshots { get; set; } = true;
    public int HistoryKeepDays { get; set; } = 30;
    public int AgentPort { get; set; } = 17777;

    public AppSettings Copy() => QiangAssistant.Core.Json.Deserialize<AppSettings>(QiangAssistant.Core.Json.Serialize(this)) ?? new AppSettings();
}

public sealed class SettingsStore
{
    private readonly string _file;

    public SettingsStore(string? file = null)
    {
        _file = file ?? Paths.SettingsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_file))
                return QiangAssistant.Core.Json.Deserialize<AppSettings>(File.ReadAllText(_file)) ?? new AppSettings();
        }
        catch { /* 损坏的设置文件回退默认值 */ }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        File.WriteAllText(_file, QiangAssistant.Core.Json.Serialize(settings));
    }
}

/// <summary>快捷功能使用频率（命令面板「最近使用」排序）。</summary>
public sealed class UsageStore
{
    private readonly string _file;
    private Dictionary<string, long> _counts = new();

    public UsageStore(string? file = null)
    {
        _file = file ?? Paths.UsageFile;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        try
        {
            if (File.Exists(_file))
                _counts = QiangAssistant.Core.Json.Deserialize<Dictionary<string, long>>(File.ReadAllText(_file)) ?? new();
        }
        catch { _counts = new(); }
    }

    public void Record(string key)
    {
        _counts[key] = _counts.GetValueOrDefault(key) + 1;
        try { File.WriteAllText(_file, QiangAssistant.Core.Json.Serialize(_counts)); } catch { }
    }

    public long Count(string key) => _counts.GetValueOrDefault(key);
}
