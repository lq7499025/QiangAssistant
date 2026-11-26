using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 「AI 管家」工具集：剪贴板 AI / 屏幕问答 / 系统控制 / 找大文件。
/// 共同点：不依赖用户选文件、响应快、一句话直达。
/// </summary>

/// <summary>
/// 剪贴板 AI：读取剪贴板文本 → LLM 按指令处理（润色/翻译/总结/改写…）→ 气泡显示 + 结果自动写回剪贴板。
/// </summary>
public sealed class ClipboardAiTool : QiangToolBase
{
    public ClipboardAiTool(ToolServices s) : base(s) { }
    public override string Id => "clip.ask";
    public override string Name => "剪贴板 AI";
    public override string Description => "处理刚复制的内容：润色、翻译、总结、改写、纠错、解释等，结果自动复制回剪贴板。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => true;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        // GetParam 给 "" 默认值会短路 ?? 回退（"" 不是 null），参数缺失时永远轮不到 UserText——真实事故：
        // LLM 路由把话分给本工具但 parameters 为空，用户原话就在 UserText 里却报「没有可回答的内容」。
        // 统一用 null 默认值：参数真缺失才回退 UserText。
        var instruction = r.GetParam<string?>("instruction", null) ?? r.UserText ?? "";
        if (string.IsNullOrWhiteSpace(instruction))
            return ToolResult.Fail("缺少处理指令（如：润色 / 翻译成英文 / 总结一下）。");

