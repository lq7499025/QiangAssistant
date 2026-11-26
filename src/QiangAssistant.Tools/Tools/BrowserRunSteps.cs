using System.Text.Json;
using System.Text.RegularExpressions;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// DOM 快车道的纯判定逻辑（不碰网络，能被 xUnit 直接测）。
/// 一条规则值得单测的原因：判错方向 = 要么白烧一次模型调用，要么拿着过期引用号去点页面上另一个东西。
/// </summary>
public static class BrowserRunFlow
{
    /// <summary>
    /// 规划轮数上限。每轮 = 一次快照 + 一次模型规划 + 若干本地动作。
    /// 5 轮在抖音上实测不够（打开→搜索→结果页→点进主页→点第一条，正好 5 轮，
    /// 播放那一步还没做就烧完了），7 轮约 70s，仍在任务 120s 硬超时之内。
    /// </summary>
    public const int MaxRounds = 7;
    /// <summary>全程动作上限（防模型反复 observe 把会话跑成十几分钟）。</summary>
    public const int MaxActions = 24;

    /// <summary>引用号失效/页面跳转 → 必须重新快照再规划，而不是把错误丢给用户。</summary>
    public static bool NeedsReplan(Dictionary<string, object?>? resp) =>
        ErrorCode(resp) is "REF_EXPIRED" or "REF_NOT_FOUND" or "PAGE_CHANGED";

    /// <summary>不可逆动作被工具层拦下：这是预期结局，直接把话回给用户，不再重试。</summary>
    public static bool IsBlocked(Dictionary<string, object?>? resp) =>
        ErrorCode(resp) == "IRREVERSIBLE_ACTION_BLOCKED";

    public static string ErrorCode(Dictionary<string, object?>? resp) =>
        resp is not null && resp.TryGetValue("error", out var e) && e is not null ? e.ToString() ?? "" : "";

    public static string UserMessage(Dictionary<string, object?>? resp, string fallback) =>
        resp is not null && resp.TryGetValue("message", out var m) && m?.ToString() is { Length: > 0 } s ? s : fallback;

