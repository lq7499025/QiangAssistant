using System.IO;
using System.Text;
using QiangAssistant.Core;
using QiangAssistant.Core.Diagnostics;
using QiangAssistant.Windows.Diagnostics;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Office;
using QiangAssistant.Tools.Pdf;
using QiangAssistant.Tools.Archive;

namespace QiangAssistant.App.Services;

/// <summary>
/// 「设置 → 诊断」：把机型、组件状态、最近 7 天的报错和失败任务写成一份 txt，
/// 用户直接把这个文件发回来就能定位问题。全程只在本机读写，不上传任何东西。
/// </summary>
public sealed class DiagnosticService
{
    private readonly AppSettings _settings;
    private readonly DpapiSecretStore _secrets;
    private readonly AgentClient _agent;
    private readonly TaskHistoryStore _history;
    private readonly ILog _log;

    public DiagnosticService(AppSettings settings, DpapiSecretStore secrets, AgentClient agent,
        TaskHistoryStore history, ILog log)
    {
        _settings = settings;
        _secrets = secrets;
        _agent = agent;
        _history = history;
        _log = log;
    }

    /// <summary>生成并落盘，返回文件路径。</summary>
    public string Generate()
    {
        var report = new DiagnosticReport
        {
            GeneratedAt = DateTime.Now,
            App = AppFacts(),
            Machine = MachineFacts.Collect(),
            Engines = EngineFacts(),
            Ai = AiFacts(),
            Directories = DirFacts(),
            LogLines = DiagnosticReport.CollectLogLines(),
            FailedTasks = FailedTasks(),
            // 日志里出现过的密钥由 FileLogger 注册表打码；文档自己还有一道兜底遮罩
            Redact = _log is FileLogger fl ? fl.Redact : s => s,
        };
        var file = Path.Combine(Paths.DiagnosticsDir, $"强哥小秘-诊断-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(file, report.Build(), new UTF8Encoding(false));
        _log.Info($"诊断文档已生成：{file}");
        return file;
    }

    private static List<(string, string)> AppFacts()
    {
        var version = typeof(DiagnosticService).Assembly.GetName().Version?.ToString() ?? "未知";
        return
        [
            ("应用版本", version),
            ("程序文件", Environment.ProcessPath ?? "未知"),
            // 源码根找得到 = 这是从仓库里跑起来的，不是用户装的那份
            ("运行方式", Paths.FindProjectRoot() is null ? "安装版" : "源码版"),
        ];
    }

    private List<(string, string)> EngineFacts()
    {
        var rows = new List<(string, string)>
        {
            ("FFmpeg（音视频）", Where(new FFmpegService(_settings, _log).Detect())),
            ("LibreOffice（办公文档转 PDF）", Where(new OfficeService(_settings, _log).DetectLibreOffice())),
            ("7-Zip（解压）", Where(new ArchiveService(_settings, _log).DetectSevenZip())),
            ("Ghostscript（压缩 PDF）", Where(new PdfService(_settings, _log).DetectGhostscript())),
        };
        var alive = _agent.IsAlive();
        rows.Add(("组件服务（agent）", alive ? "在跑" : "没起来（浏览器/OCR/PDF转Word 会不可用）"));
        if (alive)
            foreach (var cap in new[] { "browser", "ocr", "doc" })
                rows.Add(($"　└ {cap}", _agent.HasCapability(cap) ? "可用" : "不可用"));
        return rows;
    }

    private static string Where(string? path) => path switch
    {
        null => "缺失",
        _ => path.StartsWith(BundledTools.Root, StringComparison.OrdinalIgnoreCase)
            ? $"可用（随包自带）{path}"
            : $"可用（系统里的）{path}",
    };

    private List<(string, string)> AiFacts()
    {
        var vendor = LlmVendor.Match(_settings.LlmBaseUrl, _settings.LlmModel, _settings.VisionModel);
        return
        [
            ("厂商", vendor.Name),
            ("Base URL", _settings.LlmBaseUrl),
            ("模型", _settings.LlmModel),
            ("视觉模型", string.IsNullOrWhiteSpace(_settings.VisionModel) ? "未配置" : _settings.VisionModel),
            ("让 AI 理解指令", _settings.UseLlmRouter ? "开" : "关"),
            // 只报有没有，值一律不写出：这份文档是要发给别人的
            ("API Key", _secrets.GetSecret("llm_key") is { Length: > 0 } ? "已配置（值不写出）" : "未配置"),
        ];
    }

    private static List<(string, string)> DirFacts() =>
    [
        ("日志目录", Paths.LogsDir),
        ("设置文件", Paths.SettingsFile),
        ("历史文件", Paths.HistoryFile),
        ("自带组件目录", BundledTools.Root),
        ("录屏默认目录", Paths.RecordingsDir),
        ("文件输出根", Paths.DownloadsDir),
    ];

    private List<string> FailedTasks()
    {
        var rows = new List<string>();
        try
        {
            foreach (var r in _history.LoadRecent(300).Where(r => !r.Success).Take(20))
                rows.Add($"{r.Time:MM-dd HH:mm} {r.ToolName}｜「{Trim(r.UserCommand)}」→ {Trim(r.Result)}");
        }
        catch { /* 历史读不出来不影响其余部分 */ }
        return rows;
    }

    private static string Trim(string s) => s.Length <= 160 ? s : s[..160] + "…";
}
