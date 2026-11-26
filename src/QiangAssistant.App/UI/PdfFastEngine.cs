using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;
using QiangAssistant.Core;

namespace QiangAssistant.App.UI;

/// <summary>
/// PDF 极速工具的后台执行器。在屏幕外的隐藏 WebView2 里加载项目自带的本地 HTML 引擎
/// （pdf.js 分析版面 + pdf-lib 重组 + 浏览器图像编码），把小秘拖进来的文件直接排进队列、
/// 自动执行、结果写回源文件旁的 _小秘 目录。全程本地运算，不启动 Python agent，
/// 用户侧只看到「选功能 → 出成品」，没有需要二次点击的界面。
/// </summary>
internal sealed class PdfFastEngine : IDisposable
{
    private readonly Window _host;
    private readonly WebView2 _web;
    private readonly ILog _log;

    // 桥接：同时挂标准 message 与 WebView2 专用通道，接收宿主送入的文件；
    // qiangQueueCount 让宿主知道文件是否已进引擎队列。
    private const string Bridge = @"
window.qiangInjectPdf = function (d) {
  try {
    var bin = atob(d.b64), arr = new Uint8Array(bin.length);
    for (var i = 0; i < bin.length; i++) arr[i] = bin.charCodeAt(i);
    var f = new File([arr], d.name, { type: 'application/pdf' });
    var target = (window.__app && typeof window.__app.addFiles === 'function')
      ? window.__app.addFiles : (typeof addFiles === 'function' ? addFiles : null);
    if (target) { target([f]); return 'ok'; }
    return 'no-addFiles';
  } catch (e) { return 'err:' + e.message; }
};
function qiangOnHostMessage(e) {
  var d = e.data;
  if (typeof d === 'string') { try { d = JSON.parse(d); } catch (_) {} }
  if (d && d.__qiangPdf) window.qiangInjectPdf(d);
}
window.addEventListener('message', qiangOnHostMessage);
if (window.chrome && window.chrome.webview && typeof window.chrome.webview.addEventListener === 'function')
  window.chrome.webview.addEventListener('message', qiangOnHostMessage);
window.qiangQueueCount = function () {
  try {
    if (window.__app && typeof window.__app.pool === 'function') return window.__app.pool().length;
    if (typeof jobs !== 'undefined' && jobs && jobs.length !== undefined) return jobs.length;
  } catch (e) {}
  return -1;
};
";

    private PdfFastEngine(ILog log)
    {
        _log = log;
        _web = new WebView2();
        // 屏幕外的真实窗口：WebView2 需要有效 HWND 才能初始化，放到 -32000 用户看不到。
        // ShowActivated=false 避免抢走当前窗口焦点。
        _host = new Window
        {
            Width = 240,
            Height = 160,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            Content = _web,
        };
    }

    /// <summary>供工具线程调用；实际 WebView2 操作由 App 在 UI 线程 Dispatcher 上驱动。</summary>
    public static async Task<ToolResult> RunAsync(
        string feature, IReadOnlyList<string> files, string? password,
        IProgress<ToolProgress>? progress, CancellationToken ct, ILog log)
    {
        var engine = new PdfFastEngine(log);
        try { return await engine.RunCoreAsync(feature, files, password, progress, ct).ConfigureAwait(true); }
        finally { engine.Dispose(); }
    }

    private async Task<ToolResult> RunCoreAsync(
        string feature, IReadOnlyList<string> files, string? password,
        IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var label = feature switch
        {
            "watermark" => "去水印",
            "compress" => "压缩",
            "stretch" => "拉伸铺满",
            "unlock" => "解除密码",
            _ => "处理",
        };
        var suffix = label;
        var page = feature == "unlock" ? "pdftools.html" : "watermark.html";
        var html = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "pdf-toolbox", page);
        if (!File.Exists(html))
            return ToolResult.Fail($"找不到内置 PDF 引擎（{page}）");

