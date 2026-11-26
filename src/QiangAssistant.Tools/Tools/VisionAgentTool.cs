using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using QiangAssistant.Core;
using QiangAssistant.Tools.Media;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 视觉 Agent：多步顺序桌面任务（如「打开网易云音乐放邓紫棋的唯一」）。
/// 执行策略（快 → 慢）：
///   1. 确定性 App 捷径（网易云/QQ 音乐播放，无模型参与）；
///   2. Planner：一次观察 + 一次规划，确定性动作（open_app/hotkey/type/click_text…）本地连跑，
///      只有「必须看屏幕才能决定下一步」的 observe 占位处回到观察循环；
///   3. 观察循环：截图 + OCR 清单 → 文本模型决策（支持一次输出 2~5 个动作的批）→ 视觉模型兜底。
/// 动作后的等待是条件等待（画面稳定检测），不是固定 Sleep。
/// 防幻觉：finish 需屏幕 OCR 关键词验证；同坐标点击且画面无变化才判 stuck；open_app 有进程确认。
/// 风险 HIGH：执行前由 TaskExecutor 统一弹确认（并告知截图会上传视觉模型）。
/// </summary>
public sealed class VisionAgentTool : QiangToolBase
{
    private const int MaxSteps = 14;

    /// <summary>动作后等待画面变化的最长时间（ms）。超时兜底继续，不卡死。</summary>
    private const int ClickSettleMs = 2200;
    private const int HotkeySettleMs = 1400;
    private const int OpenUrlSettleMs = 3000;
    /// <summary>帧差阈值（0-255 平均通道差，96x54 采样）。超过=画面变化；低于=安静。</summary>
    private const double FrameChangeThreshold = 2.0;
    private const double FrameQuietThreshold = 1.0;

    public VisionAgentTool(ToolServices s) : base(s) { }
    public override string Id => "vision.agent";
    public override string Name => "顺序操作任务";
    public override string Description => "多步桌面任务：打开应用/网站并搜索、点击、播放（先规划再执行，截图会上传给决策模型）。";
    public override RiskLevel Risk => RiskLevel.High;
    public override bool CanExecute(ToolRequest r) => !string.IsNullOrWhiteSpace(r.UserText) || !string.IsNullOrWhiteSpace(r.GetParam<string?>("task", null));

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        // 确定性快速通道：已知应用的「搜索并播放」不依赖任何模型智能（可靠、秒级）
        var recipeResult = await TryPlayMusicRecipe(r, progress, ct);
        if (recipeResult is not null) return recipeResult;

        var agent = Services.Agent;
        var capture = Services.Capture;
        var input = Services.Input;
        if (agent is null || !agent.EnsureAlive())
            return ToolResult.Fail("视觉组件未能启动（已尝试自动拉起）。请重启强哥小秘后再试。");
        if (capture is null || input is null)
            return NeedPlatform("截图与输入服务");
        if (!Services.Settings.AllowUploadScreenshots)
            return ToolResult.Fail("视觉 Agent 需要把截图上传给视觉模型。当前设置禁止上传截图（设置 → 隐私与安全 → 允许把截图上传给视觉模型）。");

        var task = r.GetParam<string?>("task", null) ?? r.UserText ?? "";
        if (string.IsNullOrWhiteSpace(task))
            return ToolResult.Fail("缺少任务描述。");

        var screen = capture.GetVirtualScreenRect();
        var history = new List<Dictionary<string, object?>>();
        var stepLog = new List<string>();

        // ---- 阶段 1：Planner（一次观察 + 一次规划，确定性动作本地连跑） ----
        progress?.Report(new ToolProgress { Message = "制定执行计划…" });
        var planResult = await TryRunPlanAsync(task, capture, agent, input, screen, history, stepLog, progress, ct);
        if (planResult is not null) return planResult;