    /// <summary>把引擎抛回来的一大坨收成一两句话：Playwright 的 click 重试日志有六七百字，直接给用户看等于报错没报。</summary>
    public static string Shorten(string? text, int max = 160)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var oneLine = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return oneLine.Length <= max ? oneLine : oneLine[..max] + "…";
    }

    /// <summary>被登录/验证浮层挡住时给用户的那句话（红线：不碰账号密码、不替用户过验证码）。</summary>
    public const string LoginWallMessage =
        "有个登录/验证的浮层把这一步挡住了，需要你在那个浏览器窗口里自己登录或点一下验证"
        + "（我不碰你的账号密码，也不替你过验证码）。登录状态会留在这个浏览器里，弄好后把刚才那句再说一遍就行。";

    /// <summary>规划器/引擎给的原因里是不是在说登录墙。
    /// 「intercepts pointer events」单独出现不算：抖音实测视频弹层挡住背后的卡片也是这一句，
    /// 照着报登录墙就把用户支去登录一个根本没让他登录的页面。只有同一段里点了登录/验证才认。</summary>
    public static bool LooksLikeLoginWall(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var lower = text.ToLowerInvariant();
        return lower.Contains("login") || lower.Contains("captcha")
               || text.Contains("登录") || text.Contains("扫码") || text.Contains("验证码");
    }

    /// <summary>这一步是不是被页面上的浮层按住了（弹层、遮罩、cookie 条）。不是墙，是快照过期，该重新读页面。</summary>
    public static bool BlockedByOverlay(Dictionary<string, object?>? resp)
    {
        var code = ErrorCode(resp);
        if (code.Length == 0 || LooksLikeLoginWall(code)) return false;
        // 抖音实测两种：弹层盖住背后卡片（intercepts pointer events），以及没滚到的搜索结果卡片
        // 被 content-visibility 跳过——快照收了它的 rect，click_ref 却等满 8 秒报 element is not visible。
        return code.Contains("intercepts pointer events", StringComparison.OrdinalIgnoreCase)
               || code.Contains("element is not visible", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>整页人机验证（抖音实测：连着自动搜几次就换成「验证码中间页」，DOM 里一个元素都没有）。</summary>
    public const string ChallengeMessage =
        "站点在这一步摆出了人机验证页（图形验证码），需要你在那个浏览器窗口里自己点一下验证。"
        + "我不替你过验证码；验证通过后把刚才那句再说一遍就行。";

    /// <summary>快照有没有把这页标成人机验证页。标出来是为了当场停手，而不是让规划器空转到轮数烧光。</summary>
    public static bool IsChallenge(Dictionary<string, object?>? resp) =>
        resp is not null && Json.IsTrue(resp.GetValueOrDefault("challenge"));

    /// <summary>
    /// 这一步是不是被登录/验证浮层按住了。抖音实测：搜索框已经填上词，正要回车时
    /// 右侧弹出登录面板，Playwright 报 "intercepts pointer events"。
    /// 这类墙必须由用户自己过（红线：不碰账号密码、不绕验证码），所以停下来把话说清楚，
    /// 而不是把引擎日志甩给用户。
    /// </summary>
    public static string? LoginWall(Dictionary<string, object?>? resp)
    {
        var code = ErrorCode(resp);
        if (code.Length == 0) return null;
        if (!LooksLikeLoginWall(code)) return null;
        return LoginWallMessage;
    }

    /// <summary>
    /// 页面是否真的换了地方：只看 origin+path，忽略 #fragment 和 query。与 Python 侧
    /// _check_ref 同一判据，两边不一致会出现「C# 以为没变、ref 校验却报 PAGE_CHANGED」的踢皮球。
    /// 为什么要忽略 query：搜索引擎每点一下都会重写 cvid 这类跟踪参数（实测 Bing 点一条结果
    /// 就换一个 cvid），按整串比会把「还在同一页」判成跳转，每步都回炉快照+规划，快车道等于白做。
    /// 真正的 query 内跳转（翻页/换关键词）由 ref 存在性校验兜住：元素没了就 REF_EXPIRED。
    /// </summary>
    public static bool Navigated(string? before, string? after)
    {
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after)) return false;
        return PageKey(before) != PageKey(after);

        static string PageKey(string u)
        {
            var s = u.Split('#', 2)[0].Split('?', 2)[0].TrimEnd('/');
            return s.Length == 0 ? "/" : s;
        }
    }

    /// <summary>
    /// open 的「已经在这一页了」判定：这个比 Navigated 严，query 也要看。
    /// 规则是目标里的每个参数都得在当前页面上成立——
    /// /search?q=小秘 与 /search?q=小秘&amp;cvid=X 是同一页（可以跳过重复 open），
    /// 但 /search?q=苹果 不是（换关键词是一次正经跳转，不能跳）。
    /// </summary>
    public static bool AlreadyOn(string? current, string? target)
    {
        if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(target)) return false;
        var (cPath, cQuery) = Split(current);
        var (tPath, tQuery) = Split(target);
        if (cPath != tPath) return false;
        foreach (var kv in tQuery)
            if (!cQuery.Contains(kv)) return false;
        return true;

        static (string Path, HashSet<string> Query) Split(string u)
        {
            var noFrag = u.Split('#', 2)[0];
            var i = noFrag.IndexOf('?');
            var path = (i < 0 ? noFrag : noFrag[..i]).TrimEnd('/');
            var query = i < 0
                ? new HashSet<string>()
                : new HashSet<string>(noFrag[(i + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries));
            return (path.Length == 0 ? "/" : path, query);
        }
    }

    /// <summary>已经去过的网址（用来认出规划器在重复开站）。</summary>
    public static IEnumerable<string> VisitedUrls(List<Dictionary<string, object?>> history) =>
        history.Select(h => h.GetValueOrDefault("url")?.ToString() ?? "").Where(u => u.Length > 0);

    /// <summary>
    /// 规划器「从头把计划又念了一遍」的信号：新计划第一句又是一句 open，要回到一个已经去过、
    /// 而且我们已经离开的站（当前页面不在这个站上）。
    /// 加「当前不在这个站」这个条件是为了放过正经的第一步：刚 open 完首页、计划接着 open 同站的
    /// 搜索结果页，那是正常推进，不是重排。站点只比到域名后两段（cn.bing.com/www.bing.com 同一个站）。
    /// </summary>
    public static bool RestartsFromScratch(List<Dictionary<string, object?>> steps,
        IEnumerable<string> visitedUrls, string? currentPageUrl)
    {
        if (steps is not { Count: > 0 }) return false;
        if (steps[0].GetValueOrDefault("action")?.ToString() != "open") return false;
        var site = SiteOf(steps[0].GetValueOrDefault("url")?.ToString() ?? "");
        if (site.Length == 0 || site == SiteOf(currentPageUrl ?? "")) return false;
        return visitedUrls.Any(u => SiteOf(u) == site);
    }

    /// <summary>取网址的站点粗签名（域名后两段）；拿不到 host 就返回空串，不参与比对。</summary>
    public static string SiteOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Host.Length == 0) return "";
        var parts = u.Host.TrimEnd('.').Split('.');
        return parts.Length < 2 ? u.Host.ToLowerInvariant() : string.Join('.', parts[^2..]).ToLowerInvariant();
    }

    /// <summary>
    /// 点击之后网址有任何变化（连 query/fragment 都算）= 这一下真的动了页面，旧清单立刻不可信。
    /// 为什么 click 要比 Navigated 严：抖音的结果卡片是 in-page 弹层，只多一个 ?modal_id=，
    /// Navigated 判不出来，于是模型排的一串 click_ref 会连着点第二张、第三张卡片（实测一路点穿结果页）。
    /// 反过来，点了但网址完全没动的（展开菜单、切 tab）仍然留在快车道里连着执行，不折返快照。
    /// </summary>
    public static bool ClickMoved(string? before, string? after) =>
        !string.IsNullOrWhiteSpace(after) && after != before;

    /// <summary>
    /// 任务里像是在要求播放 → 收尾必须用 DOM 客观校验，不能信模型自述。
    /// 只认「播放/放一首/看+具体片子」这类硬信号：误判成播放会平白要求 video 元素，把好结果报成失败。
    /// </summary>
    public static bool LooksLikePlayback(string task) =>
        Regex.IsMatch(task ?? "", @"播放|播一下|放一?首|直播|影片|视频|((看|观看|刷)一?下?[^\s，。]{0,8}(视频|直播|采访|片子|剧集|电影|节目))");

    /// <summary>
    /// 同一个动作在同一个元素上重复到第 N 次，就是规划器没进展了：模型每轮都会重新"想起"任务，
    /// 于是把同一个搜索框再填一遍、来回跳转，直到把轮数烧光。早点停下说实话。
    /// </summary>
    public static bool IsStuck(IEnumerable<string> executedKeys, string key, int limit = 2) =>
        executedKeys.Count(k => k == key) >= limit;

    /// <summary>计划里的 submit 是 JSON 布尔，从 Dictionary&lt;string, object?&gt; 里取出来是 JsonElement。</summary>
    public static bool JsonBool(object? v) => v switch
    {
        null => false,
        bool b => b,
        JsonElement { ValueKind: JsonValueKind.True } => true,
        JsonElement { ValueKind: JsonValueKind.String } je => je.GetString() is "true" or "1",
        _ => v.ToString() is "true" or "1",
    };

    /// <summary>把一轮计划里的动作摊平成可执行字典（白名单已在 Python 侧收过，这里只防御）。</summary>
    public static List<Dictionary<string, object?>> ParseSteps(Dictionary<string, object?> resp)
    {
        var steps = new List<Dictionary<string, object?>>();
        if (resp.TryGetValue("steps", out var s) && s is JsonElement se && se.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in se.EnumerateArray())
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(el.GetRawText(), Json.Compact);
                if (d?.GetValueOrDefault("action")?.ToString() is { Length: > 0 } act
                    && act is "open" or "click_ref" or "fill_ref" or "wait" or "observe" or "finish")
                    steps.Add(d);
            }
        }
        return steps.Take(BrowserRunFlow.MaxActions).ToList();
    }
}