        var clip = GetClipboardText();
        if (string.IsNullOrWhiteSpace(clip))
            return ToolResult.Fail("剪贴板里没有文本内容。请先复制一段文字（文件/图片暂不支持）。");
        if (clip.Length > 8000)
            clip = clip[..8000] + "\n…(过长已截断)";

        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive() || !agent.LlmConfigured())
            return ToolResult.Fail("剪贴板 AI 需要内置 AI 组件和已配置的 LLM Key（设置 → AI 模型）。");

        progress?.Report(new ToolProgress { Message = "AI 处理中…" });
        var resp = agent.Post("llm/chat", new Dictionary<string, object?>
        {
            ["system"] = "你是「小秘」剪贴板助手：按用户指令处理他复制的内容。只输出处理结果本身，不要解释、不要加前后缀。" +
                         "若指令是提问，则简洁回答（≤200字）。",
            ["messages"] = new List<object>
            {
                new Dictionary<string, object> { ["role"] = "user", ["content"] = $"指令：{instruction}\n\n内容：\n{clip}" },
            },
        }, 90);
        if (resp is null)
            return ToolResult.Fail("内置 AI 组件无响应。");
        if (resp.TryGetValue("error", out var err) && err is not null)
            return ToolResult.Fail($"AI 处理失败：{err}");

        var reply = resp.TryGetValue("reply", out var rp) ? rp?.ToString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(reply))
            return ToolResult.Fail("AI 没有返回内容。");

        SetClipboardText(reply); // 结果写回剪贴板：直接可粘贴
        return new ToolResult
        {
            Success = true,
            Message = $"已处理并复制到剪贴板：\n{(reply.Length > 600 ? reply[..600] + "…" : reply)}",
            Data = new() { ["chars"] = reply.Length },
        };
    }

    /// <summary>读剪贴板文本（剪贴板是 STA 专属，工具线程是 MTA → 开临时 STA 线程）。</summary>
    internal static string GetClipboardText()
    {
        string text = "";
        var t = new Thread(() =>
        {
            try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch { }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(1500);
        return text;
    }

    internal static void SetClipboardText(string value)
    {
        var t = new Thread(() =>
        {
            try { Clipboard.SetText(value); }
            catch { }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(1500);
    }
}

/// <summary>
/// 小秘对话：与强哥正常交流。
/// 以前凡是没被规则接住的话，只能落到「我还没理解这个指令」这类固定话术上；
/// 既然 API 已经配好，这类话就该由小秘自己开口——闲聊、答疑、要建议、要思路都能聊。
/// </summary>
public sealed class ChatTool : QiangToolBase
{
    public ChatTool(ToolServices s) : base(s) { }
    public override string Id => "assistant.chat";
    public override string Name => "小秘对话";
    public override string Description => "和小秘自由对话：闲聊、提问、要建议、要思路（需已配置 LLM Key）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => true;

    /// <summary>
    /// 人设：叫强哥、自称小秘、说话简洁务实。
    /// 这段话是「像不像一个贴身小秘」的全部来源——只写「助手」两个字，模型就会退回客服腔。
    /// </summary>
    private const string Persona = """
        你是「强哥小秘」——云南天景物业强哥的专属桌面小秘，一直在他电脑旁边干活。
        1. 称呼用户「强哥」，自然地叫；一段话里最多叫一次，别显得机械。
        2. 你是强哥的小秘：熟悉他的电脑、文件和桌面操作，需要动手的事你直接上手。
        3. 可以正常聊天：问近况、吐槽、请教、商量措辞、讨论思路，都直接回答，别推诿、别回避。
        4. 风格：简洁、口语、务实、有分寸。不说「作为一个 AI」「很高兴为您服务」这类话；
           默认不用 Markdown 列表和加粗，除非用户明确要求。
        5. 不确定的事就说不确定，不要编造事实。
        6. 回答长度：默认一到三句话；用户要细节才展开。
        """;

    /// <summary>注入模型的最大历史轮数（落盘由 AssistantMemory 负责，最多存 40 轮）。</summary>
    private const int MaxHistoryTurns = 12;

    /// <summary>把长期记忆拼进人设：有记忆时小秘「记得」平时相处中强哥交代过的事。</summary>
    private static string BuildSystemPrompt()
    {
        var facts = AssistantMemory.Facts();
        if (string.IsNullOrWhiteSpace(facts)) return Persona;
        return Persona + "\n\n【你记着的事（平时和强哥相处中记下的，回答时用得上）】\n" + facts.Trim();
    }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var text = (r.GetParam<string?>("text", null) ?? r.UserText ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text))
            return ToolResult.Fail("没有可回答的内容。");

        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive() || !agent.LlmConfigured())
            return ToolResult.Fail("小秘对话需要已配置的 LLM Key（设置 → AI 模型）。");

        progress?.Report(new ToolProgress { Message = "想一下…" });

        var messages = new List<object>();
        var history = AssistantMemory.LoadHistory(); // 内部带锁，首次从盘上加载，之后走缓存
        foreach (var (role, content) in history.Skip(Math.Max(0, history.Count - MaxHistoryTurns * 2)))
            messages.Add(new Dictionary<string, object> { ["role"] = role, ["content"] = content });
        messages.Add(new Dictionary<string, object> { ["role"] = "user", ["content"] = text });

        var resp = agent.Post("llm/chat", new Dictionary<string, object?>
        {
            ["system"] = BuildSystemPrompt(),
            ["messages"] = messages,
        }, 90);

        if (resp is null) return ToolResult.Fail("内置 AI 组件无响应。");
        if (resp.TryGetValue("error", out var err) && err is not null) return ToolResult.Fail($"对话失败：{err}");

        var reply = resp.TryGetValue("reply", out var rp) ? rp?.ToString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(reply)) return ToolResult.Fail("AI 没有返回内容。");

        // 记忆：先落盘对话历史（重启接着聊），再异步提炼长期记忆（不阻塞回复）
        AssistantMemory.AppendHistory(text, reply);
        AssistantMemory.RefineAsync(text, reply,
            prompt =>
            {
                var refineResp = agent.Post("llm/chat", new Dictionary<string, object?>
                {
                    ["system"] = "你是记忆整理员。只输出要求的内容，不要任何解释。",
                    ["messages"] = new List<object> { new Dictionary<string, object> { ["role"] = "user", ["content"] = prompt } },
                }, 60);
                return refineResp is not null && refineResp.TryGetValue("reply", out var v) ? v?.ToString() : null;
            },
            msg => Services.Log.Info($"[记忆] {msg}"));

        return new ToolResult
        {
            Success = true,
            Message = reply,
            DisplayMs = 20000, // 聊天回复要看得久：4 秒刚读完就消失了
            Data = new() { ["chars"] = reply.Length },
        };
    }
}

