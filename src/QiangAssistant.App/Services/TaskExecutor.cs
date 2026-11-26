using System.IO;
using QiangAssistant.Core;

namespace QiangAssistant.App.Services;

/// <summary>
/// 任务执行管线：意图解析（LLM 优先/规则兜底）→ 安全确认 → 执行 → 验证 → 结果/历史。
/// UI 不直接调用工具；所有能力经过 ToolRegistry。
/// </summary>
public sealed class TaskExecutor
{
    private readonly ToolRegistry _registry;
    private readonly TaskRouter _router;
    private readonly BallController _ui;
    private readonly TaskHistoryStore _history;
    private readonly UsageStore _usage;
    private readonly IAgentApi _agent;
    private readonly AppSettings _settings;
    private readonly ILog _log;
    private readonly FileCapabilityCatalog _capabilities;
    /// <summary>进行中的录屏起点。历史上「开始录屏 / 停止录屏」各写一行，产出物却是同一个文件，
    /// 用户只看历史根本分不清哪次录了多久；这里记住起点，等停止时合并成一行「录屏」。</summary>
    private DateTime? _recordingStartedAt;

    /// <summary>执行闸门：一次只跑一个任务，后来的排队等（原来是直接拒绝「小秘正在忙」，连着派几个活就得来回点几遍）。</summary>
    private static readonly System.Threading.SemaphoreSlim _gate = new(1, 1);
    private int _queued;

    /// <summary>最近一次任务（用户原话 + 工具）。纠错重路由（「不对，我是说…」）要靠它带上下文。</summary>
    private (string Text, string ToolId, DateTime At)? _lastTask;
    private static readonly System.Text.RegularExpressions.Regex CorrectionRegex =
        new(@"不对|不是这|不是那|重新来|重新理解|说错了|弄错了|理解错|我要的是|应该是", System.Text.RegularExpressions.RegexOptions.Compiled);

    public TaskExecutor(ToolRegistry registry, TaskRouter router, BallController ui,
        TaskHistoryStore history, UsageStore usage, IAgentApi agent, AppSettings settings, ILog log,
        FileCapabilityCatalog capabilities)
    {
        _registry = registry;
        _router = router;
        _ui = ui;
        _history = history;
        _usage = usage;
        _agent = agent;
        _settings = settings;
        _log = log;
        _capabilities = capabilities;
    }

