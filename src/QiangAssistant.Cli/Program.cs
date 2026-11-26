using System.Diagnostics;
using System.Text.Json;
using QiangAssistant.Core;
using QiangAssistant.Tools.Archive;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Office;
using QiangAssistant.Tools.Pdf;
using QiangAssistant.Tools.Tools;
using QiangAssistant.Windows;
using QiangAssistant.Windows.AppManagement;
using QiangAssistant.Windows.Search;
using QiangAssistant.Windows;
using QiangAssistant.Windows.AppManagement;
using QiangAssistant.Windows.Search;

namespace QiangAssistant.Cli;

/// <summary>
/// 命令行入口：
///   tools list                         列出全部工具
///   run &lt;toolId&gt; [--target path] [--params json]   直接执行工具（验收脚本用）
///   make-fixtures --out dir            生成测试夹具
///   set-key &lt;apiKey&gt;                   用 DPAPI 保存 LLM API Key
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Paths.EnsureAll();
        var debug = Environment.GetEnvironmentVariable("QIANG_DEBUG") == "1";
        var log = new FileLogger(debug);
        var settings = new SettingsStore().Load();
        var capture = new ScreenCaptureService();
        var ffmpegSvc = ToolFactory.CreateFFmpeg(new ToolServices { Log = log, Settings = settings });
        var uia = new UiAutomationService(IntPtr.Zero, log);
        var agentClient = new AgentClient(settings, new DpapiSecretStore(), log);
        // 联系人模糊音匹配的拼音表（可选依赖：Agent 不在线/pypinyin 缺失时自动退化）
        PinyinHelper.TableProvider = () =>
        {
            var resp = agentClient.Post("pinyin/table", new(), 30);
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
        var services = new ToolServices
        {
            Log = log,
            Settings = settings,
            Capture = capture,
            Input = new InputService(),
            Recorder = new FFmpegRecorder(ffmpegSvc, () => capture.GetVirtualScreenRect(), log),
            Agent = agentClient,
            UiAutomation = uia,
            UiQuery = uia,
            WindowManager = new WindowManager(log),
            AppResolver = new ApplicationResolver(log),
            SearchBackends = new ISearchBackend[]
            {
                new EverythingSearchBackend(settings, log),
                new ManagedSearchBackend(log),
            },
        };

        if (args.Length == 0) { PrintHelp(); return 2; }

        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "tools":
                    return CmdTools(services);
                case "make-fixtures":
                {
                    var outDir = ArgValue(args, "--out") ?? Path.Combine(Paths.FindProjectRoot() ?? ".", "tests", "fixtures");
                    var ffmpeg = new FFmpegService(settings, log).Detect();
                    var files = FixtureBuilder.MakeAll(outDir, ffmpeg);
                    foreach (var f in files) Console.WriteLine("  " + f);
                    Console.WriteLine($"共 {files.Count} 个夹具");
                    return 0;
                }
                case "set-key":
                {
                    if (args.Length < 2) { Console.WriteLine("用法: set-key <apiKey>"); return 2; }
                    new DpapiSecretStore().SetSecret("llm_key", args[1]);
                    Console.WriteLine("API Key 已用 DPAPI 加密保存。");
                    return 0;
                }
                case "record":
                {
                    // 录屏状态在进程内，单条命令内完成 开始→等待→停止
                    var seconds = int.TryParse(ArgValue(args, "--seconds"), out var s) ? Math.Clamp(s, 1, 600) : 5;
                    var cap = services.Capture ?? throw new InvalidOperationException("缺少截图服务");
                    RecordingChromeService? chrome = args.Contains("--chrome") ? new RecordingChromeService(log) : null;
                    chrome?.HealFromPreviousRun();
                    var recorder = new FFmpegRecorder(ToolFactory.CreateFFmpeg(services), () => cap.GetVirtualScreenRect(),
                        log, services.Settings, chrome);
                    var options = ParseRecordOptions(args, cap.GetVirtualScreenRect());
                    var file = recorder.Start(options);
                    Console.WriteLine($"录制中({seconds}s): {file}");
                    Thread.Sleep(seconds * 1000);
                    var stopped = recorder.Stop();
                    var zoom = recorder.ZoomPending
                        ? recorder.BuildZoomAsync(null, CancellationToken.None).GetAwaiter().GetResult()
                        : null;
                    var framed = recorder.BuildFramedAsync(null, CancellationToken.None).GetAwaiter().GetResult();
                    Console.WriteLine(Json.Serialize(new { success = true, output = stopped, zoom, framed }));
                    return 0;
                }
                case "edge-url":
                {
                    // Edge 桥接验证：读用户 Edge 地址栏 URL → 在 AI 浏览器打开同一页面
                    var edge = System.Diagnostics.Process.GetProcessesByName("msedge")
                        .FirstOrDefault(p => p.MainWindowHandle != 0);
                    if (edge is null) { Console.WriteLine("{\"error\": \"Edge 未运行\"]}"); return 1; }
                    var uia2 = new UiAutomationService(IntPtr.Zero, log);
                    var url = uia2.TryReadBrowserUrl(edge.MainWindowHandle);
                    Console.WriteLine("edge url: " + (url ?? "(读取失败)"));
                    if (url is null) return 1;
                    var agent = services.Agent;
                    if (agent is null || !agent.EnsureAlive()) { Console.WriteLine("{\"error\": \"Agent 服务不可用\"]}"); return 1; }
                    var resp = agent.Post("browser/open", new() { ["url"] = url }, 60);
                    Console.WriteLine(QiangAssistant.Core.Json.Serialize(resp));
                    return resp is null || resp.ContainsKey("error") ? 1 : 0;
                }
                case "engines":
                    return CmdEngines(settings, log);
                case "run":
                    return CmdRun(args, services, log);
                default:
                    PrintHelp();
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"错误: {ex.Message}");
            log.Error("CLI 执行失败", ex);
            return 1;
        }
    }

    private static int CmdTools(ToolServices services)
    {
        var registry = ToolFactory.CreateDefault(services);
        foreach (var t in registry.All)
            Console.WriteLine($"{t.Id,-28} {t.Name,-10} 风险={t.Risk}  {t.Description}");
        return 0;
    }

    private static int CmdRun(string[] args, ToolServices services, ILog log)
    {
        if (args.Length < 2) { Console.WriteLine("用法: run <toolId> [--target path]... [--params json]"); return 2; }
        var toolId = args[1];
        var registry = ToolFactory.CreateDefault(services);
        var tool = registry.TryGet(toolId);
        if (tool is null) { Console.Error.WriteLine($"未注册的工具: {toolId}"); return 2; }

        var targets = new List<TargetContext>();
        for (int i = 2; i < args.Length - 1; i++)
        {
            if (args[i] == "--target")
            {
                var path = args[++i];
                targets.Add(new TargetContext
                {
                    TargetType = System.IO.Directory.Exists(path) ? TargetType.Folder : TargetType.File,
                    FilePath = path,
                    FilePaths = new List<string> { path },
                });
            }
        }
        var parameters = new Dictionary<string, object?>();
        var paramsJson = ArgValue(args, "--params");
        if (paramsJson is not null)
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, object?>>(paramsJson);
            if (parsed is not null) parameters = parsed;
        }

        var request = new ToolRequest { ToolId = toolId, Targets = targets, Parameters = parameters };
        if (!tool.CanExecute(request))
        {
            Console.Error.WriteLine("工具拒绝执行：目标类型不匹配。");
            return 3;
        }

        var sw = Stopwatch.StartNew();
        var result = tool.ExecuteAsync(request, null, CancellationToken.None).GetAwaiter().GetResult();
        sw.Stop();
        Console.WriteLine(Json.Serialize(new
        {
            tool = toolId,
            success = result.Success,
            message = result.Message,
            error = result.Error,
            outputs = result.OutputFiles,
            data = result.Data,
            durationMs = sw.ElapsedMilliseconds,
        }));
        return result.Success ? 0 : 1;
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    /// <summary>
    /// 录屏取景参数（装机验收走这条，因为向导窗只有 App 进程里才有）：
    /// <c>--mode fullscreen|window|region</c>、<c>--rect x,y,w,h</c>（物理像素、虚拟屏坐标）、
    /// <c>--mic 设备名</c>（给了就是收声，传空串则自动取第一个音频输入设备）、
    /// <c>--hide-icons</c> / <c>--hide-taskbar</c>（配合 <c>--chrome</c> 才生效：真去动桌面）。
    /// </summary>
    private static RecordOptions ParseRecordOptions(string[] args, RectI screen)
    {
        var mode = ArgValue(args, "--mode") switch
        {
            "window" => RecordMode.Window,
            "region" => RecordMode.Region,
            _ => RecordMode.Fullscreen,
        };
        var rect = screen;
        if (ArgValue(args, "--rect") is { } r)
        {
            var p = r.Split(',', StringSplitOptions.TrimEntries);
            if (p.Length == 4 && int.TryParse(p[0], out var x) && int.TryParse(p[1], out var y) &&
                int.TryParse(p[2], out var w) && int.TryParse(p[3], out var h) && w > 1 && h > 1)
                rect = new RectI(x, y, w, h);
        }
        var mic = ArgValue(args, "--mic");
        return new RecordOptions
        {
            Mode = mode,
            Rect = rect,
            Microphone = mic is not null,
            MicDevice = string.IsNullOrWhiteSpace(mic) ? null : mic,
            HideDesktopIcons = args.Contains("--hide-icons"),
            HideTaskbar = args.Contains("--hide-taskbar"),
        };
    }

    /// <summary>装机验收：每个引擎最终落在哪、是不是随包自带的那份。</summary>
    private static int CmdEngines(AppSettings settings, ILog log)
    {
        var root = BundledTools.Root;
        Console.WriteLine($"引擎根目录: {root}");
        Report("ffmpeg", new FFmpegService(settings, log).Detect(), root);
        Report("ffprobe", BundledTools.Find("ffmpeg", "ffprobe.exe"), root);
        Report("libreoffice", new OfficeService(settings, log).DetectLibreOffice(), root);
        Report("7zip", new ArchiveService(settings, log).DetectSevenZip(), root);
        Report("ghostscript", new PdfService(settings, log).DetectGhostscript(), root);
        Report("agent", BundledTools.Find("agent", "qiang-agent.exe"), root);
        return 0;
    }

    private static void Report(string name, string? path, string bundledRoot)
    {
        if (path is null) { Console.WriteLine($"  {name,-12} (未检测到)"); return; }
        var from = path.StartsWith(bundledRoot, StringComparison.OrdinalIgnoreCase) ? "自带" : "系统";
        Console.WriteLine($"  {name,-12} [{from}] {path}");
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            强哥小秘 CLI
              tools list                       列出全部工具
              run <toolId> [--target path]... [--params json]
              engines                          打印各转换引擎的探测结果（打包验收用）
              make-fixtures --out <dir>        生成测试夹具
              set-key <apiKey>                 DPAPI 加密保存 LLM Key
            """);
    }
}