/// <summary>
/// 浏览器多段命令：一次 DOM 快照 → 一次规划 → 本地按引用号连跑，
/// 只有在「必须看到结果才能决定下一步」的 observe 点、或页面真的跳转了之后，才回到快照+规划。
/// 与 vision.agent 的区别：那条路每步都要截图+OCR+模型，这条路整轮只调用一次模型、坐标全部来自 DOM。
/// 截图/视觉只在页面读不出节点（反爬中间页、纯 canvas 页）时兜底，且兜底前会明确告知。
/// 收尾用 DOM 断言（URL/标题/video 状态）而不是让模型自说自话。
/// 发布/发送/提交/付款那一下由 browser_agent 的工具层硬拦，本工具拿到拦截响应就如实收尾。
/// </summary>
public sealed class BrowserRunStepsTool : QiangToolBase
{
    public BrowserRunStepsTool(ToolServices s) : base(s) { }
    public override string Id => "browser.run_steps";
    public override string Name => "网页连续操作";
    public override string Description => "在内置浏览器里按命令连着做几步（打开网站→搜索→点开结果），一次规划多步执行，做完客观校验。";
    public override RiskLevel Risk => RiskLevel.High;
    public override int TimeoutSeconds => 240;
    public override bool CanExecute(ToolRequest r) =>
        !string.IsNullOrWhiteSpace(r.UserText) || !string.IsNullOrWhiteSpace(r.GetParam<string?>("task", null));

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive())
            return ToolResult.Fail("内置 AI 组件未能启动（已尝试自动拉起）。请重启强哥小秘后再试。");

        var task = r.GetParam<string?>("task", null) ?? r.UserText ?? "";
        if (string.IsNullOrWhiteSpace(task)) return ToolResult.Fail("缺少任务描述。");

        var history = new List<Dictionary<string, object?>>();
        var log = new List<string>();
        var executed = new List<string>();
        var actionsRun = 0;
        var judged = false;
        var playbackNudged = false;
        var snapWaits = 0;
        const int MaxSnapWaits = 3;     // 整趟最多为「还没渲染」等三次，之后照实说读不出

        for (int round = 1; round <= BrowserRunFlow.MaxRounds; round++)
        {
            ct.ThrowIfCancellationRequested();

            progress?.Report(new ToolProgress { Message = $"读页面结构（第 {round} 次）…" });
            var snap = agent.Post("browser/snapshot", new() { ["max_nodes"] = 400 }, 40);
            if (snap is null || snap.ContainsKey("error"))
                return AgentFail(snap, "快照");
            if (BrowserRunFlow.IsChallenge(snap))
            {
                // 整页都是验证码，规划器再怎么排都是在空转；当场停手，把该用户做的那一下说清楚。
                log.Add($"第 {round} 轮：这一页被站点换成了人机验证（{Str(snap, "title")}），停在这里等你自己点验证。");
                return Result(task, log, history, false, BrowserRunFlow.ChallengeMessage);
            }

            // 页面一个节点都没有
            if (NodeCount(snap) == 0)
            {
                var why = BrowserRunFlow.UserMessage(snap, "页面没有可解析的元素");
                // 反爬中间页/还没渲染完：组件会给出建议等待时长，重拍一次比退回截图便宜得多。
                // 做过动作以后更要等：实测点搜索结果另开标签页，立刻快照就是 0 个节点，
                // 而那一步其实已经做成了——当场报失败等于把成功的事说成没做成。
                var retryMs = int.TryParse(snap.GetValueOrDefault("retry_after_ms")?.ToString(), out var rm) ? rm : 0;
                if ((retryMs > 0 || actionsRun > 0) && snapWaits < MaxSnapWaits)
                {
                    snapWaits++;
                    var wait = retryMs > 0 ? Math.Clamp(retryMs, 200, 4000) : 1200;
                    log.Add($"页面暂时读不出结构（{why}），等 {wait}ms 后重拍。");
                    await Task.Delay(wait, ct);
                    continue;
                }
                if (actionsRun > 0)
                {
                    log.Add($"后续页面读不出结构（{why}），已完成的 {history.Count} 步保留。");
                    return Result(task, log, history, false, "页面在后续步骤读不出结构，已停下（前面的操作已完成）。");
                }
                // 浏览器刚启动时是空白页，零元素是常态而不是死路：让规划器只排一句 open。
                // 这里若直接退回视觉，冷启动的每一个网页任务都要先白烧一轮截图+OCR。
                Services.Log.Info($"[browser.run_steps] 空白页冷启动，先让规划器给出网址：{why}");
            }

            var snapshotId = Str(snap, "snapshot_id");
            snapWaits = 0;   // 读到了就把预算还回去：这一趟的三次等待该留给下一次真的没渲染

            progress?.Report(new ToolProgress { Message = $"制定网页操作计划（{NodeCount(snap)} 个元素）…" });
            // 模型偶尔吐坏 JSON、或者一次网络抖动就整轮作废太浪费——同一次快照再问一次（ref 90 秒内有效）
            Dictionary<string, object?>? plan = null;
            for (int tryNo = 1; tryNo <= 2; tryNo++)
            {
                plan = agent.Post("browser/plan", new()
                {
                    ["task"] = task,
                    ["snapshot_id"] = snapshotId,
                    ["history"] = history,
                    ["model"] = Services.Settings.LlmModel,
                }, 60);
                if (plan is not null && !plan.ContainsKey("fallback")) break;
                if (tryNo == 1) log.Add($"第 {round} 轮规划没成（{(plan is null ? "组件无响应" : Str(plan, "reason"))}），重试一次…");
            }
            if (plan is null) return ToolResult.Fail("规划组件无响应。");
            if (plan.ContainsKey("fallback"))
            {
                var reason = Str(plan, "reason");
                if (actionsRun == 0 && !BrowserRunFlow.LooksLikeLoginWall(reason))
                {
                    Services.Log.Warn($"[browser.run_steps] 计划不可用，降级视觉：{reason}");
                    progress?.Report(new ToolProgress { Message = "无法生成网页操作计划，改用屏幕识别…" });
                    return await FallbackToVisionAsync(task, r, progress, ct);
                }
                if (actionsRun == 0)
                {
                    // 页面被登录/验证浮层盖住：降级到桌面视觉等于让模型去点那扇登录窗——
                    // 既踩「不碰账号密码」的红线，又会把用户嫌慢的那条老路重新走一遍。
                    if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
                    log.Add("页面卡在登录/验证浮层，不降级到屏幕识别。");
                    return Result(task, log, history, false, BrowserRunFlow.LoginWallMessage);
                }
                log.Add($"计划中断：{reason}");
                if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
                return Result(task, log, history, false, "剩下的步骤没法确定，已停在当前页面。");
            }

            // dropped 里既有被挡掉的一步，也有「按元素名认领了引用号」这种说明，别一律写成"挡掉"
            foreach (var d in StrList(plan, "dropped")) log.Add("计划闸：" + d);

            var steps = BrowserRunFlow.ParseSteps(plan);
            if (steps.Count == 0) return await FallbackToVisionAsync(task, r, progress, ct);
            log.Add($"第 {round} 轮计划 {steps.Count} 步：{Str(plan, "thought")}");

            if (round >= 2 && !judged && BrowserRunFlow.RestartsFromScratch(
                    steps, BrowserRunFlow.VisitedUrls(history), Str(snap, "url")))
            {
                // 规划器又把整份计划从头念了一遍（实测到达目标页之后 glm-4-flash 还会回头 open 搜索页）。
                // 照着执行会把做好的页面关掉重来，白烧两轮，所以这里停手：改问一句「这一下做完了没」。
                // 判定只看页面事实、不点任何东西；判不成就直接说实话，不猜成功。
                judged = true;
                var verdict = Judge(agent, task, history);
                var done = verdict?.Done ?? false;
                var reason = verdict?.Reason ?? "完成度判定没响应";
                log.Add($"规划器开始重复前面的步骤，改按页面事实判定：{(done ? "已完成" : "还没完成")}（{reason}）");
                if (done) return PlayingGate(task, agent, log, history)
                               ?? Result(task, log, history, true, $"已完成：{reason}");
                if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
                return Result(task, log, history, false, $"{reason}。已停在当前页面，请看看还差哪一步。");
            }

            bool replan = false;
            foreach (var st in steps)
            {
                ct.ThrowIfCancellationRequested();
                if (actionsRun >= BrowserRunFlow.MaxActions)
                    return Result(task, log, history, false, "这一步之后还没做完，但连续动作已达上限（防止无意义循环）。");

                var act = st.GetValueOrDefault("action")?.ToString() ?? "";
                var refr = st.GetValueOrDefault("ref")?.ToString() ?? "";
                var purpose = st.GetValueOrDefault("purpose")?.ToString() ?? "";

                if (act == "observe")
                {
                    history.Add(new() { ["action"] = "observe", ["result"] = purpose });
                    replan = true;
                    break;
                }
                if (act == "finish")
                {
                    var said = st.GetValueOrDefault("text")?.ToString() ?? "";
                    // 播放类任务：模型说「放好了」不算，页面真在播才算。它第一次说 finish 而闸门没过时
                    // 先别报失败——抖音实测它点了个筛选标签就 finish，把闸门结论塞回历史再规划一轮才点得对。
                    if (!playbackNudged && BrowserRunFlow.LooksLikePlayback(task) && !Playing(agent))
                    {
                        playbackNudged = true;
                        history.Add(new() { ["action"] = "finish", ["result"] = "页面检查：还没有视频在播放，要点真正的视频卡片" });
                        log.Add("规划器说完成了，但页面里没有视频在播；把这条反馈给它，再规划一轮。");
                        replan = true;
                        break;
                    }
                    return Finish(task, agent, log, history, said);
                }

                if (act == "open" && BrowserRunFlow.AlreadyOn(Str(snap, "url"), st.GetValueOrDefault("url")?.ToString()))
                {
                    // 已经在目标页了（上一轮刚 open 过）：再 open 一次只会打断规划、白等一次加载
                    log.Add($"已经在 {Str(snap, "url")}，跳过重复的 open");
                    continue;
                }

                // 填同一个框但内容不同是两回事，所以去重键要带上文字
                var stepKey = $"{act} {refr} {st.GetValueOrDefault("text")?.ToString() ?? ""}".Trim();
                if (BrowserRunFlow.IsStuck(executed, stepKey))
                {
                    // 卡住 ≠ 没完成：真机跑出来过「第 4 轮已经点开了搜索结果，第 5 轮又把同一个链接点一遍」，
                    // 直接报失败就把已经做成的事说成没做成。先照页面事实判一次。
                    var verdict = Judge(agent, task, history);
                    var done = verdict?.Done ?? false;
                    var why = verdict?.Reason ?? "完成度判定没响应";
                    log.Add($"在同一个元素上重复 {act} 没有进展，改按页面事实判定：{(done ? "已完成" : "还没完成")}（{why}）");
                    if (done) return PlayingGate(task, agent, log, history)
                                   ?? Result(task, log, history, true, $"已完成：{why}");
                    if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
                    return Result(task, log, history, false,
                        $"在同一个元素上重复 {act} 页面没有继续变化。{why}。已停在当前页面，请看看还差哪一步。");
                }
                executed.Add(stepKey);
                actionsRun++;
                progress?.Report(new ToolProgress { Message = $"{act} {refr}".Trim() });
                var before = Str(snap, "url");
                Dictionary<string, object?>? resp = act switch
                {
                    "open" => agent.Post("browser/open", new() { ["url"] = st.GetValueOrDefault("url")?.ToString() ?? "" }, 60),
                    "click_ref" => agent.Post("browser/click_ref", new() { ["snapshot_id"] = snapshotId, ["ref"] = refr }, 30),
                    "fill_ref" => agent.Post("browser/fill_ref", new()
                    {
                        ["snapshot_id"] = snapshotId, ["ref"] = refr,
                        ["value"] = st.GetValueOrDefault("text")?.ToString() ?? "",
                        ["submit"] = BrowserRunFlow.JsonBool(st.GetValueOrDefault("submit")),
                    }, 30),
                    _ => null,
                };
                if (act == "wait")
                {
                    var ms = Math.Clamp(int.TryParse(st.GetValueOrDefault("ms")?.ToString(), out var v) ? v : 1200, 200, 8000);
                    await Task.Delay(ms, ct);
                    history.Add(new() { ["action"] = "wait", ["result"] = $"{ms}ms" });
                    continue;
                }
                if (resp is null) return ToolResult.Fail("浏览器组件在执行途中失去响应。");
                // 历史要能回答"这一步做完到了哪、输的是什么字"：只有 action+ref 的话模型分不清
                // 哪些步骤已经吃掉，实测会在结果页重新填同一个搜索框、来回跳转到把轮数烧光。
                history.Add(new()
                {
                    ["action"] = act, ["ref"] = refr,
                    ["text"] = st.GetValueOrDefault("text")?.ToString() ?? "",
                    ["url"] = Str(resp, "url") is { Length: > 0 } au ? au : st.GetValueOrDefault("url")?.ToString() ?? "",
                    ["result"] = BrowserRunFlow.ErrorCode(resp) is { Length: > 0 } ec ? ec : "ok",
                });

                if (BrowserRunFlow.IsBlocked(resp))
                {
                    // 工具层拦下「发布/发送/提交」：前面的步骤都已就位，这一下必须留给用户
                    log.Add("已按要求停在不可逆动作之前。");
                    return Result(task, log, history, false,
                        BrowserRunFlow.UserMessage(resp, "最后一步需要你自己点。"));
                }
                if (BrowserRunFlow.NeedsReplan(resp))
                {
                    log.Add($"{act} {refr} 之后页面变了：{BrowserRunFlow.UserMessage(resp, "引用已失效")}");
                    replan = true;
                    break;
                }
                if (BrowserRunFlow.BlockedByOverlay(resp))
                {
                    // 视频弹层/遮罩盖住了背后的卡片：这不是墙，是清单过期。重新读页面比报失败有用。
                    log.Add($"{act} {refr} 在页面上点不动（被浮层挡住或已经不在原位），重新读一遍页面再决定。");
                    replan = true;
                    break;
                }
                if (BrowserRunFlow.LoginWall(resp) is { } wall)
                {
                    if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
                    log.Add("被登录/验证浮层挡住，停在这里等用户。");
                    return Result(task, log, history, false, wall);
                }
                if (BrowserRunFlow.ErrorCode(resp).Length > 0)
                {
                    if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
                    return AgentFail(resp, act);
                }

                var after = Str(resp, "url");
                if (after.Length > 0) snap["url"] = after;
                // 抖音实测：搜索结果卡片是 target=_blank。点中之后新标签页里视频已经在播，
                // 但 origin+path 一模一样（只多了 modal_id 查询串），下面的 Navigated 判不出来，
                // 这一眼就被当成「页面没动」——规划器连着换三张卡片，各开了一个标签页。
                if (Json.IsTrue(resp.GetValueOrDefault("new_tab")))
                {
                    log.Add($"{act} {refr} → 已在新标签页打开 {after}");
                    replan = true;
                    break;
                }
                // open 之后引用号一定是旧的（清单来自跳转前的页面），直接回炉重新快照+规划
                if (act == "open")
                {
                    log.Add($"已打开 {after}");
                    replan = true;
                    break;
                }
                if (act == "click_ref" && BrowserRunFlow.ClickMoved(before, after))
                {
                    // 弹层/查询串级别的跳转也算：这一步已经动了页面，剩下的 click_ref 全是拿旧清单点东西
                    log.Add($"{act} {refr} → 页面已经换到 {BrowserRunFlow.Shorten(after, 90)}，重新读一遍页面再决定下一个点谁。");
                    replan = true;
                    break;
                }
                if (BrowserRunFlow.Navigated(before, after))
                {
                    log.Add($"{act} {refr} → 已跳转到 {after}");
                    replan = true;
                    break;
                }
                log.Add($"✓ {act} {refr} {purpose}");
            }

            if (!replan)
            {
                // 计划跑完却没说 finish：这里直接报"完成"就是把「我点过了」当成「做到了」
                // （实测最后一下点歪了、页面没动，也会报成功）。按当前页面再规划一次，
                // 让规划器要么补步骤要么明说收尾；打转由 IsStuck（同一动作第二次）和 MaxRounds 兜住。
                log.Add($"第 {round} 轮计划跑完没有收尾，按当前页面再规划一次…");
            }
        }

        // 轮数烧完不等于任务没做成：规划器可能只是不肯说 finish（实测它到目标页后还在重排计划）。
        // 最后一眼交给完成度判定，判不了就照实说——不拿"我点过了"冒充"做到了"。
        var last = Judge(agent, task, history);
        if (last is not null)
        {
            var (done, reason) = last.Value;
            log.Add($"轮数用完，按页面事实判定：{(done ? "已完成" : "还没完成")}（{reason}）");
            if (done) return PlayingGate(task, agent, log, history)
                           ?? Result(task, log, history, true, $"已完成：{reason}");
            if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
            return Result(task, log, history, false, $"还没到目标：{reason}。已停在当前页面，请看看还差哪一步。");
        }
        if (PlayingProvesDone(task, agent)) return AlreadyPlaying(log, history, task);
        return Result(task, log, history, false,
            $"连续 {BrowserRunFlow.MaxRounds} 轮规划后仍未收到页面收束（可能在同一批元素上打转）。已停在当前页面，请看看还差哪一步。");
    }

    /// <summary>
    /// 问一句「按任务要求，现在这个页面算不算已经做完了」。判不了返回 null，由调用方保留原话术。
    /// </summary>
    private (bool Done, string Reason)? Judge(IAgentApi agent, string task, List<Dictionary<string, object?>> history)
    {
        var r = agent.Post("browser/judge", new()
        {
            ["task"] = task, ["history"] = history, ["model"] = Services.Settings.LlmModel,
        }, 40);
        if (r is null || r.ContainsKey("error")) return null;
        return (BrowserRunFlow.JsonBool(r.GetValueOrDefault("done")), Str(r, "reason"));
    }

    /// <summary>
    /// 收尾校验：播放类任务用 DOM 的 video 状态判定。校验不到就不能说成功——
    /// 用户要的是"在放"，不是"我点过了"。
    /// </summary>
    private ToolResult Finish(string task, IAgentApi agent, List<string> log,
        List<Dictionary<string, object?>> history, string said)
    {
        if (PlayingGate(task, agent, log, history) is { } gated) return gated;
        return Result(task, log, history, true, said.Length > 0 ? said : "已完成。");
    }

    private static Dictionary<string, object?>? VerifyPlaying(IAgentApi agent) =>
        agent.Post("browser/verify", new() { ["video_playing"] = true }, 30);

    /// <summary>只问一句「页面里到底有没有视频在播」，不做任何决策。</summary>
    private static bool Playing(IAgentApi agent)
    {
        var verify = VerifyPlaying(agent);
        return verify is not null && !verify.ContainsKey("error") && Json.IsTrue(verify.GetValueOrDefault("ok"));
    }

    /// <summary>判定器说「没完成」时的第二证据：播放类任务以 DOM 里真在播为准。
    /// 抖音实测它把正在播放的弹层说成「当前页面是搜索结果页，未显示播放内容」，
    /// 照着报失败就把已经做成的事说成没做成。</summary>
    private static bool PlayingProvesDone(string task, IAgentApi agent) =>
        BrowserRunFlow.LooksLikePlayback(task) && Playing(agent);

    private ToolResult AlreadyPlaying(List<string> log, List<Dictionary<string, object?>> history, string task)
    {
        log.Add("判定器说没完成，但页面里确有视频在播；按 DOM 事实收束。");
        return Result(task, log, history, true, "页面里视频正在播放，按这个事实算完成。");
    }

    /// <summary>
    /// 播放类任务的客观闸门：模型说「完成了」、判定器说「这页就是他的主页」都不算，
    /// 页面里真在放才算。抖音真机踩过：5 轮烧完停在个人主页，判定器把「已进入主页」报成
    /// 任务完成，而用户要的是「在播」。不是播放类任务返回 null（不拦）。
    /// </summary>
    private ToolResult? PlayingGate(string task, IAgentApi agent, List<string> log,
        List<Dictionary<string, object?>> history)
    {
        if (!BrowserRunFlow.LooksLikePlayback(task)) return null;
        var verify = VerifyPlaying(agent);
        if (verify is null || verify.ContainsKey("error"))
            return Result(task, log, history, false,
                "步骤都执行了，但页面播放状态没读到（校验组件无响应），请人工确认是否在播放。");
        if (Json.IsTrue(verify.GetValueOrDefault("ok")))
        {
            var t = Str(verify, "title");
            return Result(task, log, history, true, $"已在播放（页面「{(t.Length > 40 ? t[..40] + "…" : t)}」）。");
        }
        // 没播起来：要么需要登录、要么点的不是封面。诚实报，不自称成功。
        return Result(task, log, history, false,
            "前面步骤都执行了，但页面上没有检测到正在播放的视频（可能需要登录，或点中的不是播放区）。请人工看一眼。");
    }

    private async Task<ToolResult> FallbackToVisionAsync(string task, ToolRequest r,
        IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var vision = new VisionAgentTool(Services);
        var req = new ToolRequest
        {
            ToolId = "vision.agent",
            Parameters = new() { ["task"] = task },
            UserText = task,
            Targets = r.Targets,
        };
        var res = await vision.ExecuteAsync(req, progress, ct);
        res.Data["dom_lane"] = false;
        res.Message = "（这个页面读不出结构，已改用屏幕识别）\n" + res.Message;
        return res;
    }

    private ToolResult AgentFail(Dictionary<string, object?>? resp, string what)
    {
        if (resp is null) return ToolResult.Fail($"{what}失败：内置 AI 组件无响应。");
        var code = BrowserRunFlow.ErrorCode(resp);
        var msg = BrowserRunFlow.UserMessage(resp, $"{what}失败：{BrowserRunFlow.Shorten(code)}");
        return new ToolResult { Success = false, Error = $"{code}: {msg}", Message = msg, Data = new() { ["error_code"] = BrowserRunFlow.Shorten(code) } };
    }

    private ToolResult Result(string task, List<string> log, List<Dictionary<string, object?>> history,
        bool success, string message)
    {
        Services.Log.Info($"[browser.run_steps] {(success ? "ok" : "stop")} {task} :: {string.Join(" | ", log.TakeLast(12))}");
        return new ToolResult
        {
            Success = success,
            Message = message + (log.Count > 0 ? "\n过程：\n" + string.Join("\n", log.Select(s => "· " + s)) : ""),
            Error = success ? null : message,
            Data = new()
            {
                ["dom_lane"] = true,
                ["steps"] = history.Count,
                ["log"] = log,
            },
        };
    }

    private static int NodeCount(Dictionary<string, object?> snap) =>
        int.TryParse(snap.GetValueOrDefault("node_count")?.ToString(), out var n) ? n : -1;

    private static string Str(Dictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) && v?.ToString() is { } s ? s : "";

    /// <summary>Python 侧回报的 dropped/日志类字符串数组。</summary>
    private static List<string> StrList(Dictionary<string, object?> d, string key)
    {
        var list = new List<string>();
        if (d.TryGetValue(key, out var v) && v is JsonElement je && je.ValueKind == JsonValueKind.Array)
            foreach (var el in je.EnumerateArray())
                list.Add(el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : el.GetRawText());
        return list;
    }
}