        try
        {
            _host.Show();
            progress?.Report(new ToolProgress { Percent = 5, Message = "正在启动本地 PDF 引擎…" });

            var nav = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _web.NavigationCompleted += (_, e) => { if (e.IsSuccess) nav.TrySetResult(true); };
            await _web.EnsureCoreWebView2Async();

            _web.CoreWebView2.Navigate(new Uri(html).AbsoluteUri);
            await nav.Task;

            progress?.Report(new ToolProgress { Percent = 15, Message = "正在装载文件…" });
            await EvalAsync(Bridge);

            if (feature == "unlock")
            {
                await EvalAsync("if (window.__app && typeof window.__app.selectTool === 'function') window.__app.selectTool('unlock');");
                if (!string.IsNullOrWhiteSpace(password))
                {
                    var pw = JsonSerializer.Serialize(password);
                    await EvalAsync($"var p=document.querySelector('#unlockPassword'); if(p) p.value={pw};");
                }
            }
            else
            {
                var mode = feature switch { "watermark" => "wm", "compress" => "c", _ => "wmc" };
                await EvalAsync($"document.querySelector('#modeChips button[data-v=\"{mode}\"]')?.click();");
            }

            // 送文件：用宿主消息通道传 base64，避开超长脚本字符串限制
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                var payload = JsonSerializer.Serialize(new
                {
                    __qiangPdf = true,
                    name = Path.GetFileName(f),
                    b64 = Convert.ToBase64String(File.ReadAllBytes(f)),
                });
                _web.CoreWebView2.PostWebMessageAsJson(payload);
                await Task.Delay(150, ct);
            }
            await WaitForAsync($"window.qiangQueueCount() === {files.Count}", 30000, ct);

            progress?.Report(new ToolProgress { Percent = 30, Message = $"正在{label}（共 {files.Count} 个文件）…" });
            await EvalAsync(feature == "unlock"
                ? "document.querySelector('#runUnlock')?.click();"
                : "document.querySelector('#runBtn')?.click();");

            // 引擎内部有并发处理，给足超时（大扫描件可能数十秒）
            var doneExpr = feature == "unlock"
                ? $"window.__app.results().length >= {files.Count}"
                : $"(function(){{if(typeof jobs==='undefined'||jobs.length<{files.Count})return false;return jobs.slice(0,{files.Count}).every(function(j){{return ['done','clean','err'].indexOf(j.status)>=0;}});}})()";
            await WaitForAsync(doneExpr, 600000, ct);

            progress?.Report(new ToolProgress { Percent = 85, Message = "正在写出成品…" });

            var outputs = new List<string>();
            var notes = new List<string>();
            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                byte[] bytes;
                string note = "";
                if (feature == "unlock")
                {
                    var ok = await EvalAsync($"(function(){{var r=window.__app.results()[{i}];return r?!!r.ok:false;}})()") == "true";
                    if (!ok)
                    {
                        var err = await EvalAsync($"(function(){{var r=window.__app.results()[{i}];return r?(r.error||'未知错误'):'无结果';}})()");
                        notes.Add($"{Path.GetFileName(files[i])}：{err}");
                        continue;
                    }
                    bytes = await GetBlobBytesAsync($"window.__app.results()[{i}].blob");
                }
                else
                {
                    var status = await EvalAsync($"(function(){{var j=jobs[{i}];return j?j.status:'err';}})()");
                    var sub = await EvalAsync($"(function(){{var j=jobs[{i}];return j?(j.sub||''):'';}})()");
                    if (status == "clean")
                    {
                        // 引擎判定无水印、保持原样：直接复制一份带后缀的成品，保证用户有明确产物
                        bytes = File.ReadAllBytes(files[i]);
                        note = "未发现水印，已原样另存";
                    }
                    else if (status == "err")
                    {
                        notes.Add($"{Path.GetFileName(files[i])}：{sub}");
                        continue;
                    }
                    else
                    {
                        bytes = await GetBlobBytesAsync($"jobs[{i}].outBlob");
                        if (!string.IsNullOrWhiteSpace(sub)) note = sub;
                    }
                }

