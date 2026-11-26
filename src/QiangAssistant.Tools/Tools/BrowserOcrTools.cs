using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

// ============================ 浏览器（经 Python Agent 的 Playwright） ============================

/// <summary>浏览器工具共用基座：能力来自 Playwright Chromium（由强哥小秘启动管理）。</summary>
public abstract class BrowserToolBase : QiangToolBase
{
    protected BrowserToolBase(ToolServices s) : base(s) { }

    protected IAgentApi? RequireAgent() =>
        Services.Agent is { } a && a.EnsureAlive() ? a : null;

    protected static ToolResult AgentNotRunning() =>
        ToolResult.Fail("AI 浏览器功能需要浏览器内核，本机没有安装；格式转换、图片、文档等其他功能不受影响。");

    protected Dictionary<string, object?> ElementPayload(TargetContext? target)
    {
        var p = new Dictionary<string, object?>();
        if (target is null) return p;
        p["selector"] = target.DomAttributes.GetValueOrDefault("selector");
        p["tag"] = target.DomTag;
        p["text"] = target.DomText;
        p["imageUrl"] = target.ImageUrl;
        p["videoUrl"] = target.VideoUrl;
        p["href"] = target.DomAttributes.GetValueOrDefault("href");
        return p;
    }
}

public sealed class OpenUrlTool : BrowserToolBase
{
    public OpenUrlTool(ToolServices s) : base(s) { }
    public override string Id => "browser.open_url";
    public override string Name => "打开网页";
    public override string Description => "在小秘的 AI 浏览器（Playwright Chromium）中打开 URL 或新建标签页。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("url", null) is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = RequireAgent();
        if (agent is null) return Task.FromResult(AgentNotRunning());
        var url = r.GetParam("url", "")!;
        if (url == "about:blank") url = "https://www.baidu.com"; // 空白页没有意义，打开有内容的起始页
        var resp = agent.Post("/browser/open", new() { ["url"] = url }, 60);
        if (resp is null) return Task.FromResult(ToolResult.Fail("浏览器 Agent 调用失败（服务未启动或超时）。"));
        if (resp.TryGetValue("error", out var e) && e is not null) return Task.FromResult(ToolResult.Fail($"打开网页失败：{e}"));
        var title = resp.TryGetValue("title", out var t) ? t?.ToString() : "";
        return Task.FromResult(ToolResult.Ok(string.IsNullOrEmpty(title) ? "已在 AI 浏览器打开。" : $"已在 AI 浏览器打开「{title}」。"));
    }
}

public sealed class ClickDomTool : BrowserToolBase
{
    public ClickDomTool(ToolServices s) : base(s) { }
    public override string Id => "browser.click_dom";
    public override string Name => "点击网页元素";
    public override string Description => "通过 DOM（Playwright）点击元素，不用屏幕坐标。";
    public override RiskLevel Risk => RiskLevel.Medium;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("selector", null) is not null || r.Targets.Count > 0;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = RequireAgent();
        if (agent is null) return Task.FromResult(AgentNotRunning());
        var payload = ElementPayload(r.Targets.Count > 0 ? r.Targets[0] : null);
        if (r.GetParam<string?>("selector", null) is { } sel) payload["selector"] = sel;
        if (r.GetParam<string?>("text", null) is { } text) payload["text"] = text;
        if (r.GetParam<string?>("url", null) is { } url) payload["url"] = url;

        var resp = agent.Post("/browser/click", payload, 60);
        if (resp is null) return Task.FromResult(ToolResult.Fail("浏览器 Agent 调用失败。"));
        if (resp.TryGetValue("error", out var e) && e is not null) return Task.FromResult(ToolResult.Fail($"点击失败：{e}"));
        return Task.FromResult(ToolResult.Ok("已通过 DOM 点击目标元素。"));
    }
}

public sealed class InputDomTool : BrowserToolBase
{
    public InputDomTool(ToolServices s) : base(s) { }
    public override string Id => "browser.input_dom";
    public override string Name => "网页输入";
    public override string Description => "通过 DOM（Playwright）向输入框写入文字。";
    public override RiskLevel Risk => RiskLevel.Medium;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("text", null) is not null;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = RequireAgent();
        if (agent is null) return Task.FromResult(AgentNotRunning());
        var payload = ElementPayload(r.Targets.Count > 0 ? r.Targets[0] : null);
        payload["value"] = r.GetParam("text", "")!;
        if (r.GetParam<string?>("selector", null) is { } sel) payload["selector"] = sel;
        var resp = agent.Post("/browser/input", payload, 60);
        if (resp is null) return Task.FromResult(ToolResult.Fail("浏览器 Agent 调用失败。"));
        if (resp.TryGetValue("error", out var e) && e is not null) return Task.FromResult(ToolResult.Fail($"输入失败：{e}"));
        return Task.FromResult(ToolResult.Ok("已在网页输入框写入文字。"));
    }
}

