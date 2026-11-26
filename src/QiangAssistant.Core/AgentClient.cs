using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using QiangAssistant.Core;

namespace QiangAssistant.Core;

/// <summary>Python Agent Service 客户端（仅 127.0.0.1）。实现 Core 的 IAgentApi。</summary>
public sealed class AgentClient : IAgentApi
{
    private readonly HttpClient _http;
    private readonly AppSettings _settings;
    private readonly DpapiSecretStore _secrets;
    private readonly ILog _log;
    private DateTime _lastAliveCheck = DateTime.MinValue;
    private bool _lastAlive;

    public AgentClient(AppSettings settings, DpapiSecretStore secrets, ILog log)
    {
        _settings = settings;
        _secrets = secrets;
        _log = log;
        // 全局超时设为无限：大文件下载（视频）需要远超 15 秒；
        // 每个请求用各自的 CancellationTokenSource 限时（见 Post/Get/OcrRegion/IsAlive）。
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{ResolveAgentPort(settings)}/"), Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>QIANG_AGENT_PORT 让装机验收时能把客户端指到另一个 agent 实例，普通用户不用设。</summary>
    private static int ResolveAgentPort(AppSettings settings) =>
        int.TryParse(Environment.GetEnvironmentVariable("QIANG_AGENT_PORT"), out var p) && p > 0 ? p : settings.AgentPort;

    private string? ApiKey => _secrets.GetSecret("llm_key");

    private void AddAuth(HttpRequestMessage req)
    {
        if (ApiKey is { } key)
            req.Headers.Add("X-Api-Key", key);
    }

    public bool IsAlive()
    {
        if ((DateTime.Now - _lastAliveCheck).TotalMilliseconds < 2000) return _lastAlive;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
            using var req = new HttpRequestMessage(HttpMethod.Get, "health");
            AddAuth(req);
            using var resp = _http.SendAsync(req, cts.Token).GetAwaiter().GetResult();
            _lastAlive = resp.IsSuccessStatusCode;
        }
        catch { _lastAlive = false; }
        _lastAliveCheck = DateTime.Now;
        return _lastAlive;
    }

    public bool LlmConfigured() => !string.IsNullOrWhiteSpace(ApiKey);

    private DateTime _capsAt = DateTime.MinValue;
    private Dictionary<string, bool>? _caps;

    /// <summary>
    /// agent /health 的 capabilities 名单（browser / ocr / doc / llm）。
    /// 先问一次带缓存的探活：agent 没起来时不再白等一个网络往返——文件菜单每次拖拽都会重建。
    /// </summary>
    public bool HasCapability(string name)
    {
        if (!IsAlive())
        {
            _caps = null;
            return false;
        }
        if (_caps is null || (DateTime.Now - _capsAt).TotalMinutes >= 5)
        {
            _capsAt = DateTime.Now;
            _caps = FetchCapabilities();
        }
        return _caps is not null && _caps.TryGetValue(name, out var on) && on;
    }