/// <summary>
/// 屏幕问答：截取当前前台窗口 → 视觉模型回答「这是什么/报错什么意思/下一步点哪里」。
/// 隐私：受设置「允许把截图上传给视觉模型」控制；未配置视觉模型时明确报错。
/// </summary>
public sealed class ScreenAskTool : QiangToolBase
{
    public ScreenAskTool(ToolServices s) : base(s) { }
    public override string Id => "screen.ask";
    public override string Name => "屏幕问答";
    public override string Description => "截取当前屏幕，回答关于屏幕内容的问题（报错解释、页面说明、下一步操作建议）。截图会上传给视觉模型。";
    public override RiskLevel Risk => RiskLevel.Low; // 隐私由设置开关控制，不弹确认
    public override bool CanExecute(ToolRequest r) => true;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Win32Rect rect);

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var question = r.GetParam<string?>("question", null) ?? r.UserText ?? "";
        if (string.IsNullOrWhiteSpace(question))
            question = "这个屏幕上有什么？简要说明当前界面和下一步可以做什么。";

        var capture = Services.Capture;
        var agent = Services.Agent;
        if (capture is null || agent is null || !agent.EnsureAlive())
            return ToolResult.Fail("屏幕问答需要内置视觉组件。请重启强哥小秘后再试。");
        if (!Services.Settings.AllowUploadScreenshots)
            return ToolResult.Fail("屏幕问答需要把截图上传给视觉模型。当前设置禁止（设置 → 隐私与安全 → 允许把截图上传给视觉模型）。");
        if (!agent.LlmConfigured())
            return ToolResult.Fail("屏幕问答需要已配置的 LLM Key（设置 → AI 模型）。");
        // 选了 DeepSeek 这类没有视觉模型的厂商时视觉模型是空的。不能拿主模型硬凑这一次调用——文本模型
        // 认不了图，只会照着问题编一段。当场说清去哪改，比给一个假答案好。
        if (string.IsNullOrWhiteSpace(Services.Settings.VisionModel))
            return ToolResult.Fail("当前 AI 厂商没有视觉模型，「问屏幕」用不了（设置 → AI 模型：换智谱或阿里云百炼，或在「视觉模型」里填一个该地址支持的模型名）。");

        progress?.Report(new ToolProgress { Message = "正在看屏幕…" });

        // 优先截前台窗口（问题通常关于正在看的界面），失败退回全屏
        var region = capture.GetVirtualScreenRect();
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var w)
                && w.Right - w.Left >= 400 && w.Bottom - w.Top >= 300)
                region = new RectI(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
        }
        catch { }

        var png = capture.CaptureRegionPng(region);
        var b64 = Convert.ToBase64String(ShrinkForVision(png, 1280));

        var resp = agent.Post("vision/ask", new Dictionary<string, object?>
        {
            ["image_base64"] = b64,
            ["question"] = question,
            ["model"] = Services.Settings.VisionModel,
        }, 120);
        if (resp is null)
            return ToolResult.Fail("内置 AI 组件无响应。");
        if (resp.TryGetValue("error", out var err) && err is not null)
            return ToolResult.Fail($"屏幕问答失败：{err}");

        var reply = resp.TryGetValue("reply", out var rp) ? rp?.ToString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(reply))
            return ToolResult.Fail("视觉模型没有返回内容。");

        return new ToolResult
        {
            Success = true,
            Message = reply,
            Data = new() { ["chars"] = reply.Length },
        };
    }

    /// <summary>PNG → 缩放 JPEG（复用视觉 Agent 的上传瘦身逻辑）。</summary>
    private static byte[] ShrinkForVision(byte[] png, int maxW)
    {
        using var msIn = new MemoryStream(png);
        using var bmp = SkiaSharp.SKBitmap.Decode(msIn);
        if (bmp is null) return png;
        int w = bmp.Width, h = bmp.Height;
        if (w > maxW) { h = h * maxW / w; w = maxW; }
        using var scaled = w == bmp.Width ? bmp.Copy() : bmp.Resize(new SkiaSharp.SKImageInfo(w, h), SkiaSharp.SKFilterQuality.Medium);
        if (scaled is null) return png;
        using var img = SkiaSharp.SKImage.FromBitmap(scaled);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        using var ms = new MemoryStream();
        data.SaveTo(ms);
        return ms.ToArray();
    }
}