    /// <summary>自然语言指令入口（命令面板 / 语音 / 叶片选中后）。</summary>
    public async Task RunTextCommandAsync(string text, TargetContext? target = null, List<string>? files = null)
    {
        var targets = target is null ? new List<TargetContext>() : new List<TargetContext> { target };
        files ??= new List<string>();
        if (!await AcquireAsync()) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            _ui.SetStatus(BallState.Thinking);
            _ui.ShowInfo("思考中…", 1500);

            var intent = TryParseIntent(text, targets, files);
            if (intent is null)
            {
                _ui.SetStatus(BallState.Failed);
                _ui.ShowInfo(files.Count > 0
                    ? "请选择想对该文件做的事，或换一句描述。"
                    : "我还没理解这个指令。试试「压缩视频到 50M」「读取这里的文字」等。", 4200);
                Record(text, targets, "(未解析)", false, "指令未能解析为工具", sw.ElapsedMilliseconds, new());
                return;
            }

            await ExecuteIntentAsync(intent, targets, files, text);
        }
        catch (Exception ex)
        {
            _log.Error("任务执行异常", ex);
            _ui.SetStatus(BallState.Failed);
            _ui.ShowInfo($"执行出错：{ex.Message}", 5000);
            Record(text, targets, "(异常)", false, ex.Message, sw.ElapsedMilliseconds, new());
        }
        finally
        {
            _gate.Release();
            _ui.SetStatus(BallState.Idle);
        }
    }

    /// <summary>菜单直选工具入口（文件菜单 / 快捷功能 / 建议按钮）。</summary>
    public async Task RunToolDirectAsync(string toolId, List<TargetContext> targets,
        Dictionary<string, object?>? parameters = null, string? say = null, string? userText = null)
    {
        if (!await AcquireAsync()) return;
        try
        {
            var intent = new ParsedIntent { ToolId = toolId, Parameters = parameters ?? new(), Say = say ?? "", Source = "menu" };
            await ExecuteIntentAsync(intent, targets, new List<string>(), userText ?? toolId);
        }
        finally
        {
            _gate.Release();
            _ui.SetStatus(BallState.Idle);
        }
    }

    /// <summary>
    /// 排队拿执行权：并发来多条指令时不再直接拒绝，而是排队依次执行（最多等 3 分钟）。
    /// 原来的「小秘正在忙，等当前任务完成哦」连点几次就烦一次——用户连着派活的场景才是常态。
    /// </summary>
    private async Task<bool> AcquireAsync()
    {
        Interlocked.Increment(ref _queued);
        var pos = Volatile.Read(ref _queued);
        if (pos > 1) _ui.ShowInfo($"小秘在忙，你排第 {pos - 1} 位，马上就到…", 2200);
        try
        {
            if (await _gate.WaitAsync(TimeSpan.FromMinutes(3))) return true;
            _ui.SetStatus(BallState.Failed);
            _ui.ShowInfo("等了太久，这条指令先取消。前面的任务跑完再试。", 4200);
            return false;
        }
        finally
        {
            Interlocked.Decrement(ref _queued);
        }
    }

    private ParsedIntent? TryParseIntent(string text, List<TargetContext> targets, List<string> files)
    {
        // 上一轮工具列了候选（网易云多个版本、微信同名联系人…），这一句是「第2个」→ 续跑那个工具。
        // 不接住的话那份候选就是死路：工具诚实地问了，用户答了，却没人认得答案。
        var picked = PendingChoiceStore.Instance.TryResolve(text);
        if (picked is not null)
        {
            _log.Info($"候选续选: {picked.ToolId}");
            return picked;
        }
        // 说了别的话就是换了话题，挂起的候选立刻作废（5 分钟 TTL 只是兜底）
        PendingChoiceStore.Instance.Clear();

        // 纠错重路由：「不对，我不是说这个/重新理解一下…」。光看这一句路由器只能瞎猜，
        // 把上一条任务的原话和工具带进来，模型才知道用户纠正的是什么。
        if (_lastTask is { } last && DateTime.Now - last.At < TimeSpan.FromMinutes(5)
            && CorrectionRegex.IsMatch(text)
            && _settings.UseLlmRouter && _agent.IsAlive() && _agent.LlmConfigured())
        {
            var lastToolName = _registry.TryGet(last.ToolId)?.Name ?? last.ToolId;
            var enhanced = $"【背景】刚才你按我的话「{last.Text}」执行了「{lastToolName}」。\n" +
                           $"【现在】我纠正/改口：{text}\n请据此重新理解我真正想让你做什么，选一个工具执行。";
            try
            {
                var llm = _agent.LlmIntent(enhanced, null, new List<string>());
                if (llm is not null && _registry.TryGet(llm.ToolId) is not null)
                {
                    _log.Info($"路由(纠错): {llm.ToolId} {Json.Serialize(llm.Parameters)}");
                    return llm;
                }
            }
            catch (Exception ex) { _log.Warn($"纠错路由失败: {ex.Message}"); }
        }

        var filesForRouter = files.Count > 0 ? files : targets.Select(t => t.FilePath).Where(p => p is not null).Select(p => p!).ToList();

        // 指代消解：「把刚才那个视频再压一下」「给它转成 mp4」——指令里没有文件但用了指代词，
        // 用最近任务的文件补上（按指令里的类别线索匹配，避免把最近文件乱塞）。
        // 这里只喂路由器选工具；真正执行时的目标在 ExecuteIntentAsync 里补（那条路要求工具已经缺目标）。
        if (filesForRouter.Count == 0)
        {
            var recent = RecentContextStore.Instance.ResolveReferred(text);
            if (recent is not null)
            {
                filesForRouter = new List<string> { recent };
                _log.Info($"指代消解：使用最近文件 {recent}");
            }
        }

        // 规则命中的复合任务（视觉 Agent 顺序操作）直接采用——
        // 这类「打开X并搜索/播放Y」的任务交给单步工具必然只做一半
        var ruleFirst = _router.Parse(text, targets, filesForRouter);
        // 只报动作、不报文件也不报类别的说法（「截取前10秒」）在规则层走不进 ParseWithFile，
        // 没装 Key / LLM 路由关掉时就直接回「我还没理解这个指令」。用户手上明明刚拖进一个文件。
        // 所以拿「最近交给小秘的文件」再试一次规则层：只有真解析得出工具才算数，
        // 「打开微信」这类第一轮就认出的指令不会走到这里，也不会被塞进文件。
        if (ruleFirst is null && filesForRouter.Count == 0)
        {
            var candidate = RecentContextStore.Instance.LatestMatching((FileCategory?)null);
            if (candidate is not null)
            {
                var retried = _router.Parse(text, targets, new List<string> { candidate });
                if (retried is not null)
                {
                    filesForRouter = new List<string> { candidate };
                    ruleFirst = retried;
                    _log.Info($"路由补位：带上最近文件 {candidate} 才解析出 {retried.ToolId}");
                }
            }
        }
        if (ruleFirst?.ToolId == "vision.agent")
        {
            _log.Info($"路由(规则·复合): vision.agent");
            return ruleFirst;
        }
        // 确定性 Skill（netmusic/wechat/douyin/wps/搜索等）同样规则优先——
        // 真实事故：规则命中 netmusic.play 后被 LLM 路由改判 vision.agent，把整句任务打进搜索框
        if (ruleFirst is not null && IsDeterministicSkill(ruleFirst.ToolId))
        {
            _log.Info($"路由(规则·技能): {ruleFirst.ToolId}");
            return ruleFirst;
        }
        // 规则已经从话里读出具体参数（时长/体积/倍率…）时，数字来自用户自己的用词，大模型只会添错
        if (TaskRouter.RuleReadParams(ruleFirst))
        {
            _log.Info($"路由(规则·参数): {ruleFirst!.ToolId} {Json.Serialize(ruleFirst.Parameters)}");
            return ruleFirst;
        }

        // LLM 优先（可用且启用），失败回退规则
        if (_settings.UseLlmRouter && _agent.IsAlive() && _agent.LlmConfigured())
        {
            try
            {
                var llm = _agent.LlmIntent(text, targets.FirstOrDefault(), filesForRouter);
                if (llm is not null && _registry.TryGet(llm.ToolId) is not null)
                {
                    _log.Info($"路由(LLM): {llm.ToolId} {Json.Serialize(llm.Parameters)}");
                    return llm;
                }
            }
            catch (Exception ex) { _log.Warn($"LLM 路由异常: {ex.Message}"); }
        }

        if (ruleFirst is not null) _log.Info($"路由(规则): {ruleFirst.ToolId}");
        if (ruleFirst is not null) return ruleFirst;

        // 规则与工具路由都没接住：这句多半本来就不是工具指令（闲聊、问建议、问情况）。
        // 以前只能回一句固定话术把话堵死，API 配好以后该由小秘自己开口答。
        if (_agent.LlmConfigured() && _registry.TryGet("assistant.chat") is not null)
        {
            _log.Info("路由(对话): assistant.chat");
            return new ParsedIntent
            {
                ToolId = "assistant.chat",
                Parameters = new() { ["text"] = text },
                Say = "",
                Source = "chat",
            };
        }
        return null;
    }

    private async Task ExecuteIntentAsync(ParsedIntent intent, List<TargetContext> targets, List<string> files, string userText)
    {
        var tool = _registry.Get(intent.ToolId);
        _usage.Record(intent.ToolId);
        var taskId = Guid.NewGuid().ToString("N")[..12];
        var states = TaskStateStore.Instance;
        states.Transition(taskId, QiangTaskState.Received, userText);

        var request = new ToolRequest
        {
            ToolId = intent.ToolId,
            Targets = intent.TargetIndex >= 0 && intent.TargetIndex < targets.Count
                ? new List<TargetContext> { targets[intent.TargetIndex] }
                : targets,
            Parameters = intent.Parameters,
            UserText = userText,
        };
        // 把拖入文件放进 targets（菜单路径已带；文本路径补一次）
        if (request.Targets.Count == 0 && files.Count > 0)
        {
            request.Targets = files.Select(f => new TargetContext
            {
                TargetType = Directory.Exists(f) ? TargetType.Folder : TargetType.File,
                FilePath = f,
                FilePaths = files,
            }).ToList();
        }
        if (request.Targets.Count == 0 && files.Count > 0 && request.Parameters.TryGetValue("files", out _) == false)
            request.Parameters["files"] = files;

        // 语音/指令面板那条路只有说话内容，手上没有文件：说「截取这个视频的前10秒」时目标永远是空的。
        // 只在「一个目标都没有，并且因此被工具拒绝」时才补位——
        // 「打开微信，问他…」这类本来不碰文件的任务不能顺手塞一个进去。
        // 补位按声明表的类别来找，而不是只认指代词：真实事故——用户把视频拖进小秘（菜单上就印着文件名），
        // 再说「截取前10秒」，话里没有「这个/它」，指代消解认不出来，小秘却回了一句「得先知道处理哪个文件」。
        // 文件类别对不上时不会乱塞（工具收视频，就不会认领到最近的 PDF）。
        if (request.Targets.Count == 0 && !tool.CanExecute(request))
        {
            var recent = RecentContextStore.Instance.ResolveForTool(_capabilities.CategoriesFor(tool.Id))
                // 声明表里没这一行（非文件类工具）时，退回按话里的指代词和类别线索认领
                ?? RecentContextStore.Instance.ResolveReferred(userText);
            if (recent is not null)
            {
                request.Targets = new List<TargetContext>
                {
                    new() { TargetType = TargetType.File, FilePath = recent, FilePaths = new List<string> { recent } },
                };
                _log.Info($"补位·执行：{tool.Id} 用最近文件 {recent}");
            }
        }

        if (!tool.CanExecute(request))
        {
            _ui.SetStatus(BallState.Failed);
            var noTarget = request.Targets.Count == 0;
            // 别说「类型不适合」：一个目标都没有的时候，类型根本还没轮到判断，
            // 这句假提示让用户去换文件，而真正缺的是「告诉小秘处理哪个文件」。
            _ui.ShowInfo(noTarget
                ? $"「{tool.Name}」得先知道处理哪个文件：把文件拖到小秘上，或在指令里写清文件名。"
                : $"当前目标类型不适合「{tool.Name}」。", 4600);
            Record(userText, request.Targets, tool.Id, false, noTarget ? "没有可用的目标文件" : "目标类型不匹配", 0, new());
            return;
        }

        // ---- 安全确认 ----
        var risk = SafetyChecker.EvaluateRisk(tool, intent, request.Targets);
        if (SafetyChecker.RequiresConfirmation(risk))
        {
            var confirmText = SafetyChecker.BuildConfirmText(intent, request.Targets, tool.Name);
            _log.Info($"需要确认({risk}): {tool.Id}");
            states.Transition(taskId, QiangTaskState.WaitingConfirmation, $"{risk}");
            if (!await _ui.Confirm(confirmText))
            {
                _ui.ShowInfo("已取消。", 2000);
                states.Transition(taskId, QiangTaskState.Cancelled, "用户取消");
                Record(userText, request.Targets, tool.Id, false, "用户取消", 0, new());
                return;
            }
        }

        // ---- 执行 ----
        states.Transition(taskId, QiangTaskState.Executing, tool.Id);
        _ui.SetStatus(BallState.Executing);
        // 文件名进气泡：指代认领来的目标必须当场看得见，认错了用户能立刻发现是哪一个
        _ui.ShowProgress(request.FirstFilePath() is { } src
            ? $"{tool.Name}：{System.IO.Path.GetFileName(src)}…"
            : $"{tool.Name}…", null);
        var beganAt = DateTime.Now;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // 看门狗按工具自己声明的时长走，并且必须把 token 传下去：
        // 只 WaitAsync 不取消的话，ffmpeg 变成孤儿进程继续写盘，UI 却已经报了失败。
        var seconds = tool is QiangToolBase timed ? timed.TimeoutSeconds : 120;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        ToolResult result;
        try
        {
            var progress = new Progress<ToolProgress>(p =>
                _ui.ShowProgress(p.Percent is { } pc ? $"{p.Message} {pc:F0}%" : p.Message, p.Percent));
            // 工具内部的同步 IO（HTTP/OCR/FFmpeg）必须离开 UI 线程，否则界面冻结、气泡计时器停摆
            result = await Task.Run(() => tool.ExecuteAsync(request, progress, cts.Token))
                .WaitAsync(TimeSpan.FromSeconds(seconds + 15), CancellationToken.None); // 兜底：工具无视取消时 UI 也不能永远挂着
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            result = ToolResult.Fail($"已超过 {seconds} 秒，任务连同外部进程一起中止——文件可能不完整。");
        }
        catch (TimeoutException)
        {
            result = ToolResult.Fail($"任务超时（{seconds} 秒未完成，且未响应中止）。如果该操作依赖外部服务（Agent/FFmpeg），请确认其正在运行。");
        }
        catch (OperationCanceledException) { result = ToolResult.Fail("任务被取消。"); }
        catch (Exception ex)
        {
            _log.Error($"Tool {tool.Id} 执行异常", ex);
            result = ToolResult.Fail($"执行异常：{ex.Message}");
        }
        sw.Stop();

        // ---- 结果 ----
        var failure = result.FailureText();
        states.Transition(taskId, result.Success ? QiangTaskState.Completed : QiangTaskState.Failed,
            result.Success ? result.Message : failure);
        if (result.Success)
        {
            _ui.SetStatus(BallState.Success);
            if (result.OutputFiles.Count > 0)
                _ui.ShowSuccess($"{result.Message}", result.OutputFiles);
            else
                _ui.ShowInfo(result.Message, result.DisplayMs > 0 ? result.DisplayMs : 4200);
        }
        else
        {
            _ui.SetStatus(BallState.Failed);
            _ui.ShowInfo(failure, 6000);
        }

        // ---- 历史 ----
        // 录屏分「开始 / 停止」两次调用，产出物却只有一个文件，所以历史只留一行：开始成功时只记下
        // 起点，停止成功时补写成一行「录屏」，时长就是真正录了多久。任何一步失败都照常单独成行——
        // 那时两刀没有同一个产出物，错误必须看得见。
        var at = beganAt;
        var elapsed = (double)sw.ElapsedMilliseconds;
        bool writeRow = true, merged = false;
        if (tool.Id is "win.start_recording")
        {
            if (result.Success) { _recordingStartedAt = beganAt; writeRow = false; }
            else _recordingStartedAt = null;
        }
        else if (tool.Id is "win.stop_recording")
        {
            merged = result.Success && _recordingStartedAt is not null;
            if (merged)
            {
                at = _recordingStartedAt!.Value;
                elapsed = (beganAt - at).TotalMilliseconds;
            }
            _recordingStartedAt = null;
        }
        if (writeRow)
            Record(merged ? "录屏" : userText, request.Targets, tool.Id, result.Success,
                result.Success ? result.Message : failure, elapsed, result.OutputFiles,
                merged ? at : null, merged ? "录屏" : null);
        if (!result.Success)
        {
            // 错误码与执行轨迹只进日志：气泡里塞十几行轨迹没人看得完，但排查时必须能找回来
            // （真实事故：网易云播放回了一句「AMBIGUOUS」，候选列表整段被吞，用户只知道"坏了"）。
            _log.Info($"失败详情 {tool.Id}: code={result.Error ?? "-"} {result.Message}");
        }
        if (result.Success)
        {
            // 登记最近文件（源+输出），供「刚才那个/它」指代消解
            var srcs = request.Targets.Select(t => t.FilePath).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!);
            RecentContextStore.Instance.Record(srcs, result.OutputFiles);
        }
        _log.Info($"任务{(result.Success ? "成功" : "失败")}: {tool.Id} 耗时 {sw.ElapsedMilliseconds}ms");
        // 记下这一条，供纠错重路由（「不对，我是说…」）带上下文重新理解
        _lastTask = (userText, intent.ToolId, DateTime.Now);
    }

    /// <summary>确定性 Skill 前缀/清单：规则命中即采用，不交给 LLM 重判。</summary>
    private static bool IsDeterministicSkill(string toolId) =>
        toolId.StartsWith("netmusic.", StringComparison.OrdinalIgnoreCase) ||
        toolId.StartsWith("wechat.", StringComparison.OrdinalIgnoreCase) ||
        toolId.StartsWith("douyin.", StringComparison.OrdinalIgnoreCase) ||
        toolId.StartsWith("wps.", StringComparison.OrdinalIgnoreCase) ||
        toolId is "file.search" or "file.find_folder" or "app.launch" or "vision.agent" or "browser.run_steps";

    private TaskRecord Record(string cmd, List<TargetContext> targets, string toolId, bool ok, string result, double ms, List<string> outputs,
        DateTime? at = null, string? toolName = null)
    {
        var r = new TaskRecord
        {
            Time = at ?? DateTime.Now,
            UserCommand = cmd.Length > 200 ? cmd[..200] : cmd,
            Target = targets.Count > 0 ? targets[0].Display() : "",
            ToolId = toolId,
            ToolName = toolName ?? _registry.TryGet(toolId)?.Name ?? toolId,
            Success = ok,
            Result = (result ?? "").Replace('\n', ' ') is { Length: > 160 } t ? t[..160] : result ?? "",
            DurationMs = ms,
            OutputFiles = outputs,
        };
        _history.Add(r);
        return r;
    }
}