public sealed class ExtractPageTextTool : BrowserToolBase
{
    public ExtractPageTextTool(ToolServices s) : base(s) { }
    public override string Id => "browser.extract_text";
    public override string Name => "读取页面正文";
    public override string Description => "提取当前页面正文文本。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = RequireAgent();
        if (agent is null) return Task.FromResult(AgentNotRunning());
        var resp = agent.Post("/browser/extract_text", new(), 60);
        if (resp is null) return Task.FromResult(ToolResult.Fail("浏览器 Agent 调用失败。"));
        if (resp.TryGetValue("error", out var e) && e is not null) return Task.FromResult(ToolResult.Fail($"读取页面失败：{e}"));
        var text = resp.TryGetValue("text", out var t) ? t?.ToString() ?? "" : "";
        var preview = text.Length > 500 ? text[..500] + "…" : text;
        return Task.FromResult(ToolResult.Ok($"页面正文（前 500 字）：\n{preview}", data: new() { ["text"] = text }));
    }
}

public sealed class FindImagesTool : BrowserToolBase
{
    public FindImagesTool(ToolServices s) : base(s) { }
    public override string Id => "browser.find_images";
    public override string Name => "查找页面图片";
    public override string Description => "列出页面上的图片（src/尺寸/alt）。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = RequireAgent();
        if (agent is null) return Task.FromResult(AgentNotRunning());
        var resp = agent.Post("/browser/find_images", new() { ["limit"] = r.GetParam("limit", 50) }, 60);
        if (resp is null) return Task.FromResult(ToolResult.Fail("浏览器 Agent 调用失败。"));
        if (resp.TryGetValue("error", out var e) && e is not null) return Task.FromResult(ToolResult.Fail($"查找图片失败：{e}"));
        if (resp.TryGetValue("items", out var itemsObj) && itemsObj is System.Text.Json.JsonElement je && je.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var lines = new List<string>();
            foreach (var it in je.EnumerateArray())
            {
                var src = it.TryGetProperty("currentSrc", out var cs) && cs.ValueKind == System.Text.Json.JsonValueKind.String ? cs.GetString() :
                          it.TryGetProperty("src", out var s2) ? s2.GetString() : "";
                var w = it.TryGetProperty("width", out var wv) ? wv.GetInt32() : 0;
                var h = it.TryGetProperty("height", out var hv) ? hv.GetInt32() : 0;
                lines.Add($"[{w}x{h}] {src}");
            }
            return Task.FromResult(ToolResult.Ok($"找到 {lines.Count} 张图片。", data: new() { ["items"] = lines }));
        }
        return Task.FromResult(ToolResult.Ok("已执行查找（未解析到图片列表）。"));
    }
}

public sealed class DownloadImageTool : BrowserToolBase
{
    public DownloadImageTool(ToolServices s) : base(s) { }
    public override string Id => "browser.download_image";
    public override string Name => "下载图片";
    public override string Description => "把「小秘 AI 浏览器」里选中的网页图片下载到 下载/QiangAssistant（用户自己的浏览器不支持直接抓取）。";
    public override RiskLevel Risk => RiskLevel.Low;

    private static TargetContext? ValidTarget(ToolRequest r) =>
        r.Targets.FirstOrDefault(t => t.TargetType == TargetType.BrowserElement &&
            (!string.IsNullOrEmpty(t.ImageUrl) || !string.IsNullOrEmpty(t.DomAttributes.GetValueOrDefault("selector"))));

    public override bool CanExecute(ToolRequest r) => true; // 恒真：让 ExecuteAsync 里的友好引导文案（而非笼统的"目标类型不适合"）到达用户

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = RequireAgent();
        if (agent is null) return Task.FromResult(AgentNotRunning());

        var target = ValidTarget(r);
        if (target is null)
        {
            // 明确拒绝：不假装能下载（防止 LLM 幻觉 URL 或对用户自己的浏览器乱试）
            return Task.FromResult(ToolResult.Fail(
                "下载网页图片需要在「小秘 AI 浏览器」中操作：右键小秘 → 打开 AI 浏览器 → 打开该网页 → 用叶片选中图片 → 下载这张图片。" +
                "你自己的 Chrome/Edge 第一版无法直接读取网页内容（不做注入），这是有意的能力边界。"));
        }
        var url = target.ImageUrl;

        var payload = ElementPayload(target);
        payload["url"] = url;
        var resp = agent.Post("/browser/download_image", payload, 180);
        if (resp is null) return Task.FromResult(ToolResult.Fail("浏览器 Agent 调用失败。"));
        if (resp.TryGetValue("error", out var e) && e is not null) return Task.FromResult(ToolResult.Fail($"下载图片失败：{e}"));
        var path = resp.TryGetValue("path", out var p) ? p?.ToString() : null;
        return Task.FromResult(path is null ? ToolResult.Fail("下载未返回文件路径。") : ToolResult.Ok("图片已下载。", [path]));
    }
}