/// <summary>
/// 音量控制：媒体音量键实现（每次步进 2%），零 LLM 依赖、秒级。
/// action: up / down / mute / set（percent 参数 0-100）
/// </summary>
public sealed class VolumeTool : QiangToolBase
{
    private const byte VK_VOLUME_UP = 0xAF;
    private const byte VK_VOLUME_DOWN = 0xAE;
    private const byte VK_VOLUME_MUTE = 0xAD;

    public VolumeTool(ToolServices s) : base(s) { }
    public override string Id => "sys.volume";
    public override string Name => "音量控制";
    public override string Description => "调大/调小/静音系统音量，或设置到指定百分比。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("action", null) is not null || !string.IsNullOrWhiteSpace(r.UserText);

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var action = r.GetParam("action", "") ?? InferAction(r.UserText);
        if (string.IsNullOrWhiteSpace(action))
            return Task.FromResult(ToolResult.Fail("缺少音量操作（up/down/mute/set + percent）。"));

        switch (action.ToLowerInvariant())
        {
            case "up":
                TapKey(VK_VOLUME_UP, 5);
                return Task.FromResult(ToolResult.Ok("已调大音量。"));
            case "down":
                TapKey(VK_VOLUME_DOWN, 5);
                return Task.FromResult(ToolResult.Ok("已调小音量。"));
            case "mute":
                TapKey(VK_VOLUME_MUTE, 1);
                return Task.FromResult(ToolResult.Ok("已切换静音。"));
            case "set":
                var percent = Math.Clamp(r.GetParam("percent", 30), 0, 100);
                TapKey(VK_VOLUME_DOWN, 50);           // 50×2% → 保底拉到 0
                if (percent > 0) TapKey(VK_VOLUME_UP, percent / 2); // 每键 2%
                return Task.FromResult(ToolResult.Ok($"音量已设为约 {percent / 2 * 2}%。"));
            default:
                return Task.FromResult(ToolResult.Fail($"未知音量操作：{action}"));
        }
    }

    private static string? InferAction(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var pct = System.Text.RegularExpressions.Regex.Match(text, @"(\d{1,3})\s*%");
        if (pct.Success && int.TryParse(pct.Groups[1].Value, out var v)) return "set:" + v;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "静音")) return "mute";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "大|高|升")) return "up";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "小|低|降")) return "down";
        return null;
    }

    private static void TapKey(byte vk, int times)
    {
        for (int i = 0; i < times; i++)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 2, UIntPtr.Zero); // KEYEVENTF_KEYUP
            Thread.Sleep(12);
        }
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}

/// <summary>媒体控制：播放/暂停、上一首/下一首（系统媒体键，主流播放器通用）。</summary>
public sealed class MediaControlTool : QiangToolBase
{
    private const byte VK_PLAY_PAUSE = 0xB3;
    private const byte VK_NEXT = 0xB0;
    private const byte VK_PREV = 0xB1;
    private const byte VK_STOP = 0xB2;