    private Dictionary<string, bool>? FetchCapabilities()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var req = new HttpRequestMessage(HttpMethod.Get, "health");
            AddAuth(req);
            using var resp = _http.SendAsync(req, cts.Token).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode) return null;
            var body = resp.Content.ReadAsStreamAsync(cts.Token).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("capabilities", out var caps) ||
                caps.ValueKind != JsonValueKind.Object)
                return null;
            var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in caps.EnumerateObject())
                result[prop.Name] = prop.Value.ValueKind == JsonValueKind.True;
            return result;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>探活；不可达时尝试拉起 Agent（安装版用随包的 tools\agent，开发版用 agent\server.py）并等待最多 15 秒。</summary>
    public bool EnsureAlive()
    {
        if (IsAlive()) return true;
        try
        {
            var psi = BuildAgentStartInfo(_settings.AgentPort);
            if (psi is null) return false;
            System.Diagnostics.Process.Start(psi);
            _log.Info("Agent 服务不可达，已自动重新拉起");
        }
        catch (Exception ex)
        {
            _log.Warn($"自动拉起 Agent 失败: {ex.Message}");
            return false;
        }
        for (int i = 0; i < 30; i++)
        {
            System.Threading.Thread.Sleep(500);
            _lastAliveCheck = DateTime.MinValue; // 强制重新探活
            if (IsAlive()) return true;
        }
        return false;
    }

    internal static System.Diagnostics.ProcessStartInfo? BuildAgentStartInfo(int port)
    {
        var frozen = BundledTools.Find("agent", "qiang-agent.exe");
        if (frozen is not null)
            return new System.Diagnostics.ProcessStartInfo
            {
                FileName = frozen,
                Arguments = $"--port {port}",
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

        var root = Paths.FindProjectRoot();
        var serverPy = root is null ? null : System.IO.Path.Combine(root, "agent", "server.py");
        if (serverPy is null || !System.IO.File.Exists(serverPy)) return null;
        var py = FindPython();
        if (py is null) return null;
        var venvPy = System.IO.Path.Combine(root!, "agent", ".venv", "Scripts", "python.exe");
        if (System.IO.File.Exists(venvPy)) py = venvPy;
        return new System.Diagnostics.ProcessStartInfo
        {
            FileName = py,
            Arguments = $"\"{serverPy}\" --port {port}",
            WorkingDirectory = System.IO.Path.GetDirectoryName(serverPy)!,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
    }

    private static string? FindPython()
    {
        var candidates = new List<string>
        {
            @"C:\Program Files\Python312\python.exe",
            @"C:\Python312\python.exe",
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Python\Python312\python.exe"),
        };
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = System.IO.Path.Combine(dir.Trim(), "python.exe");
            if (System.IO.File.Exists(p) && !p.Contains("WindowsApps")) candidates.Insert(0, p);
        }
        return candidates.FirstOrDefault(System.IO.File.Exists);
    }

    public ParsedIntent? LlmIntent(string text, TargetContext? target, List<string> files)
    {
        var payload = new Dictionary<string, object?>
        {
            ["text"] = text,
            ["target"] = target?.Describe(),
            ["files"] = files,
            ["tools"] = ToolCatalog(),
        };
        var resp = Post("llm/intent", payload, 30);
        if (resp is null) return null;
        if (resp.TryGetValue("error", out var e) && e is not null) { _log.Warn($"LLM 路由失败: {e}"); return null; }
        var tool = resp.TryGetValue("tool", out var t) ? t?.ToString() : null;
        if (string.IsNullOrWhiteSpace(tool)) return null;
        var intent = new ParsedIntent { ToolId = tool!, Source = "llm", Confidence = 0.9 };
        if (resp.TryGetValue("parameters", out var p) && p is JsonElement pe && pe.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in pe.EnumerateObject())
                intent.Parameters[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.Number when prop.Value.TryGetInt64(out var l) => l,
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => prop.Value.ToString(),
                };
        }
        if (resp.TryGetValue("say", out var s)) intent.Say = s?.ToString() ?? "";

        // LLM 参数名归一化：模型常用近义键名，统一映射到工具的真实参数名
        intent.Parameters = NormalizeParams(intent.Parameters);
        return intent;
    }

    private static readonly Dictionary<string, string> ParamAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["target_size"] = "targetSizeMB", ["size_mb"] = "targetSizeMB", ["targetsize"] = "targetSizeMB",
        ["target_size_mb"] = "targetSizeMB", ["size"] = "targetSizeMB", ["目标体积"] = "targetSizeMB",
        ["file_path"] = "file", ["path"] = "file", ["source"] = "file", ["input"] = "file",
        ["filename"] = "file", ["文件"] = "file",
        ["filenames"] = "files", ["file_list"] = "files", ["paths"] = "files", ["inputs"] = "files",
        ["template"] = "pattern", ["pattern_template"] = "pattern", ["naming"] = "pattern", ["命名规则"] = "pattern",
        ["quality"] = "quality", ["质量"] = "quality",
        ["link"] = "url", ["网址"] = "url",
        ["value"] = "text", ["content"] = "text", ["input_text"] = "text",
        ["css"] = "selector", ["xpath"] = "selector",
        ["keys"] = "combo", ["hotkey"] = "combo",
        ["application"] = "app", ["name"] = "app",
        ["dest"] = "destDir", ["destination"] = "destDir", ["output_dir"] = "destDir",
        ["prompt"] = "instruction", ["task_desc"] = "instruction", ["op"] = "action", ["operation"] = "action",
        ["question_text"] = "question", ["ask"] = "question",
        ["top"] = "limit", ["top_n"] = "limit", ["count"] = "limit", ["目录"] = "dir", ["folder"] = "dir",
        ["start"] = "startSec", ["from"] = "startSec", ["开始"] = "startSec", ["开始时间"] = "startSec",
        ["duration"] = "durationSec", ["时长"] = "durationSec", ["持续"] = "durationSec",
        ["end"] = "endSec", ["to"] = "endSec", ["结束"] = "endSec", ["结束时间"] = "endSec",
        ["gain_db"] = "gainDb", ["volume_gain"] = "gainDb", ["db"] = "gainDb", ["音量增益"] = "gainDb",
        ["precise"] = "accurate", ["精确"] = "accurate",
        ["start_time"] = "startSec", ["end_time"] = "endSec",
        ["scale_height"] = "scaleHeight", ["resolution"] = "scaleHeight", ["height"] = "scaleHeight", ["分辨率"] = "scaleHeight",
        ["frame_rate"] = "fps", ["帧率"] = "fps",
        ["trim_end"] = "trimEndSec", ["cut_end"] = "trimEndSec", ["去掉结尾"] = "trimEndSec",
        ["rotate_mode"] = "mode", ["angle"] = "mode", ["翻转"] = "mode", ["旋转"] = "mode",
        ["operations"] = "ops", ["steps"] = "ops", ["操作列表"] = "ops",
        // 桌面 Agent 工具（app/ui/skill/search）
        ["app_name"] = "app", ["应用"] = "app", ["app_id"] = "app",
        ["control"] = "control_type", ["element"] = "name_contains", ["控件"] = "name_contains",
        ["contact_name"] = "contact", ["联系人"] = "contact", ["receiver"] = "contact", ["收件人"] = "contact",
        ["message_text"] = "text", ["消息"] = "text", ["msg"] = "text",
        ["search_keyword"] = "query", ["keyword"] = "query", ["关键词"] = "query", ["搜索词"] = "query",
        ["folder_name"] = "name", ["文件夹名"] = "name", ["dir"] = "root", ["directory"] = "root",
        ["expected_text"] = "expected", ["contains"] = "expected", ["包含"] = "expected",
        ["timeout"] = "timeout_ms", ["time_out"] = "timeout_ms",
    };

    private static Dictionary<string, object?> NormalizeParams(Dictionary<string, object?> pars)
    {
        var result = new Dictionary<string, object?>();
        foreach (var (key, value) in pars)
        {
            var k = ParamAliases.GetValueOrDefault(key, key);
            // 归一化后若与已有键冲突，保留先到的
            if (!result.ContainsKey(k)) result[k] = value;
        }
        return result;
    }

    private string ToolCatalog()
    {
        // 简化目录：由 App 层填充工具描述（构造时注册表尚未就绪，运行期生成）
        return _catalog ??= BuildCatalog();
    }
    private string? _catalog;
    public void SetCatalog(string catalog) => _catalog = catalog;
    private string BuildCatalog() => "";

    public List<OcrItem>? OcrRegion(byte[] pngBytes)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new ByteArrayContent(pngBytes), "image", "region.png");
            using var req = new HttpRequestMessage(HttpMethod.Post, "ocr/region") { Content = content };
            AddAuth(req);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            using var resp = _http.SendAsync(req, cts.Token).GetAwaiter().GetResult();
            var json = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var doc = Json.Deserialize<Dictionary<string, object?>>(json);
            if (doc is null || !doc.TryGetValue("items", out var itemsObj) || itemsObj is not JsonElement arr || arr.ValueKind != JsonValueKind.Array)
                return null;
            var list = new List<OcrItem>();
            foreach (var it in arr.EnumerateArray())
            {
                var text = it.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                var score = it.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetDouble() : 0;
                int[] box = new int[8];
                if (it.TryGetProperty("box", out var bx) && bx.ValueKind == JsonValueKind.Array)
                {
                    var i = 0;
                    // 兼容两种格式：[[x1,y1],[x2,y2],...]（嵌套）与 [x1,y1,x2,y2,...]（拍平）
                    foreach (var n in bx.EnumerateArray())
                    {
                        if (n.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var v in n.EnumerateArray())
                                if (i < 8 && v.ValueKind == JsonValueKind.Number) box[i++] = (int)v.GetDouble();
                        }
                        else if (i < 8 && n.ValueKind == JsonValueKind.Number)
                            box[i++] = (int)n.GetDouble();
                    }
                }
                list.Add(new OcrItem(text, score, box));
            }
            return list;
        }
        catch (Exception ex)
        {
            _log.Warn($"OCR 请求失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 会真的去调大模型的端点。设置页那两个「Base URL / 模型」以前只有「测试连接」读得到，
    /// 调用路径全靠 Python 里硬编码的智谱默认值——真实踩坑：改成自建端点、测试通过，实际仍在打智谱。
    /// 这里统一把配置带上去，缺省才用服务端默认。
    /// </summary>
    private static readonly HashSet<string> LlmEndpoints =
    [
        "llm/intent", "llm/chat", "vision/plan", "vision/ocr_step", "vision/step", "vision/ask",
        "browser/plan", "browser/judge",
    ];

    public Dictionary<string, object?>? Post(string path, Dictionary<string, object?> payload, int timeoutSec = 120)
        => Post(path, payload, timeoutSec, CancellationToken.None);

    /// <summary>带外部取消令牌的重载：工具被超时/用户取消时能真正断开请求，避免 agent 侧孤儿任务持续占用 CPU。</summary>
    public Dictionary<string, object?>? Post(string path, Dictionary<string, object?> payload, int timeoutSec, CancellationToken ct)
    {
        try
        {
            if (LlmEndpoints.Contains(path.TrimStart('/')))
            {
                if (string.IsNullOrWhiteSpace(payload.GetValueOrDefault("base_url") as string)
                    && !string.IsNullOrWhiteSpace(_settings.LlmBaseUrl))
                    payload["base_url"] = _settings.LlmBaseUrl;
                // 视觉端点的默认模型由调用方指定（屏幕问答传 VisionModel），没传才用主模型
                if (!payload.ContainsKey("model")) payload["model"] = _settings.LlmModel;
            }
            using var req = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(Json.Serialize(payload), Encoding.UTF8, "application/json"),
            };
            AddAuth(req);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
            using var resp = _http.SendAsync(req, cts.Token).GetAwaiter().GetResult();
            var json = resp.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
            return Json.Deserialize<Dictionary<string, object?>>(json);
        }
        catch (OperationCanceledException)
        {
            _log.Warn($"POST {path} 已取消/超时");
            throw; // 让执行器按「超时/中止」统一报，不混成「组件失败」
        }
        catch (Exception ex)
        {
            _log.Warn($"POST {path} 失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>设置页「测试连接」：直接以给定配置调用一次 LLM。</summary>
    public async Task<(bool ok, string msg)> TestLlmAsync(string baseUrl, string model)
    {
        try
        {
            var key = ApiKey;
            if (string.IsNullOrWhiteSpace(key)) return (false, "未保存 API Key");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {key}");
            var body = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["messages"] = new object[] { new Dictionary<string, object> { ["role"] = "user", ["content"] = "回复：OK" } },
                ["max_tokens"] = 8,
            };
            using var resp = await client.PostAsync($"{baseUrl.TrimEnd('/')}/chat/completions",
                new StringContent(Json.Serialize(body), Encoding.UTF8, "application/json"));
            var text = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode) return (true, "连接成功");
            return (false, $"HTTP {(int)resp.StatusCode}: {(text.Length > 120 ? text[..120] : text)}");
        }
        catch (Exception ex)
        {
            return (false, $"连接失败：{ex.Message}");
        }
    }
}