        // ---- 阶段 2：观察-决策-执行循环（每轮观察一次，可执行一批动作） ----
        var ctx = new StepCtx { Capture = capture, Agent = agent, Input = input, Screen = screen };
        for (int step = 1; step <= MaxSteps; step++)
        {
            ct.ThrowIfCancellationRequested();

            // ---- 无进展快速失败：最近 8 条里被拒动作 ≥4 个 → 决策器已陷入循环，立即止损 ----
            var rejected = history.TakeLast(8).Count(h =>
                h.GetValueOrDefault("action")?.ToString() is "click_rejected" or "repeat_rejected");
            if (rejected >= 4)
                return StepResult(stepLog, false,
                    "反复尝试同一批操作均未生效（界面没有响应），任务中止。请检查目标应用是否已打开，或把任务拆小一点再说一次。");

            progress?.Report(new ToolProgress { Message = $"第 {step}/{MaxSteps} 步：观察屏幕…" });

            var obs = ObserveOnce(capture, agent, screen);
            if (obs is null)
                return StepResult(stepLog, false, "截图失败，任务中止。");
            ctx.Obs = obs;

            // ---- 决策：本地 OCR 清单 + 文本模型（快、坐标精确）→ 失败/无文字时视觉模型兜底 ----
            progress?.Report(new ToolProgress { Message = $"第 {step}/{MaxSteps} 步：决策中（屏幕识别出 {obs.OcrList.Count} 个元素）…" });
            var ocrPayload = new Dictionary<string, object?>
            {
                ["task"] = task,
                ["ocr_items"] = obs.OcrLines,
                ["history"] = history,
                ["model"] = Services.Settings.LlmModel, // 决策器跟随主模型设置（可换 glm-4-plus 提升推理）
            };
            var resp = agent.Post("vision/ocr_step", ocrPayload, timeoutSec: 60);
            var mode = "ocr";

            if (resp is null || resp.ContainsKey("fallback"))
            {
                var reason = resp is null ? "ocr_step 无响应" : resp.TryGetValue("reason", out var rz) ? rz?.ToString() ?? "fallback" : "fallback";
                Services.Log.Warn($"OCR-first 回退视觉：OCR元素={obs.OcrList.Count}，原因={reason}");
                progress?.Report(new ToolProgress { Message = $"第 {step}/{MaxSteps} 步：视觉模型看屏幕…" });
                var visionPayload = new Dictionary<string, object?>
                {
                    ["task"] = task,
                    ["image_base64"] = Convert.ToBase64String(ShrinkForVision(obs.Png, maxW: 1280)),
                    ["history"] = history,
                    ["screen_w"] = obs.Region.Width,
                    ["screen_h"] = obs.Region.Height,
                    ["model"] = Services.Settings.VisionModel,
                };
                // 端点与密钥统一由 AgentClient 按设置带上（见 AgentClient.LlmEndpoints）
                resp = agent.Post("vision/step", visionPayload, timeoutSec: 120);
                mode = "vision";
            }

            if (resp is null)
                return StepResult(stepLog, false, "视觉组件调用失败（它未响应），任务中止。");
            if (resp.TryGetValue("error", out var err) && err is not null)
                return StepResult(stepLog, false, $"决策模型返回错误：{err}");

            var thought = resp.TryGetValue("thought", out var th) ? th?.ToString() ?? "" : "";
            Services.Log.Info($"[vision] step {step}: {mode} {thought[..Math.Min(60, thought.Length)]}");

            var actions = ExtractActions(resp);
            for (int ai = 0; ai < actions.Count; ai++)
            {
                var act = actions[ai];
                progress?.Report(new ToolProgress { Message =
                    $"第 {step}/{MaxSteps} 步：执行 {act.GetValueOrDefault("action", "?")}" + (actions.Count > 1 ? $"（批 {ai + 1}/{actions.Count}）" : "") });

                var (outcome, result) = await ExecuteActionCoreAsync(act, ctx, task, history, stepLog, ct, mode);
                if (outcome == ActOutcome.FinishAccepted) return result!;
                if (outcome == ActOutcome.Fail) return result!;
                // Done / FinishRejected → 继续下一个动作或下一轮观察
            }
        }