    public MediaControlTool(ToolServices s) : base(s) { }
    public override string Id => "sys.media";
    public override string Name => "媒体控制";
    public override string Description => "播放/暂停、下一首、上一首、停止（系统媒体键，网易云/QQ音乐等通用）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("action", null) is not null || !string.IsNullOrWhiteSpace(r.UserText);

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var action = (r.GetParam("action", "") ?? InferAction(r.UserText) ?? "").ToLowerInvariant();
        var vk = action switch
        {
            "play" or "pause" or "play_pause" or "toggle" => VK_PLAY_PAUSE,
            "next" => VK_NEXT,
            "prev" or "previous" => VK_PREV,
            "stop" => VK_STOP,
            _ => (byte)0,
        };
        if (vk == 0)
            return Task.FromResult(ToolResult.Fail("缺少媒体操作（play_pause/next/prev/stop）。"));
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
        var name = action switch
        {
            "next" => "已切到下一首。",
            "prev" or "previous" => "已切到上一首。",
            "stop" => "已停止播放。",
            _ => "已切换播放/暂停。",
        };
        return Task.FromResult(ToolResult.Ok(name));
    }

    private static string? InferAction(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "下一?首|切歌|快进")) return "next";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "上一?首")) return "prev";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "停止")) return "stop";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "暂停|播放|继续")) return "play_pause";
        return null;
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}

/// <summary>
/// 找大文件：扫描用户目录，列出最大的 N 个文件（默认 20），可直接打开所在文件夹。
/// B 级「电脑清理助手」的第一步：先看见，再决定删不删（本工具绝不删除）。
/// </summary>
public sealed class FindLargeFilesTool : QiangToolBase
{
    public FindLargeFilesTool(ToolServices s) : base(s) { }
    public override string Id => "file.find_large";
    public override string Name => "找出大文件";
    public override string Description => "扫描用户目录找出占空间最大的文件（默认前 20 个），不删除任何东西。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => true;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var top = Math.Clamp(r.GetParam("limit", 20), 1, 50);
        var root = r.GetParam("dir", "") is { Length: > 0 } d && Directory.Exists(d)
            ? d
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        progress?.Report(new ToolProgress { Message = $"正在扫描 {root} …" });
        var files = new List<(string Path, long Size)>();
        var sw = Stopwatch.StartNew();
        try
        {
            // 跳过重解析点（junction/符号链接）：否则「Local Settings→AppData」循环链接会把同一文件列 N 遍
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                RecurseSubdirectories = true,
            };
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (sw.ElapsedMilliseconds > 45_000) break; // 扫描上限 45s，够覆盖大部分目录
                try
                {
                    var len = f.Length;
                    if (files.Count < top * 3)
                    {
                        files.Add((f.FullName, len));
                    }
                    else if (len > files.Min(x => x.Size))
                    {
                        files.Remove(files.MinBy(x => x.Size));
                        files.Add((f.FullName, len));
                    }
                }
                catch { /* 文件消失 */ }
            }
        }
        catch (UnauthorizedAccessException) { /* 部分目录跳过 */ }
        catch (DirectoryNotFoundException) { }

        var topFiles = files.OrderByDescending(x => x.Size).Take(top).ToList();
        if (topFiles.Count == 0)
            return Task.FromResult(ToolResult.Fail($"在 {root} 没有扫描到文件（或权限不足）。"));

        var sb = new StringBuilder();
        double total = 0;
        for (int i = 0; i < topFiles.Count; i++)
        {
            total += topFiles[i].Size;
            sb.AppendLine($"{i + 1,2}. {Fmt(topFiles[i].Size)}  {topFiles[i].Path}");
        }
        return Task.FromResult(new ToolResult
        {
            Success = true,
            Message = $"{root} 下最大的 {topFiles.Count} 个文件（合计 {Fmt((long)total)}）：\n{sb}\n对我说「打开第 N 个文件的文件夹」即可定位（此功能只查看，不删除）。",
            OutputFiles = new List<string>(),
            Data = new()
            {
                ["count"] = topFiles.Count,
                ["totalBytes"] = (long)total,
                ["paths"] = topFiles.Select(x => x.Path).ToList(),
            },
        });
    }

    internal static string Fmt(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / 1073741824.0:F2} GB",
        >= 1L << 20 => $"{bytes / 1048576.0:F1} MB",
        >= 1L << 10 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };
}