public sealed class DownloadPublicResourceTool : BrowserToolBase
{
    public DownloadPublicResourceTool(ToolServices s) : base(s) { }
    public override string Id => "browser.download_resource";
    public override string Name => "下载公开资源";
    public override string Description => "下载页面上公开可访问的文件/视频资源（不绕过登录、付费墙或 DRM）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => r.GetParam<string?>("url", null) is not null || r.Targets.Any(t => !string.IsNullOrEmpty(t.VideoUrl));

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = RequireAgent();
        if (agent is null) return Task.FromResult(AgentNotRunning());
        var target = r.Targets.FirstOrDefault(t => !string.IsNullOrEmpty(t.VideoUrl));
        var url = r.GetParam<string?>("url", null) ?? target?.VideoUrl;
        if (string.IsNullOrEmpty(url)) return Task.FromResult(ToolResult.Fail("没有可下载的资源地址。"));

        var payload = ElementPayload(target);
        payload["url"] = url;
        var resp = agent.Post("/browser/download_resource", payload, 600);
        if (resp is null) return Task.FromResult(ToolResult.Fail("浏览器 Agent 调用失败。"));
        if (resp.TryGetValue("error", out var e) && e is not null) return Task.FromResult(ToolResult.Fail($"下载失败：{e}"));
        var path = resp.TryGetValue("path", out var p) ? p?.ToString() : null;
        return Task.FromResult(path is null ? ToolResult.Fail("下载未返回文件路径。") : ToolResult.Ok("资源已下载。", [path]));
    }
}

// ============================ OCR（本地 RapidOCR） ============================

public abstract class OcrToolBase : QiangToolBase
{
    protected OcrToolBase(ToolServices s) : base(s) { }

    protected ToolResult RunOcr(TargetContext? target, RectI fallbackRect, string label)
    {
        var cap = Services.Capture;
        var agent = Services.Agent;
        if (cap is null) return NeedPlatform("屏幕截图服务");
        if (agent is null || !agent.IsAlive())
            return ToolResult.Fail("OCR 需要内置识别组件。请重启强哥小秘后再试。");

        var rect = target?.ScreenRect.IsEmpty == false ? target!.ScreenRect : fallbackRect;
        byte[] png;
        try { png = cap.CaptureRegionPng(rect); }
        catch (Exception ex) { return ToolResult.Fail($"截图失败：{ex.Message}"); }

        List<OcrItem>? items;
        try { items = agent.OcrRegion(png); }
        catch (Exception ex) { return ToolResult.Fail($"OCR 调用失败：{ex.Message}"); }

        if (items is null)
            return ToolResult.Fail("OCR 未返回结果：RapidOCR 可能未安装。请在 agent 目录执行 pip install rapidocr_onnxruntime。");

        var text = string.Join("\n", items.Select(i => i.Text));
        if (string.IsNullOrWhiteSpace(text))
            return ToolResult.Ok($"{label}没有识别到文字。");
        var preview = text.Length > 800 ? text[..800] + "…" : text;
        return ToolResult.Ok($"{label}识别到 {items.Count} 段文字：\n{preview}", data: new() { ["text"] = text, ["items"] = items.Count });
    }
}

public sealed class ReadRegionTextTool : OcrToolBase
{
    public ReadRegionTextTool(ToolServices s) : base(s) { }
    public override string Id => "ocr.read_region_text";
    public override string Name => "读取屏幕文字";
    public override string Description => "截取目标区域 → 本地 RapidOCR → 返回文字。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var target = r.Targets.Count > 0 ? r.Targets[0] : null;
        var rect = target?.ScreenRect ?? new RectI(0, 0, 800, 500);
        var w = r.GetParam<int?>("width", null); var h = r.GetParam<int?>("height", null);
        if (target is null && w is int && h is int) rect = new RectI(0, 0, w.Value, h.Value);
        progress?.Report(new ToolProgress { Message = "正在识别屏幕（本地 OCR）…" });
        return Task.FromResult(RunOcr(target, rect, "该区域"));
    }
}

public sealed class ReadWindowTextTool : OcrToolBase
{
    public ReadWindowTextTool(ToolServices s) : base(s) { }
    public override string Id => "ocr.read_window_text";
    public override string Name => "读取窗口文字";
    public override string Description => "截取目标窗口 → 本地 RapidOCR → 返回文字。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var target = r.Targets.Count > 0 ? r.Targets[0] : null;
        var cap = Services.Capture;
        if (cap is null) return Task.FromResult(NeedPlatform("屏幕截图服务"));
        var rect = target?.Hwnd is > 0 ? cap.GetWindowRect(target.Hwnd) : new RectI(0, 0, 800, 600);
        progress?.Report(new ToolProgress { Message = "正在识别窗口（本地 OCR）…" });
        return Task.FromResult(RunOcr(target, rect, "该窗口"));
    }
}