        return StepResult(stepLog, false, $"已达最大观察轮数（{MaxSteps} 轮）仍未完成，任务中止。可尝试把任务拆小一点再说一次。");
    }

    // ================= Planner =================

    /// <summary>
    /// 一次观察 + 一次规划：模型给出整段动作计划，确定性动作本地按顺序连跑；
    /// 遇 observe 占位（需要看屏幕才能继续）或 finish 被拒时返回 null，交给观察循环。
    /// 返回非 null 表示任务已在计划阶段结束（成功或失败）。
    /// </summary>
    private async Task<ToolResult?> TryRunPlanAsync(string task, IScreenCapture capture, IAgentApi agent,
        IInputService input, RectI screen, List<Dictionary<string, object?>> history,
        List<string> stepLog, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var obs = ObserveOnce(capture, agent, screen);
        if (obs is null) return null; // 无法观察 → 让常规循环处理

        var ctx = new StepCtx { Capture = capture, Agent = agent, Input = input, Screen = screen, Obs = obs };

        var payload = new Dictionary<string, object?>
        {
            ["task"] = task,
            ["ocr_items"] = obs.OcrLines,
            ["history"] = history,
            ["model"] = Services.Settings.LlmModel,
        };
        var resp = agent.Post("vision/plan", payload, timeoutSec: 60);
        if (resp is null || resp.ContainsKey("fallback") || resp.ContainsKey("error"))
        {
            var reason = resp is null ? "无响应" : resp.TryGetValue("reason", out var rz) ? rz?.ToString() : resp.TryGetValue("error", out var er) ? er?.ToString() : "";
            Services.Log.Warn($"Planner 降级常规循环：{reason}");
            return null;
        }
        var steps = ExtractPlanSteps(resp);
        if (steps.Count == 0) return null;

        var thought = resp.TryGetValue("thought", out var th) ? th?.ToString() ?? "" : "";
        stepLog.Add($"计划（{steps.Count} 步）：{thought}");
        Services.Log.Info($"[vision] plan: {steps.Count} 步 — {string.Join(" → ", steps.Select(s => s.GetValueOrDefault("action", "?")))}");

        foreach (var st in steps)
        {
            ct.ThrowIfCancellationRequested();
            var action = st.GetValueOrDefault("action", "")?.ToString() ?? "";
            if (action == "observe")
            {
                var purpose = st.GetValueOrDefault("purpose", "")?.ToString() ?? "";
                stepLog.Add($"计划暂停于观察点：{purpose}");
                history.Add(new() { ["action"] = "observe", ["result"] = purpose });
                return null; // 进入观察循环
            }
            progress?.Report(new ToolProgress { Message = $"执行计划：{action}" });
            var (outcome, result) = await ExecuteActionCoreAsync(st, ctx, task, history, stepLog, ct, "plan");
            if (outcome == ActOutcome.FinishAccepted) return result;
            if (outcome == ActOutcome.Fail) return result;
            if (outcome == ActOutcome.FinishRejected) return null; // finish 被拒 → 观察循环继续
        }
        // 计划执行完但没有 finish → 观察循环收尾（验证/补充操作）
        return null;
    }

    /// <summary>解析 plan 响应里的 steps 数组（带批上限与动作白名单，白名单在 Python 端已过滤，此处防御）。</summary>
    internal static List<Dictionary<string, object?>> ExtractPlanSteps(Dictionary<string, object?> resp)
    {
        var steps = new List<Dictionary<string, object?>>();
        if (resp.TryGetValue("steps", out var s) && s is JsonElement se && se.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in se.EnumerateArray())
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(el.GetRawText(), Json.Compact);
                if (d is not null && d.ContainsKey("action")) steps.Add(d);
            }
        }
        return steps.Take(8).ToList();
    }

    // ================= 观察 / 执行 =================

    private enum ActOutcome { Done, FinishAccepted, FinishRejected, Fail }

    /// <summary>一次观察：ROI 截图（前台窗口优先）+ 本地 OCR → 元素清单（编号带屏幕物理坐标）。</summary>
    internal sealed class Observation
    {
        public RectI Region { get; init; }
        public byte[] Png { get; init; } = Array.Empty<byte>();
        /// <summary>编号 → { x, y, text }（屏幕物理坐标）。</summary>
        public List<Dictionary<string, object?>> OcrList { get; init; } = new();
        /// <summary>发给决策器的清单（i/text/cx/cy）。</summary>
        public List<Dictionary<string, object?>> OcrLines { get; init; } = new();
    }

    private sealed class StepCtx
    {
        public required IScreenCapture Capture { get; init; }
        public required IAgentApi Agent { get; init; }
        public required IInputService Input { get; init; }
        public required RectI Screen { get; init; }
        public Observation Obs { get; set; } = null!;
        /// <summary>上次点击位置（stuck 判定用）。</summary>
        public (int X, int Y)? LastClickPos { get; set; }
        /// <summary>上次点击后稳定帧（stuck 判定用）。</summary>
        public byte[]? LastClickFrame { get; set; }
    }

    private Observation? ObserveOnce(IScreenCapture capture, IAgentApi agent, RectI screenFallback)
    {
        var region = GetOcrRegion(capture, screenFallback);
        byte[] png;
        try { png = capture.CaptureRegionPng(region); }
        catch (Exception ex) { Services.Log.Warn($"截图失败: {ex.Message}"); return null; }

        List<OcrItem>? items = null;
        try { items = agent.OcrRegion(png); } catch { }

        var ocrList = new List<Dictionary<string, object?>>();
        var ocrLines = new List<Dictionary<string, object?>>();
        int oi = 0;
        if (items is not null)
        {
            foreach (var it in items)
            {
                if (string.IsNullOrWhiteSpace(it.Text) || it.Confidence < 0.45) continue;
                var cx = it.Box.Length >= 8 ? region.X + (it.Box[0] + it.Box[2] + it.Box[4] + it.Box[6]) / 4 : region.X + region.Width / 2;
                var cy = it.Box.Length >= 8 ? region.Y + (it.Box[1] + it.Box[3] + it.Box[5] + it.Box[7]) / 4 : region.Y + region.Height / 2;
                if (cx < region.X || cx > region.Right || cy < region.Y || cy > region.Bottom) continue;
                ocrList.Add(new() { ["x"] = cx, ["y"] = cy, ["text"] = it.Text });
                ocrLines.Add(new() { ["i"] = oi, ["text"] = it.Text, ["cx"] = cx, ["cy"] = cy });
                oi++;
                if (oi >= 60) break;
            }
        }
        return new Observation { Region = region, Png = png, OcrList = ocrList, OcrLines = ocrLines };
    }

    /// <summary>OCR 区域：优先前台窗口矩形（更小 → OCR 更快更准、噪声更少），失败/过小时用全虚拟屏。</summary>
    private static RectI GetOcrRegion(IScreenCapture capture, RectI fallback)
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r) && r.Right - r.Left >= 420 && r.Bottom - r.Top >= 320)
            {
                var vs = capture.GetVirtualScreenRect();
                var x = Math.Max(r.Left, vs.X);
                var y = Math.Max(r.Top, vs.Y);
                var right = Math.Min(r.Right, vs.Right);
                var bottom = Math.Min(r.Bottom, vs.Bottom);
                if (right - x >= 400 && bottom - y >= 300)
                    return new RectI(x, y, right - x, bottom - y);
            }
        }
        catch { }
        return fallback;
    }

    /// <summary>
    /// 统一动作执行：坐标解析（OCR index / click_text 文字定位 / 归一化 point）、stuck 判定、
    /// 执行、条件等待。plan 模式的动作没有 index/point。
    /// </summary>
    private async Task<(ActOutcome Outcome, ToolResult? Result)> ExecuteActionCoreAsync(
        Dictionary<string, object?> act, StepCtx ctx, string task,
        List<Dictionary<string, object?>> history, List<string> stepLog, CancellationToken ct, string mode)
    {
        var action = act.GetValueOrDefault("action", "")?.ToString() ?? "";
        var text = act.GetValueOrDefault("text", "")?.ToString() ?? "";
        var key = act.GetValueOrDefault("key", "")?.ToString() ?? "";
        var app = act.GetValueOrDefault("app", "")?.ToString() ?? "";
        var url = act.GetValueOrDefault("url", "")?.ToString() ?? "";
        var direction = act.GetValueOrDefault("direction", "down")?.ToString() ?? "down";
        var ms = act.TryGetValue("ms", out var m) && int.TryParse(m?.ToString(), out var mv) ? Math.Clamp(mv, 200, 8000) : 2000;
        var obs = ctx.Obs;

        // ---- 坐标解析 ----
        int sx = 0, sy = 0;
        var index = act.TryGetValue("index", out var idxObj) && int.TryParse(idxObj?.ToString(), out var iv) ? iv : -1;
        if (index >= 0 && index < obs.OcrList.Count)
        {
            sx = Convert.ToInt32(obs.OcrList[index]["x"]);
            sy = Convert.ToInt32(obs.OcrList[index]["y"]);
        }
        else if (act.TryGetValue("point", out var ptObj) && ptObj is JsonElement pe && pe.ValueKind == JsonValueKind.Array)
        {
            var arr = pe.EnumerateArray().Select(e => (int)(e.TryGetDouble(out var d) ? d : 0)).ToArray();
            if (arr.Length == 2)
            {
                sx = obs.Region.X + Math.Clamp(arr[0], 0, 1000) * obs.Region.Width / 1000;
                sy = obs.Region.Y + Math.Clamp(arr[1], 0, 1000) * obs.Region.Height / 1000;
            }
        }

        string execResult = "ok";

        // ---- finish / fail（验证类动作） ----
        if (action == "finish")
        {
            var evidence = CheckFinishEvidence(task, ctx.Capture, ctx.Agent, stepLog);
            if (evidence is null)
            {
                stepLog.Add($"模型认为完成（{text}），但屏幕验证未通过 → 继续操作");
                history.Add(new() { ["action"] = "finish_rejected", ["result"] = "屏幕上未见任务相关结果，请继续操作" });
                return (ActOutcome.FinishRejected, null);
            }
            stepLog.Add($"完成：{text}（验证：屏幕出现「{evidence}」）");
            return (ActOutcome.FinishAccepted, StepResult(stepLog, true, string.IsNullOrWhiteSpace(text) ? "任务已完成。" : text));
        }
        if (action == "fail")
        {
            stepLog.Add($"失败：{text}");
            return (ActOutcome.Fail, StepResult(stepLog, false, $"视觉 Agent 判断无法完成：{text}"));
        }

        // ---- click_text：按 OCR 文字定位 ----
        if (action == "click_text")
        {
            var hit = FindTextTarget(obs.OcrList, text);
            if (hit is null)
            {
                execResult = $"清单中找不到「{text}」，跳过";
                stepLog.Add($"click_text「{text}」→ {execResult}");
                history.Add(new() { ["action"] = "click_text", ["text"] = text, ["result"] = execResult });
                return (ActOutcome.Done, null);
            }
            (sx, sy) = hit.Value;
        }

        // ---- 重复动作拦截：最近 8 条历史里同动作+同内容出现 ≥3 次 → 拒绝并反馈，防免费模型死循环 ----
        if (CountRecentRepeats(history, action, text, key, url) >= 3)
        {
            var what = text is { Length: > 0 } ? text : key is { Length: > 0 } ? key : url;
            execResult = "同一动作已重复多次仍未见效";
            stepLog.Add($"{action}「{what}」被拒：{execResult}，要求换策略");
            history.Add(new() { ["action"] = "repeat_rejected", ["of"] = action, ["result"] = execResult });
            return (ActOutcome.Done, null);
        }

        // ---- stuck 判定：同坐标点击（画面无变化 或 短窗口内重复过多）才拒绝 ----
        var isClick = action is "click" or "double_click" or "right_click" or "click_text";
        var repeatedClick = isClick && CountRecentClicksAt(history, sx, sy) >= 3;
        if (isClick && ctx.LastClickPos is { } lp && ctx.LastClickFrame is not null
            && Math.Abs(lp.X - sx) < 5 && Math.Abs(lp.Y - sy) < 5)
        {
            byte[] nowFrame;
            try { nowFrame = ctx.Capture.CaptureRegionPng(obs.Region); }
            catch { nowFrame = Array.Empty<byte>(); }
            if (nowFrame.Length == 0 || FrameDiff(nowFrame, ctx.LastClickFrame) < FrameQuietThreshold || repeatedClick)
            {
                execResult = repeatedClick ? "同坐标点击重复过多" : "同坐标且画面无变化，判定无效";
                stepLog.Add($"点击 ({sx},{sy}) 被拒：{execResult}，要求决策器换策略");
                history.Add(new() { ["action"] = "click_rejected", ["sx"] = sx, ["sy"] = sy, ["result"] = execResult });
                return (ActOutcome.Done, null);
            }
        }

        // ---- 执行 ----
        try
        {
            switch (action)
            {
                case "click":
                case "double_click":
                case "right_click":
                case "click_text":
                {
                    var before = ctx.Capture.CaptureRegionPng(obs.Region);
                    ctx.Input.Click(sx, sy, right: action == "right_click", doubleClick: action == "double_click");
                    var settled = await WaitUiSettleAsync(ctx.Capture, obs.Region, before, ClickSettleMs, ct);
                    ctx.LastClickPos = (sx, sy);
                    ctx.LastClickFrame = settled ?? before;
                    execResult = action == "click_text" ? $"clicked「{text}」({sx},{sy})" : $"({sx},{sy})";
                    break;
                }
                case "type":
                    ctx.Input.TypeText(text);
                    await Task.Delay(250, ct); // 输入本身界面变化小，短等即可
                    break;
                case "hotkey":
                {
                    var before = ctx.Capture.CaptureRegionPng(obs.Region);
                    ctx.Input.SendHotkey(string.IsNullOrWhiteSpace(key) ? "enter" : key);
                    await WaitUiSettleAsync(ctx.Capture, obs.Region, before, HotkeySettleMs, ct);
                    break;
                }
                case "scroll":
                    ctx.Input.Scroll(sx, sy, direction == "up" ? 360 : -360);
                    await Task.Delay(350, ct);
                    break;
                case "wait":
                    await Task.Delay(ms, ct);
                    execResult = $"wait {ms}ms";
                    break;
                case "open_app":
                {
                    var launch = new LaunchAppTool(Services);
                    var lr = await launch.ExecuteAsync(
                        new ToolRequest { ToolId = "win.launch_app", Parameters = new() { ["app"] = app } },
                        null, ct);
                    execResult = lr.Success ? "opened" : lr.Error ?? "launch failed";
                    if (lr.Success)
                    {
                        var procName = GuessProcessName(app);
                        var proc = await WaitForProcessWindowAsync(procName, ct); // 等主窗口出现
                        if (proc is not null)
                        {
                            ForceForeground(proc.MainWindowHandle, Services.Log); // 后台启动不会自动抢前台，输入前必须聚焦
                            await Task.Delay(400, ct);
                            GetWindowThreadProcessId(GetForegroundWindow(), out var forePid);
                            execResult = forePid == (uint)proc.Id
                                ? "opened (进程已确认并聚焦)"
                                : "opened (进程已确认，但焦点被其他窗口占用——后续输入可能落到别的窗口，建议决策器先 click 该应用窗口或提示用户)";
                        }
                        else
                        {
                            await Task.Delay(2500, ct);
                            var running = procName is not null && Process.GetProcessesByName(procName).Length > 0;
                            execResult = running ? "opened (进程已确认，窗口未找到)" : $"opened (未确认进程 {procName})";
                        }
                    }
                    else stepLog.Add($"open_app {app} 失败：{lr.Error}");
                    break;
                }
                case "open_url":
                {
                    if (ctx.Agent.Post("browser/open", new() { ["url"] = url }, 60) is null)
                        execResult = "open failed";
                    else
                    {
                        var before = ctx.Capture.CaptureRegionPng(obs.Region);
                        await WaitUiSettleAsync(ctx.Capture, obs.Region, before, OpenUrlSettleMs, ct);
                    }
                    break;
                }
                default:
                    execResult = $"未知动作 {action}";
                    break;
            }
        }
        catch (Exception ex)
        {
            execResult = $"执行异常: {ex.Message}";
            Services.Log.Warn($"[vision] 执行 {action} 失败: {ex.Message}");
        }

        stepLog.Add($"{action} {(action is "click" or "double_click" or "right_click" or "click_text" ? $"({sx},{sy}) " : "")}{text}{key}{app}{url} → {execResult}");
        history.Add(new Dictionary<string, object?>
        {
            ["action"] = action,
            ["index"] = index,
            ["sx"] = sx,
            ["sy"] = sy,
            ["text"] = text,
            ["key"] = key,
            ["app"] = app,
            ["url"] = url,
            ["result"] = execResult,
        });
        Services.Log.Debug($"[vision-dbg] mode={mode} action={action} idx={index} sx={sx} sy={sy} → {execResult}");
        return (ActOutcome.Done, null);
    }

    /// <summary>动作批提取：响应含 actions 数组时展开（上限 5），否则退回单动作。</summary>
    internal static List<Dictionary<string, object?>> ExtractActions(Dictionary<string, object?> resp)
    {
        var list = new List<Dictionary<string, object?>>();
        if (resp.TryGetValue("actions", out var acts) && acts is JsonElement ae && ae.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in ae.EnumerateArray())
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(el.GetRawText(), Json.Compact);
                if (d is not null && d.ContainsKey("action")) list.Add(d);
            }
            if (list.Count > 5) list = list.Take(5).ToList();
        }
        if (list.Count == 0) list.Add(resp);
        return list;
    }

    /// <summary>最近 8 条历史里，同动作且同内容（type 文字 / hotkey 键 / open_url 地址）出现的次数。</summary>
    private static int CountRecentRepeats(List<Dictionary<string, object?>> history, string action, string text, string key, string url)
    {
        int n = 0;
        foreach (var h in history.TakeLast(8))
        {
            if (!string.Equals(h.GetValueOrDefault("action")?.ToString(), action, StringComparison.OrdinalIgnoreCase)) continue;
            var same = action switch
            {
                "type" => string.Equals(h.GetValueOrDefault("text")?.ToString(), text, StringComparison.Ordinal),
                "hotkey" => string.Equals(h.GetValueOrDefault("key")?.ToString(), key, StringComparison.OrdinalIgnoreCase),
                "open_url" => string.Equals(h.GetValueOrDefault("url")?.ToString(), url, StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            if (same) n++;
        }
        return n;
    }

    /// <summary>最近 8 条历史里，click 类动作命中同一坐标（±5px）的次数。</summary>
    private static int CountRecentClicksAt(List<Dictionary<string, object?>> history, int x, int y)
    {
        int n = 0;
        foreach (var h in history.TakeLast(8))
        {
            if (h.GetValueOrDefault("action")?.ToString() is not ("click" or "double_click" or "right_click" or "click_text")) continue;
            if (h.TryGetValue("sx", out var sxv) && h.TryGetValue("sy", out var syv)
                && Math.Abs(Convert.ToInt32(sxv) - x) < 5 && Math.Abs(Convert.ToInt32(syv) - y) < 5)
                n++;
        }
        return n;
    }

    /// <summary>在 OCR 清单里按文字定位目标：优先相等，其次包含（忽略大小写）。</summary>
    internal static (int X, int Y)? FindTextTarget(List<Dictionary<string, object?>> ocrList, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        foreach (var it in ocrList)
            if (string.Equals(it["text"]?.ToString(), query.Trim(), StringComparison.OrdinalIgnoreCase))
                return (Convert.ToInt32(it["x"]), Convert.ToInt32(it["y"]));
        foreach (var it in ocrList)
            if (it["text"]?.ToString()?.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) == true)
                return (Convert.ToInt32(it["x"]), Convert.ToInt32(it["y"]));
        return null;
    }

    // ================= 条件等待（画面稳定检测） =================

    /// <summary>
    /// 等待界面响应：轮询截图，出现显著变化且随后安静即返回稳定帧；
    /// 无变化超过 ~0.7s 或超时则提前返回。代替固定 Sleep。
    /// </summary>
    private async Task<byte[]?> WaitUiSettleAsync(IScreenCapture capture, RectI region, byte[]? beforeFrame, int maxWaitMs, CancellationToken ct)
    {
        if (beforeFrame is null || beforeFrame.Length == 0)
        {
            await Task.Delay(400, ct);
            return null;
        }
        var sw = Stopwatch.StartNew();
        byte[]? last = null;
        var changed = false;
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            await Task.Delay(200, ct);
            byte[] now;
            try { now = capture.CaptureRegionPng(region); }
            catch { break; }
            if (FrameDiff(beforeFrame, now) >= FrameChangeThreshold) changed = true;
            if (last is not null && FrameDiff(last, now) < FrameQuietThreshold && (changed || sw.ElapsedMilliseconds >= 700))
                return now;
            last = now;
        }
        return last ?? beforeFrame;
    }

    /// <summary>两帧差异：PNG 解码后缩到 96x54，平均通道差（0-255）。</summary>
    internal static double FrameDiff(byte[]? a, byte[]? b)
    {
        if (a is null || b is null || a.Length == 0 || b.Length == 0) return 0;
        try
        {
            using var bmpA = SkiaSharp.SKBitmap.Decode(a);
            using var bmpB = SkiaSharp.SKBitmap.Decode(b);
            if (bmpA is null || bmpB is null) return 0;
            const int w = 96, h = 54;
            using var ra = bmpA.Resize(new SkiaSharp.SKImageInfo(w, h), SkiaSharp.SKFilterQuality.Medium);
            using var rb = bmpB.Resize(new SkiaSharp.SKImageInfo(w, h), SkiaSharp.SKFilterQuality.Medium);
            if (ra is null || rb is null) return 0;
            long total = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var pa = ra.GetPixel(x, y);
                    var pb = rb.GetPixel(x, y);
                    total += Math.Abs(pa.Red - pb.Red) + Math.Abs(pa.Green - pb.Green) + Math.Abs(pa.Blue - pb.Blue);
                }
            return total / (double)(w * h * 3);
        }
        catch { return 0; } // 解码失败按无变化处理（保守：不误杀点击）
    }

    // ================= 确定性捷径：音乐应用搜索播放 =================

    /// <summary>
    /// 确定性「搜索并播放」配方统一移到 NeteaseFlow.TryFullRecipeAsync（与 netmusic.* 工具共用同一实现）。
    /// 网易云/QQ 音乐的复合任务在规则路由命中后走此捷径，不依赖任何模型智能。
    /// </summary>
    private async Task<ToolResult?> TryPlayMusicRecipe(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var task = r.GetParam<string?>("task", null) ?? r.UserText ?? "";
        string procName, appAlias;
        if (task.Contains("网易云")) { procName = NeteaseFlow.ProcName; appAlias = NeteaseFlow.AppAlias; }
        else if (task.Contains("QQ音乐") || task.Contains("qq音乐")) { procName = "qqmusic"; appAlias = "QQ音乐"; }
        else return null;
        if (!System.Text.RegularExpressions.Regex.IsMatch(task, @"播放|放|搜")) return null;

        var agent = Services.Agent;
        var capture = Services.Capture;
        var input = Services.Input;
        if (agent is null || capture is null || input is null) return null;
        if (!agent.EnsureAlive()) return null;
        return await NeteaseFlow.TryFullRecipeAsync(Services, task, new List<string>(), progress, ct, appAlias, procName);
    }

    /// <summary>轮询等待进程主窗口出现（最多 ~6s）。找不到返回 null。</summary>
    private static async Task<Process?> WaitForProcessWindowAsync(string? procName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(procName)) return null;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 6000)
        {
            var proc = Process.GetProcessesByName(procName).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (proc is not null) return proc;
            await Task.Delay(300, ct);
        }
        return null;
    }

    /// <summary>把指定进程的主窗口带到前台。</summary>
    private void ActivateWindowOf(string procName)
    {
        try
        {
            var proc = Process.GetProcessesByName(procName).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (proc is not null) ForceForeground(proc.MainWindowHandle, Services.Log);
        }
        catch { }
    }

    /// <summary>前台窗口是否属于指定进程。</summary>
    private static bool IsForegroundProcess(string procName)
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var forePid);
            return Process.GetProcessesByName(procName).Any(p => p.Id == forePid);
        }
        catch { return false; }
    }

    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
    private static extern bool SetForegroundWindowNative(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Win32Rect rect);

    /// <summary>
    /// 强制把窗口带到前台：小秘/CLI 通常不是前台进程，直接 SetForegroundWindow 会被系统前台锁拒绝，
    /// 用 AttachThreadInput 技巧绕过（与 VoiceController 采集窗同一方案）。
    /// </summary>
    private static void ForceForeground(IntPtr hwnd, ILog? log = null)
    {
        try
        {
            var fore = GetForegroundWindow();
            if (fore == hwnd) return;
            var cur = GetCurrentThreadId();
            var foreThread = GetWindowThreadProcessId(fore, out _);
            _ = AttachThreadInput(foreThread, cur, true);
            _ = ShowWindow(hwnd, 5); // SW_SHOW
            _ = SetForegroundWindowNative(hwnd);
            _ = SetActiveWindow(hwnd);
            _ = AttachThreadInput(GetWindowThreadProcessId(GetForegroundWindow(), out _), cur, false);
        }
        catch (Exception ex)
        {
            log?.Warn($"ForceForeground 失败: {ex.Message}");
        }
    }

    // ================= 防幻觉验证 =================

    /// <summary>
    /// finish 客观验证：OCR **窗口底部 65%**（排除顶部搜索框/地址栏），任务关键词至少出现一个才算通过。
    /// 真实事故：搜索框里被打进任务原文，全屏 OCR 一扫「验证通过」——实际放的是别的歌（搜索框回声自证）。
    /// 返回命中关键词，null=未通过。
    /// </summary>
    private static string? CheckFinishEvidence(string task, IScreenCapture capture, IAgentApi agent, List<string> stepLog)
    {
        try
        {
            var keywords = ExtractKeywords(task);
            if (keywords.Count == 0) return "(无关键词，放行)";
            var full = GetForegroundWindowRect(capture) is { IsEmpty: false } win ? win : capture.GetVirtualScreenRect();
            // 只看底部 65%：搜索框/地址栏都在顶部，任务原文的回声污染不到这个区域
            var region = new RectI(full.X, full.Y + full.Height * 35 / 100, full.Width, full.Height * 65 / 100);
            var png = capture.CaptureRegionPng(region);
            var items = agent.OcrRegion(png);
            var screenText = items is null ? "" : string.Join(" ", items.Select(i => i.Text));
            foreach (var kw in keywords)
                if (screenText.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    return kw;
            return null;
        }
        catch (Exception ex)
        {
            stepLog.Add($"验证异常：{ex.Message}");
            return "(验证失败，放行)";
        }
    }

    /// <summary>前台窗口物理矩形（过小/失败返回空）。</summary>
    private static RectI GetForegroundWindowRect(IScreenCapture capture)
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r) && r.Right - r.Left > 400 && r.Bottom - r.Top > 300)
            {
                var vs = capture.GetVirtualScreenRect();
                return new RectI(
                    Math.Max(r.Left, vs.X), Math.Max(r.Top, vs.Y),
                    Math.Min(r.Right, vs.Right) - Math.Max(r.Left, vs.X),
                    Math.Min(r.Bottom, vs.Bottom) - Math.Max(r.Top, vs.Y));
            }
        }
        catch { }
        return default;
    }

    /// <summary>从任务提取关键词（连续中文段/英文词，去掉常见动词，取最长的三个）。</summary>
    private static List<string> ExtractKeywords(string task)
    {
        var stop = new[] { "打开", "启动", "播放", "放歌", "搜索", "然后", "接着", "帮我", "一下", "进行", "里面", "歌曲", "音乐" };
        return System.Text.RegularExpressions.Regex.Matches(task, "[一-龥]{2,}|[A-Za-z]{2,}")
            .Select(m => m.Value)
            .Where(w => !stop.Contains(w))
            .Distinct()
            .OrderByDescending(w => w.Length)
            .Take(3)
            .ToList();
    }

    /// <summary>应用名 → 进程名（用于 open_app 后确认）。</summary>
    private static string? GuessProcessName(string app)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["网易云音乐"] = "cloudmusic", ["网易云"] = "cloudmusic",
            ["记事本"] = "notepad", ["notepad"] = "notepad",
            ["微信"] = "wechat", ["weixin"] = "weixin",
            ["抖音"] = "douyin",
        };
        return map.TryGetValue(app, out var v) ? v
            : app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app.ToLowerInvariant();
    }

    /// <summary>PNG → JPEG（白底）并缩放到 maxW 宽，供视觉模型快速消费。</summary>
    private static byte[] ShrinkForVision(byte[] png, int maxW)
    {
        using var msIn = new MemoryStream(png);
        using var bmpIn = SkiaSharp.SKBitmap.Decode(msIn);
        if (bmpIn is null) return png;
        int w = bmpIn.Width, h = bmpIn.Height;
        if (w > maxW)
        {
            h = h * maxW / w;
            w = maxW;
        }
        using var scaled = w == bmpIn.Width ? bmpIn.Copy() : bmpIn.Resize(new SkiaSharp.SKImageInfo(w, h), SkiaSharp.SKFilterQuality.Medium);
        if (scaled is null) return png;
        using var img = SkiaSharp.SKImage.FromBitmap(scaled);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        using var ms = new MemoryStream();
        data.SaveTo(ms);
        return ms.ToArray();
    }

    private static ToolResult StepResult(List<string> log, bool success, string message)
    {
        var detail = string.Join("\n", log.Select((l, i) => $"{i + 1}. {l}"));
        return new ToolResult
        {
            Success = success,
            Message = message + (log.Count > 0 ? $"\n执行轨迹：\n{detail}" : ""),
            Error = success ? null : message,
            Data = new() { ["steps"] = log.Count },
        };
    }
}