                var outPath = OutputPlanner.EnsureFile(files[i], "pdf", out _, suffix);
                File.WriteAllBytes(outPath, bytes);
                outputs.Add(outPath);
                if (!string.IsNullOrWhiteSpace(note)) notes.Add($"{Path.GetFileName(outPath)}：{note}");
            }

            progress?.Report(new ToolProgress { Percent = 100, Message = "完成" });
            if (outputs.Count == 0)
                return ToolResult.Fail("引擎未能产出文件：" + string.Join("；", notes));

            var head = $"{label}完成，共 {outputs.Count} 个成品，已存入源文件旁的「_小秘」文件夹。";
            if (notes.Count > 0) head += " " + string.Join("；", notes);
            return ToolResult.Ok(head, outputs);
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Fail("已取消");
        }
        catch (Exception ex)
        {
            _log.Error($"PDF {label}后台执行失败", ex);
            return ToolResult.Fail($"PDF {label}失败：{ex.Message}");
        }
    }

    /// <summary>ExecuteScriptAsync 返回的是 JSON 编码结果，字符串需先反序列化。</summary>
    private async Task<string> EvalAsync(string script)
    {
        var json = await _web.ExecuteScriptAsync(script);
        if (string.IsNullOrEmpty(json) || json == "null") return "";
        try { return JsonSerializer.Deserialize<string>(json) ?? json; }
        catch { return json; }
    }

    /// <summary>
    /// 把页面里的 Blob 取回。不能一次把整份 base64 作为 ExecuteScriptAsync 返回值：
    /// WebView2 对超长返回会做转义/截断，反序列化后不再是合法 Base64。
    /// 改成先在页面内转成字节数组、按块存到 window，C# 逐块读取再拼接。
    /// </summary>
    private async Task<byte[]> GetBlobBytesAsync(string blobExpr)
    {
        // 先在页面内把 Blob 一次性转成完整 base64（这段拼接逻辑已在 Playwright 实跑通过）。
        // ExecuteScriptAsync 会自动等待它返回的 Promise；不取返回值，只让副作用（写入 window）落地。
        await _web.ExecuteScriptAsync("window.__qiangB64='';(async()=>{const b=await (" + blobExpr + ").arrayBuffer();" +
                     "const u=new Uint8Array(b);let s='';" +
                     "for(let i=0;i<u.length;i+=8192)s+=String.fromCharCode.apply(null,u.subarray(i,i+8192));" +
                     "window.__qiangB64=btoa(s);})()");
        // 再等 Promise 真正写完（b64 非空代表就绪；空 PDF 至少有文件头，不会是空串）
        await WaitForAsync("typeof window.__qiangB64 === 'string' && window.__qiangB64.length > 0", 120000, CancellationToken.None);
        var lenJson = await _web.ExecuteScriptAsync("window.__qiangB64.length");
        var total = int.Parse(lenJson.Trim('"'));
        using var ms = new MemoryStream();
        const int step = 60000; // 每块 base64 字符数，必须是 4 的倍数
        for (var i = 0; i < total; i += step)
        {
            var chunk = await EvalAsync($"window.__qiangB64.substr({i},{step})");
            var bytes = Convert.FromBase64String(chunk);
            ms.Write(bytes, 0, bytes.Length);
        }
        await _web.ExecuteScriptAsync("window.__qiangB64='';");
        return ms.ToArray();
    }

    private async Task WaitForAsync(string condition, int timeoutMs, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var ok = await _web.ExecuteScriptAsync("(function(){try{return !!(" + condition + ");}catch(e){return false;}})()");
            if (ok == "true") return;
            await Task.Delay(300, ct);
        }
        throw new TimeoutException("PDF 引擎处理超时，请重试或减少同时处理的文件数");
    }

    public void Dispose()
    {
        try { if (_host.IsLoaded) _host.Close(); } catch { }
    }
}
