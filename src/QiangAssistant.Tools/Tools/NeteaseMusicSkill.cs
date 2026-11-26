using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using QiangAssistant.Core;
using QiangAssistant.Tools.Media;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 网易云音乐确定性流程（从 VisionAgentTool 配方抽出，行为保持一致）：
/// 启动/激活 → 点搜索框 → 输入 → 回车 → OCR 候选 → 双击播放 → 三重验证
/// （SMTC 只作确认 + 底部播放条关键词 + WASAPI 声卡峰值）。
/// netmusic.* 工具按步骤复用；vision.agent 的音乐任务仍委托完整配方。
/// </summary>
public static class NeteaseFlow
{
    public const string ProcName = "cloudmusic";
    public const string AppAlias = "网易云音乐";

    public sealed record Candidate(string Title, int X, int Y, int Hits, bool SongHit, bool ArtistHit, bool Versioned = false);
    public sealed record SearchOutcome(RectI OcrRect, RectI WinRect, List<Candidate> Candidates, List<string> Log, string Query, List<string> Keywords);

    /// <summary>结构化歌曲查询：把「播放邓紫棋的唯一」解析成 搜索词「唯一 邓紫棋」+ 歌名/歌手关键词分离。</summary>
    public sealed record SongQuery(string SearchText, string? Artist, string? Song, List<string> AllKeywords, List<string> SongKeywords, List<string> ArtistKeywords);

    // ---------- 关键词提取 ----------

    /// <summary>
    /// 旧版整段提取（兼容保留）。新版流程用 <see cref="ParseSongQuery"/>：识别「歌手的的歌名」结构，
    /// 搜索词用「歌名 歌手」（网易云会把正确版本排前面），而不是把整句任务塞进搜索框（真实事故：
    /// 搜索框被打进「崇棋 唯一播放邓紫棋的唯一」）。
    /// </summary>
    public static string ExtractQuery(string task, out List<string> keywords)
    {
        var q = ParseSongQuery(task!);
        keywords = q.AllKeywords;
        return q.SearchText;
    }

    /// <summary>
    /// 「播放周杰伦的稻香」→ Artist=周杰伦, Song=稻香, SearchText="稻香 周杰伦"。
    /// 「播放邓紫棋的唯一」→ 同理。识别不到「X的Y」结构时退化为清洗后的整段。
    /// </summary>
    public static SongQuery ParseSongQuery(string task)
    {
        var cleaned = System.Text.RegularExpressions.Regex.Replace(task ?? "", @"打开|启动|并|然后|给我|帮我|我想|听一下|听|来一?首|放一?首|播放|搜索|搜一下|放|找|，|。|！|？|在|网易云(?:音乐)?(?:上|里|中)?", " ");
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"\s+", " ").Trim();
        // 「X的Y」/「X唱的Y」→ (歌手, 歌名)；虚词的/了 用于 OCR 匹配拆分
        var m = System.Text.RegularExpressions.Regex.Match(cleaned, @"^(?<artist>[\w\u4e00-\u9fa5·]{2,12}?)(?:唱)?的(?<song>[\w\u4e00-\u9fa5·A-Za-z ]{1,30})$");
        string? artist = null, song = null;
        string searchText;
        if (m.Success)
        {
            artist = m.Groups["artist"].Value.Trim();
            song = m.Groups["song"].Value.Trim();
            if (song.Length == 0 || artist.Length == 0) { artist = null; song = null; }
        }
        searchText = artist is not null && song is not null ? $"{song} {artist}" : cleaned;

        List<string> Kw(string? part) => string.IsNullOrWhiteSpace(part)
            ? []
            : System.Text.RegularExpressions.Regex.Matches(part, "[一-龥A-Za-z0-9]{2,}")
                .Select(x => x.Value).Distinct().ToList();
        var songKw = Kw(song) ?? new List<string>();
        var artistKw = Kw(artist) ?? new List<string>();
        if (song is null && artist is null)
        {
            // 无结构 → 全部词都算「歌名侧」，另把虚词拆分子段供 OCR 匹配
            songKw = Kw(cleaned);
            songKw = songKw.SelectMany(w => new[] { w }.Concat(
                    System.Text.RegularExpressions.Regex.Split(w, @"的|了|呢|吧|一首|给我").Select(t => t.Trim())))
                .Where(s => s.Length >= 2).Distinct().ToList();
        }
        var all = songKw.Concat(artistKw).Distinct().ToList();
        if (all.Count == 0) all.Add(cleaned);
        return new SongQuery(searchText.Length > 0 ? searchText : (task ?? "").Trim(), artist, song, all, songKw, artistKw);
    }

    // ---------- 启动 + 激活 ----------

    /// <summary>
    /// 启动/激活网易云并确保其真实在前台。返回 Error 非 null 时调用方必须止损——
    /// 真实事故：应用缩在托盘时前台激活失败，流程对着错误的窗口区域 OCR/点击，全部落空还不自知。
    /// </summary>
    public static async Task<(RectI OcrRect, RectI WinRect, string? Error)> EnsureAppAsync(
        ToolServices services, List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct,
        string appAlias = AppAlias, string procName = ProcName)
    {
        progress?.Report(new ToolProgress { Message = $"启动 {appAlias}…" });
        await new LaunchAppTool(services).ExecuteAsync(
            new ToolRequest { ToolId = "win.launch_app", Parameters = new() { ["app"] = appAlias } }, null, ct);

        // 等真实主窗口出现（缩在托盘时 MainWindowHandle=0；拉起 exe 后单实例应用会自己带出窗口）
        Process? proc = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 12000)
        {
            ct.ThrowIfCancellationRequested();
            proc = Process.GetProcessesByName(procName).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (proc is not null) break;
            await Task.Delay(500, ct);
        }
        if (proc is null)
            return (default, default, $"{appAlias} 进程在运行，但主窗口 12 秒内没有出现（可能缩在托盘）。请点开它的窗口后重试。");

        // 前台最多重试 3 次（ForceForeground 内部已有三级策略，前后台切换是异步的，需要间隔）
        var hwnd = proc.MainWindowHandle;
        for (int attempt = 1; attempt <= 3 && !IsForegroundProcess(procName); attempt++)
        {
            ForceForeground(hwnd);
            await Task.Delay(attempt == 1 ? 600 : 1200, ct);
            hwnd = proc.MainWindowHandle; // 应用可能重建主窗口，句柄要跟着刷新
        }
        // 键盘焦点抢不到不等于不能操作：只要目标矩形中心可见的就是它，OCR 与点击就落在它身上。
        var winRect = WindowRectOf(hwnd, services);
        if (winRect.IsEmpty)
            return (default, default, $"{appAlias} 窗口拿不到屏幕位置（可能仍缩在托盘或刚被最小化）。请点开它的窗口后重试。");
        var hasFocus = IsForegroundProcess(procName);
        if (!hasFocus && !IsTopmostAt(winRect, hwnd))
            return (default, default, $"无法把 {appAlias} 窗口带到前台（可能正被其他窗口占用）。为避免点错窗口，已停止本次操作。");
        log.Add(hasFocus ? "已激活应用窗口并确认前台" : "键盘焦点被别的应用抢走，但目标窗口已置顶可见，按窗口位置继续");

        var ocrRect = winRect;
        return (ocrRect, winRect, null);
    }

    // ---------- 搜索 ----------

    public static async Task<bool> TypeSearchAsync(
        ToolServices services, RectI ocrRect, string query, List<string> keywords,
        List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = services.Agent!;
        var input = services.Input!;
        var capture = services.Capture!;
        progress?.Report(new ToolProgress { Message = $"搜索：{query}" });
        // 1) OCR 找搜索框占位「搜索」直接点击获得焦点（网易云对 Ctrl+F 无响应——真实踩坑）
        OcrItem? searchBox = null;
        try
        {
            var prePng = capture.CaptureRegionPng(ocrRect);
            var preItems = agent.OcrRegion(prePng) ?? new List<OcrItem>();
            foreach (var it in preItems)
            {
                if (it.Confidence < 0.45 || it.Box.Length < 8) continue;
                var t = it.Text.Trim().Replace(" ", "");
                if (t is not ("搜索" or "搜素")) continue;
                if (ocrRect.Y + (it.Box[1] + it.Box[3]) / 2 > ocrRect.Y + 130) continue; // 须在窗口顶部
                searchBox = it;
                break;
            }
        }
        catch { }
        if (searchBox is not null)
        {
            var bx = ocrRect.X + (searchBox.Box[0] + searchBox.Box[2]) / 2;
            var by = ocrRect.Y + (searchBox.Box[1] + searchBox.Box[3]) / 2;
            input.Click(bx, by);
            log.Add($"点击搜索框 ({bx},{by})");
        }
        else
        {
            // 占位小字 OCR 常漏识别 → 按窗口几何点击：搜索框固定在顶部中央（约 38% 宽、40px 高处）
            var gx = ocrRect.X + (int)(ocrRect.Width * 0.385);
            var gy = ocrRect.Y + Math.Min(45, Math.Max(30, ocrRect.Height / 14));
            input.Click(gx, gy);
            log.Add($"点击搜索框几何位置 ({gx},{gy})");
        }
        await Task.Delay(600, ct);
        // 清空残留（点击聚焦不清空旧词，连续两次任务会拼成「邓紫棋的唯一邓紫棋的唯一」——真实发生过）
        input.SendHotkey("ctrl+a");
        input.SendHotkey("delete");
        await Task.Delay(200, ct);
        input.TypeText(query);
        await Task.Delay(800, ct);
        input.SendHotkey("enter");
        await Task.Delay(3500, ct);

        // 输入是否生效：搜索后顶部应留有搜索词；没有说明没聚焦到搜索框 → Ctrl+F 补一次
        try
        {
            var checkPng = capture.CaptureRegionPng(ocrRect);
            var checkItems = agent.OcrRegion(checkPng) ?? new List<OcrItem>();
            var topText = string.Join("", checkItems
                .Where(it => it.Box.Length >= 8 && ocrRect.Y + (it.Box[1] + it.Box[3]) / 2 < ocrRect.Y + 130)
                .Select(i => i.Text)).Replace(" ", "");
            var typedOk = keywords.Any(k => topText.Contains(k.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
            if (!typedOk)
            {
                log.Add("搜索词未出现在搜索框，改用 Ctrl+F 重试");
                input.SendHotkey("ctrl+f");
                await Task.Delay(900, ct);
                input.TypeText(query);
                await Task.Delay(600, ct);
                input.SendHotkey("enter");
                await Task.Delay(4000, ct);
                return false;
            }
        }
        catch { }
        log.Add($"搜索「{query}」");
        await EnsureResultsPageAsync(services, ocrRect, keywords, log, ct);
        return true;
    }

    /// <summary>
    /// 确认到了结果页、且**单曲列表真的渲染出来了**。**回车常被「搜索联想」下拉吃掉**：下拉还在加载时敲回车，
    /// 网易云什么都不做，界面停在联想层——之后 OCR 读到的都是「Q唯—邓紫棋dj」这类联想行（真实截图定位）。
    /// 另一半事故：结果页的列表要转圈好几秒，页签先出现、内容后到，早读一轮就只剩底部播放条当候选，
    /// 于是「一步到位播放」退化成反问用户选哪首。所以这里按轮询等：每轮一次 OCR，
    /// 见到「播放全部」或列表里有关键词行才算就绪。
    /// <b>页签一旦出现就再也不敲回车</b>：搜索框里的回车等于重新搜索，真机踩过一次——
    /// 每轮补回车把刚要渲染的列表一次次打断，6 轮后仍然空白（21:26 冒烟日志）。
    /// </summary>
    internal static async Task EnsureResultsPageAsync(
        ToolServices services, RectI ocrRect, List<string> keywords, List<string> log, CancellationToken ct)
    {
        const int rounds = 6;
        var onResults = false;
        var enters = 0;
        for (var round = 0; round < rounds; round++)
        {
            var (playAll, tabSeen, rowSeen, networkError) = ScanResults(services, ocrRect, keywords);
            if (playAll || (tabSeen && rowSeen))
            {
                if (round > 0) log.Add($"结果页已渲染（第 {round + 1} 轮）");
                return;
            }
            if (networkError)
            {
                // 真机踩过：网易云自己弹「网络似乎有问题」错误页，列表永远不出来。
                // 不说清楚的话，用户只会看到「OCR 没有命中候选」，一头雾水。
                log.Add("网易云页面提示「网络似乎有问题」——结果列表不会出现。请先确认网络或重新登录网易云，再让我播一次");
                return;
            }
            onResults |= tabSeen;
            if (!onResults && enters < 2)
            {
                enters++;
                log.Add(enters == 1 ? "还停在搜索联想下拉，补敲回车进结果页" : $"仍未进结果页，再补一次回车（第 {round + 1} 轮）");
                services.Input!.SendHotkey("enter");
            }
            else if (round == 0) log.Add("已在结果页，等单曲列表渲染…");
            await Task.Delay(2000, ct);
        }
        log.Add($"警告：等了 {rounds} 轮列表仍未渲染，下面读到的候选可能不是完整单曲列表");
    }

    /// <summary>一次 OCR 同时判四件事：单曲分区「播放全部」、结果页页签「单曲」、列表关键词行、网易云自己的网络错误页。</summary>
    internal static (bool PlayAll, bool TabSeen, bool RowSeen, bool NetworkError) ScanResults(
        ToolServices services, RectI ocrRect, List<string> keywords)
    {
        try
        {
            var items = services.Agent!.OcrRegion(services.Capture!.CaptureRegionPng(ocrRect)) ?? new List<OcrItem>();
            var playAll = items.Any(it => IsPlayAllButton(it, ocrRect));
            var tabSeen = items.Any(it => it.Confidence >= 0.5
                && it.Text.Replace(" ", "").Contains("单曲", StringComparison.Ordinal));
            var rowSeen = items.Any(it => it.Confidence >= 0.6 && InListBand(ocrRect, it)
                && keywords.Any(k => it.Text.Contains(k, StringComparison.OrdinalIgnoreCase)));
            var networkError = items.Any(it => it.Confidence >= 0.5
                && (it.Text.Replace(" ", "").Contains("网络似乎有问题", StringComparison.Ordinal)
                    || it.Text.Replace(" ", "").Contains("网络诊断", StringComparison.Ordinal)));
            return (playAll, tabSeen, rowSeen, networkError);
        }
        catch { return (true, true, true, false); } // OCR 本身读不到时不该把流程卡在重试里
    }

    /// <summary>
    /// 可读列表带：顶部搜索区（含联想下拉）之下、底部「正在播放」条之上。
    /// 底部播放条常驻上一首歌的歌名+歌手，不排掉就会变成假候选——真实日志里唯一那条
    /// 「G.E.M.邓紫棋」就是这么来的，双击它什么也不会发生。
    /// </summary>
    internal static bool InListBand(RectI r, OcrItem it)
    {
        if (it.Box.Length < 8) return false;
        var cy = r.Y + (it.Box[1] + it.Box[3]) / 2;
        return cy >= r.Y + 150 && cy <= BandBottom(r);
    }

    private static int BandBottom(RectI r) =>
        r.Height >= 400 ? r.Y + r.Height - 100 : r.Y + r.Height;

    // ---------- 候选 ----------

    /// <summary>网易云列表把歌名与「歌手-专辑」排成上下两行 OCR——单行匹配看不到歌手。把纵相邻（12~42px）的行合并成一个候选。</summary>
    private static List<(OcrItem Item, string Text)> MergeAdjacentRows(List<OcrItem> items, SongQuery query, RectI searchRect)
    {
        var eligible = items.Where(it => it.Confidence >= 0.6 && it.Text.Length >= 2
            && !it.Text.Contains("搜索") && !it.Text.Contains("抖音") && !it.Text.Contains("百度")
            && !System.Text.RegularExpressions.Regex.IsMatch(it.Text, @"^(歌单|专辑|歌手|MV|视频|播客|声音|云圈|用户|Mlog|评论)"))
            .Where(it => InListBand(searchRect, it))
            .ToList();

        var units = eligible.Select(it => (Item: it, Text: it.Text)).ToList();
        var merged = new List<(OcrItem Item, string Text)>();
        var consumed = new HashSet<OcrItem>();
        foreach (var a in units)
        {
            if (consumed.Contains(a.Item)) continue;
            var aSong = query.SongKeywords.Any(k => a.Text.Contains(k, StringComparison.OrdinalIgnoreCase));
            var aArtist = query.ArtistKeywords.Any(k => a.Text.Contains(k, StringComparison.OrdinalIgnoreCase));
            if (aSong && !aArtist || !aSong && aArtist)
            {
                // 自己缺歌手或缺歌名 → 找纵相邻（12~42px、且横向同列）补齐。
                // x 邻接必须收紧：综合页是双列布局，右列标题与左列歌手行纵距只有 ~30px，
                // 用「半屏宽」当 guard 会让「唯一(cover:邓紫棋)」误吸左列的「G.E.M.邓紫棋」
                // → 出现两个假强候选 → 流程误判 AMBIGUOUS 停下来不播放（用户实测截图定位）
                var cyA = searchRect.Y + (a.Item.Box[1] + a.Item.Box[3]) / 2;
                var cxA = (a.Item.Box[0] + a.Item.Box[2]) / 2;
                var xTolerance = Math.Min(searchRect.Width * 0.25, 300);
                // partner 必须补上 a 缺的那一半，且**不带 a 已有的那一半**：
                // 搜索联想下拉每行都是「歌名—歌手」，只缺歌名（OCR 常把「唯一」吞成「唯」），
                // 不加这条 guard 就会把相邻两行联想词粘成「Q唯—邓紫棋dj Q唯—邓紫棋时光音乐会」这种怪物候选。
                var partner = units.FirstOrDefault(b =>
                    !consumed.Contains(b.Item) && !ReferenceEquals(b.Item, a.Item)
                    && Math.Abs((searchRect.Y + (b.Item.Box[1] + b.Item.Box[3]) / 2) - cyA) is >= 12 and <= 42
                    && Math.Abs((b.Item.Box[0] + b.Item.Box[2]) / 2 - cxA) < xTolerance
                    && (aSong
                        ? query.ArtistKeywords.Any(k => b.Text.Contains(k, StringComparison.OrdinalIgnoreCase))
                          && !query.SongKeywords.Any(k => b.Text.Contains(k, StringComparison.OrdinalIgnoreCase))
                        : query.SongKeywords.Any(k => b.Text.Contains(k, StringComparison.OrdinalIgnoreCase))
                          && !query.ArtistKeywords.Any(k => b.Text.Contains(k, StringComparison.OrdinalIgnoreCase))));
                if (partner.Item is not null)
                {
                    // 歌名行在上 → 以上一行坐标为点击点
                    var (top, bottom) = (searchRect.Y + (a.Item.Box[1] + a.Item.Box[3]) / 2) <= (searchRect.Y + (partner.Item.Box[1] + partner.Item.Box[3]) / 2)
                        ? (a, partner) : (partner, a);
                    merged.Add((top.Item, top.Text + " " + bottom.Text));
                    consumed.Add(a.Item);
                    consumed.Add(partner.Item);
                    continue;
                }
            }
            merged.Add(a);
            consumed.Add(a.Item);
        }
        return merged;
    }

    /// <summary>
    /// 搜索联想下拉把放大镜图标 OCR 成一个拉丁字母贴在行首（真实日志：「Q唯—邓紫棋dj」）。
    /// 只在它紧跟中文时剥掉——正常歌名不会「一个字母+汉字」开头。
    /// </summary>
    internal static string StripIconNoise(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"^[Q◇◎○●□■◇◆](?=[\u4e00-\u9fa5])", "");

    /// <summary>
    /// 非原唱版本标记：伴奏/DJ/MV/钢琴版/0.8 倍速/现场……。这些**永远不该被自动播放**——
    /// 用户要的是原唱，播了「唯一—邓紫棋钢琴版」比不播更糟（真实日志里 4 个候选全是这类变体）。
    /// 注意 .NET 的 `\b` 把汉字也算词字符，「棋dj」之间没有边界，所以英文标记用「前后不是英数」判定。
    /// </summary>
    internal static bool IsVersionTake(string text)
    {
        var t = text.Replace(" ", "");
        if (System.Text.RegularExpressions.Regex.IsMatch(t,
                @"伴奏|纯音乐|纯音|无伴奏|翻唱|现场|演唱会|音乐会|钢琴版|吉他版|古筝版|二胡版|笛子版|八音盒|音乐盒|卡点|慢速|加速|音效|合奏|合拍|消音|消原音|铃声|彩铃|片段|试音"))
            return true;
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"\d\.\d")) return true; // 0.8 / 1.5 倍速版
        return System.Text.RegularExpressions.Regex.IsMatch(t,
            @"(?<![A-Za-z0-9])(dj|remix|live|mv|cover|edit|nightcore|slowed)(?![A-Za-z0-9])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// OCR 搜索结果 → 候选条目。只在网易云窗口矩形内找（全屏 OCR 会被旁边窗口/搜索框残留词欺骗——真实发生过）；
    /// 排除顶部搜索区与「歌单/专辑/MV」分类卡片。
    /// 歌手-歌名分离匹配：「唯一(cover:邓紫棋)」是别人翻唱邓紫棋——把 cover 括号段剔除后再判歌手命中，
    /// 防 cover 翻唱被当成歌手本人（真实冒烟发现）。
    /// 纵向行合并：歌名行+歌手行上下相邻排布（真实冒烟发现），合并后才能看到「歌名+歌手」全命中。
    /// 匹配分级：强=歌名且歌手都命中；中=≥2 关键词；弱=任一命中。
    /// </summary>
    public static List<Candidate> FindCandidates(List<OcrItem> items, SongQuery query, RectI searchRect)
    {
        var candidates = new List<Candidate>();
        foreach (var grade in new[] { "strong", "medium", "weak" })
        {
            foreach (var (item, rawText) in MergeAdjacentRows(items, query, searchRect))
            {
                var text = StripIconNoise(rawText);
                if (text.Length < 2) continue;
                if (text.Contains("搜索") || text.Contains("抖音") || text.Contains("百度")) continue;
                if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^(歌单|专辑|歌手|MV|视频|播客|声音|云圈|用户|Mlog|评论)")) continue;
                var cy = item.Box.Length >= 8 ? searchRect.Y + (item.Box[1] + item.Box[3]) / 2 : 0;
                if (cy <= 0) continue; // 无坐标的行不做（也无法去重）

                // cover/原唱/翻唱 段剔除：「唯一(cover:邓紫棋)」「稻香(原唱：周杰伦)」里的名字都不是演唱者本人
                var textNoCover = System.Text.RegularExpressions.Regex.Replace(text,
                    @"(?:cover|原唱|翻唱)[（(:\：]?[^）)]*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var songHit = query.SongKeywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
                var artistHit = query.ArtistKeywords.Any(k => textNoCover.Contains(k, StringComparison.OrdinalIgnoreCase));
                var hits = query.AllKeywords.Count(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
                var versioned = IsVersionTake(text);

                var ok = grade switch
                {
                    "strong" => songHit && artistHit && !versioned,
                    "medium" => hits >= 2 && !versioned,
                    _ => hits >= 1,
                };
                if (!ok) continue;
                if (candidates.Any(c => Math.Abs(c.Y - cy) < 10)) continue; // 同一行只留一条
                var tx = item.Box.Length >= 8 ? searchRect.X + (item.Box[0] + item.Box[2]) / 2 : 0;
                candidates.Add(new Candidate(text, tx, cy, hits, songHit, artistHit, versioned));
            }
            if (candidates.Count > 0) break;
        }
        return candidates;
    }

    public static async Task<List<Candidate>> SearchAsync(
        ToolServices services, SongQuery query, List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var (ocrRect, _, error) = await EnsureAppAsync(services, log, progress, ct);
        if (error is not null)
        {
            log.Add(error);
            return [];
        }
        await TypeSearchAsync(services, ocrRect, query.SearchText, query.AllKeywords, log, progress, ct);
        return await OcrCandidatesAsync(services, ocrRect, query, log, progress, ct);
    }

    /// <summary>OCR 搜索结果 → 候选（两次尝试，中间等 2.5s 等渲染）。</summary>
    public static async Task<List<Candidate>> OcrCandidatesAsync(
        ToolServices services, RectI ocrRect, SongQuery query, List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var capture = services.Capture!;
        var agent = services.Agent!;
        List<Candidate> candidates = [];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) await Task.Delay(2500, ct);
            var png = capture.CaptureRegionPng(ocrRect);
            var items = agent.OcrRegion(png) ?? new List<OcrItem>();
            var found = FindCandidates(items, query, ocrRect);
            if (found.Count > 0)
            {
                if (attempt > 0) log.Add($"第 {attempt + 1} 次 OCR 命中 {found.Count} 个候选");
                return found;
            }
        }
        log.Add("OCR 两轮均未命中候选（短歌名可能漏识别）");
        return candidates;
    }

    /// <summary>「播放」按钮识别：单曲分区头位置（窗口顶部下方 150~420px），文字精确为 播放/播放全部。</summary>
    internal static bool IsPlayAllButton(OcrItem it, RectI searchRect)
    {
        if (it.Confidence < 0.6 || it.Box.Length < 8) return false;
        var t = it.Text.Trim();
        if (t is not ("播放" or "播放全部")) return false;
        var cy = searchRect.Y + (it.Box[1] + it.Box[3]) / 2;
        return cy >= searchRect.Y + 150 && cy <= searchRect.Y + 420; // 单曲分区头位置
    }

    /// <summary>
    /// 「播放全部」快车道：综合搜索页单曲分区的「播放」按钮——单曲列表第一首即搜索最佳匹配
    /// （网易云自己排的相关性，比 OCR 逐行匹配可靠；短歌名如「唯一」OCR 常漏识别，精确匹配反而无候选——真实冒烟）。
    /// 点击后三重验证；未通过返回 false 走精确候选兜底。
    /// </summary>
    public static async Task<(bool Clicked, bool Verified, string Verify)> TryPlayAllFastLaneAsync(
        ToolServices services, RectI ocrRect, RectI winRect, SongQuery query,
        List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var capture = services.Capture!;
        var agent = services.Agent!;
        var input = services.Input!;
        OcrItem? button = null;
        try
        {
            var png = capture.CaptureRegionPng(ocrRect);
            var items = agent.OcrRegion(png) ?? new List<OcrItem>();
            button = items.FirstOrDefault(it => IsPlayAllButton(it, ocrRect));
        }
        catch { }
        if (button is null)
        {
            log.Add("未找到单曲分区「播放全部」按钮，走精确候选");
            return (false, false, "");
        }
        var px = ocrRect.X + (button.Box[0] + button.Box[2]) / 2;
        var py = ocrRect.Y + (button.Box[1] + button.Box[3]) / 2;
        input.Click(px, py);
        log.Add($"点击「{button.Text.Trim()}」全部 ({px},{py})");
        await Task.Delay(3500, ct);
        var verdict = await VerifyPlayingAsync(services, query.AllKeywords, winRect, ct);
        log.Add(verdict.Verify);
        return (true, verdict.Ok, verdict.Verify);
    }

    /// <summary>
    /// 完整配方（vision.agent 的音乐任务委托到这里，行为与原 TryPlayMusicRecipe 一致）：
    /// 启动+激活 → 搜索 → 「播放全部」快车道 → 精确条目双击 → 三重验证。
    /// appAlias/procName 可换成 QQ音乐（同一套几何假设）。
    /// </summary>
    public static async Task<ToolResult?> TryFullRecipeAsync(
        ToolServices services, string task, List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct,
        string appAlias = AppAlias, string procName = ProcName)
    {
        var agent = services.Agent;
        var capture = services.Capture;
        var input = services.Input;
        if (agent is null || capture is null || input is null) return null;
        if (!agent.EnsureAlive()) return null;

        var query = ParseSongQuery(task);
        if (query.AllKeywords.Count == 0) return null;
        var keywords = query.AllKeywords;

        progress?.Report(new ToolProgress { Message = $"播放音乐流程：启动 {appAlias}…" });
        var (ocrRect, winRect, ensureError) = await EnsureAppAsync(services, log, progress, ct, appAlias, procName);
        if (ensureError is not null)
        {
            log.Add(ensureError);
            return null; // vision.agent 兜底路径：无法确保前台就交回上层，不盲跑
        }

        // 2) 搜索（搜索词=「歌名 歌手」，不是整句任务）
        await TypeSearchAsync(services, ocrRect, query.SearchText, keywords, log, progress, ct);

        // 2.5) 快车道：单曲分区「播放全部」
        try
        {
            var (clicked, verified, verify) = await TryPlayAllFastLaneAsync(
                services, ocrRect, winRect, query, log, progress, ct);
            if (clicked && verified)
                return new ToolResult
                {
                    Success = true,
                    Message = $"已播放「{query.SearchText}」。\n执行轨迹：\n" + string.Join("\n", log),
                    OutputFiles = new(),
                    Data = new() { ["steps"] = log.Count },
                };
        }
        catch { }

        // 3) 精确候选（两次尝试）
        var candidates = await OcrCandidatesAsync(services, ocrRect, query, log, progress, ct);
        if (candidates.Count == 0)
        {
            log.Add("搜索结果里没找到目标条目（OCR 未命中）");
            return new ToolResult
            {
                Success = false,
                Message = $"已在 {appAlias} 完成搜索「{query.SearchText}」，但未能自动定位播放条目。\n执行轨迹：\n" + string.Join("\n", log),
                Error = "未找到目标条目",
            };
        }
        // 最强候选优先：歌名+歌手都命中 > 命中数多
        var best = candidates
            .OrderByDescending(c => c.SongHit && c.ArtistHit)
            .ThenByDescending(c => c.Hits)
            .First();

        // 4) 双击播放 + 5) 三重验证
        var verdict = await PlayCandidateAsync(services, best, keywords, winRect, log, progress, ct);
        return new ToolResult
        {
            Success = verdict.Ok,
            Message = (verdict.Ok
                ? $"已播放「{best.Title}」。"
                : $"已搜索并双击「{best.Title}」，但未确认播放成功（{verdict.Verify}）。可在播放器里手动确认或让我重试。")
                + "\n执行轨迹：\n" + string.Join("\n", log),
            OutputFiles = new List<string>(),
            Data = new() { ["steps"] = log.Count },
        };
    }

    // ---------- 播放 + 验证 ----------

    /// <summary>
    /// 播放前确认：唯一「歌名+歌手都命中」的强候选才自动播放；
    /// 多个强候选或只有弱命中 → 返回 null（由调用方列出候选让用户选择，不猜）。
    /// 非原唱版本（伴奏/DJ/钢琴版/0.8 倍速…）永不自动播，宁可问一句也不播错。
    /// </summary>
    public static Candidate? PickAutoPlayable(List<Candidate> candidates)
    {
        var strong = candidates.Where(c => c.SongHit && c.ArtistHit && !c.Versioned).ToList();
        return strong.Count == 1 ? strong[0] : null;
    }

    public static async Task<(bool Ok, string Verify)> PlayCandidateAsync(
        ToolServices services, Candidate candidate, List<string> keywords, RectI winRect,
        List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new ToolProgress { Message = $"双击播放：{candidate.Title}" });
        services.Input!.Click(candidate.X, candidate.Y); // 选中
        await Task.Delay(400, ct);
        services.Input!.Click(candidate.X, candidate.Y, doubleClick: true);
        await Task.Delay(4000, ct);
        log.Add($"双击「{candidate.Title}」({candidate.X},{candidate.Y})");
        var verdict = await VerifyPlayingAsync(services, keywords, winRect, ct);
        log.Add(verdict.Verify);
        return verdict;
    }

    /// <summary>
    /// 播放验证（三重，从快到慢、从可骗到不可骗）：
    /// ① SMTC 快路径（只作确认——网易云默认不同步，曾把「正在播」误判成失败）；
    /// ② 底部播放条出现目标关键词 = 歌加载对了；
    /// ③ 声卡峰值 &gt; 0 = 物理上真在出声。「歌名对 + 声卡在响」才算成功。
    /// </summary>
    public static async Task<(bool Ok, string Verify)> VerifyPlayingAsync(
        ToolServices services, List<string> keywords, RectI winRect, CancellationToken ct)
    {
        var capture = services.Capture!;
        var agent = services.Agent!;
        var np = await MediaSessionService.GetNowPlayingAsync();
        if (np.Playing && keywords.Any(k => np.Title.Contains(k, StringComparison.OrdinalIgnoreCase)
                                          || np.Artist.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return (true, $"系统媒体会话确认正在播放：{np.Title} - {np.Artist}");

        string? hit = null;
        try
        {
            var rect = winRect.IsEmpty ? capture.GetVirtualScreenRect() : winRect;
            var strip = BottomStrip(rect);
            var bottomText = OcrTextSafe(capture, agent, capture.CaptureRegionPng(strip));
            hit = keywords.FirstOrDefault(k => bottomText.Contains(k, StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        if (hit is null)
        {
            var note = np.Title.Length > 0
                ? np.Playing ? $"媒体会话在播别的歌（{np.Title}）" : $"媒体会话显示暂停（{np.Title}）"
                : "底部播放条未见目标歌曲";
            return (false, note);
        }

        var peak = await AudioPeak.SampleMaxAsync(ct: ct);
        if (peak < 0)
            return (true, $"底部播放条已显示「{hit}」（声卡峰值不可用，无法二次确认）");
        return peak > 0.005
            ? (true, $"底部播放条显示「{hit}」且系统有声音输出（峰值 {peak:F2}）")
            : (false, $"播放条已加载「{hit}」但系统无声音输出（可能被暂停，或音量为零）");
    }

    public static string OcrTextSafe(IScreenCapture capture, IAgentApi agent, byte[] png)
    {
        try
        {
            var items = agent.OcrRegion(png);
            return items is null ? "" : string.Join(" ", items.Select(i => i.Text));
        }
        catch { return ""; }
    }

    public static RectI BottomStrip(RectI rect)
    {
        var h = Math.Max(80, rect.Height * 25 / 100);
        return new RectI(rect.X, rect.Bottom - h, rect.Width, h);
    }

    public static RectI GetForegroundWindowRectOrDefault(ToolServices services) =>
        WindowRectOf(GetForegroundWindow(), services);

    /// <summary>窗口矩形（裁剪到虚拟屏）。最小化时窗口在 -32000，会得到空矩形——调用方据此判失败。</summary>
    public static RectI WindowRectOf(IntPtr hwnd, ToolServices services)
    {
        try
        {
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r) && r.Right - r.Left > 0)
            {
                var vs = services.Capture!.GetVirtualScreenRect();
                return new RectI(
                    Math.Max(r.Left, vs.X), Math.Max(r.Top, vs.Y),
                    Math.Min(r.Right, vs.Right) - Math.Max(r.Left, vs.X),
                    Math.Min(r.Bottom, vs.Bottom) - Math.Max(r.Top, vs.Y));
            }
        }
        catch { }
        return default;
    }

    /// <summary>
    /// 目标窗口是不是这个点**真正可见**的那一层。键盘前台抢不到时（IDE / ChatGPT 这类应用会立刻把焦点抢回去，
    /// 真机 2026-09-24 复现：网易云明明已经置顶在屏幕上，`GetForegroundWindow` 却始终报别的进程），
    /// 而 OCR 与点击真正依赖的只是"这块像素是它的"——所以用命中测试代替焦点判定，不是放宽安全，是换了正确的判据。
    /// </summary>
    internal static bool IsTopmostAt(RectI r, IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || r.IsEmpty || r.Width < 200 || r.Height < 200) return false;
        try
        {
            var hit = WindowFromPoint(new POINT32(r.X + r.Width / 2, r.Y + r.Height / 2));
            return hit != IntPtr.Zero && GetAncestor(hit, GA_ROOT) == hwnd;
        }
        catch { return false; }
    }

    // ---------- Win32 ----------

    public static void ActivateWindowOf(string procName)
    {
        try
        {
            var proc = Process.GetProcessesByName(procName).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (proc is not null) ForceForeground(proc.MainWindowHandle);
        }
        catch { }
    }

    public static bool IsForegroundProcess(string procName)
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

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT32 { public int X; public int Y; public POINT32(int x, int y) { X = x; Y = y; } }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT32 pt);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private const uint GA_ROOT = 2;

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Win32Rect rect);

    /// <summary>
    /// 小秘/CLI 通常不是前台进程，直接 SetForegroundWindow 会被前台锁拒绝。三级策略：
    /// ① AttachThreadInput 绕锁；② TOPMOST 切换（先置顶再取消，绕过前台锁——控制台进程的
    /// AttachThreadInput 不总是有效，真实踩坑）；③ SwitchToThisWindow。先还原最小化窗口。
    /// </summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        try
        {
            if (GetForegroundWindow() == hwnd) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
            var cur = GetCurrentThreadId();
            var foreThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            _ = AttachThreadInput(foreThread, cur, true);
            _ = ShowWindow(hwnd, SW_SHOW);
            _ = SetForegroundWindowNative(hwnd);
            _ = SetActiveWindow(hwnd);
            _ = AttachThreadInput(GetWindowThreadProcessId(GetForegroundWindow(), out _), cur, false);

            if (GetForegroundWindow() != hwnd)
            {
                // ② TOPMOST 切换
                _ = SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                Thread.Sleep(60);
                _ = SetForegroundWindowNative(hwnd);
                _ = SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            }
            if (GetForegroundWindow() != hwnd)
            {
                // ③ SwitchToThisWindow（未公开 API，真实有效）
                Thread.Sleep(60);
                SwitchToThisWindow(hwnd, true);
            }
        }
        catch { }
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);
    private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;
    private const int SW_SHOW = 5, SW_RESTORE = 9;
}

// ================= netmusic.* 工具 =================

public sealed class NetmusicSearchTool : QiangToolBase
{
    public NetmusicSearchTool(ToolServices s) : base(s) { }
    public override string Id => "netmusic.search";
    public override string Name => "网易云搜索";
    public override string Description => "在网易云音乐搜索歌曲，返回候选列表（不自动播放）。候选含标题与命中度。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => Services.Agent is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        var capture = Services.Capture;
        var input = Services.Input;
        if (agent is null || capture is null || input is null) return NeedPlatform("截图/输入/识别组件");
        if (!agent.EnsureAlive()) return ToolResult.Fail("需要内置识别组件。请重启强哥小秘后再试。");

        var task = r.GetParam<string?>("task", null) ?? r.UserText ?? "";
        var raw = r.GetParam<string?>("query", null) ?? task;
        if (string.IsNullOrWhiteSpace(raw)) return ToolResult.Fail("缺少要搜索的歌名（query 参数）。");
        var query = NeteaseFlow.ParseSongQuery(raw!);

        var log = new List<string>();
        var candidates = await NeteaseFlow.SearchAsync(Services, query, log, progress, ct);
        var trace = "\n执行轨迹：\n" + string.Join("\n", log);
        if (candidates.Count == 0)
            return ToolResult.Fail($"已完成搜索「{query.SearchText}」，但 OCR 没有命中候选条目。{trace}");
        return new ToolResult
        {
            Success = true,
            Message = $"搜索「{query.SearchText}」得到 {candidates.Count} 个候选：\n"
                    + string.Join("\n", candidates.Take(8).Select((c, i) =>
                        $"{i + 1}. {c.Title}（{(c.SongHit && c.ArtistHit ? "歌名+歌手全命中" : $"命中 {c.Hits}")}）")),
            Data = new()
            {
                ["candidates"] = candidates.Select(c => new Dictionary<string, object?>
                    { ["title"] = c.Title, ["x"] = c.X, ["y"] = c.Y, ["hits"] = c.Hits,
                      ["song_hit"] = c.SongHit, ["artist_hit"] = c.ArtistHit }).ToList(),
                ["search_text"] = query.SearchText,
                ["artist"] = query.Artist,
                ["song"] = query.Song,
            },
        };
    }
}

public sealed class NetmusicPlayTool : QiangToolBase
{
    public NetmusicPlayTool(ToolServices s) : base(s) { }
    public override string Id => "netmusic.play";
    public override string Name => "网易云播放";
    public override string Description => "搜索并播放歌曲。唯一强匹配自动播放（LOW 风险不弹确认）；多个候选时列出让用户选择，不猜。";
    public override RiskLevel Risk => RiskLevel.Low; // 播放属于 LOW（提示词第十六节）
    public override bool CanExecute(ToolRequest r) => Services.Agent is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        var capture = Services.Capture;
        var input = Services.Input;
        if (agent is null || capture is null || input is null) return NeedPlatform("截图/输入/识别组件");
        if (!agent.EnsureAlive()) return ToolResult.Fail("需要内置识别组件。请重启强哥小秘后再试。");

        var task = r.GetParam<string?>("task", null) ?? r.UserText ?? "";
        var raw = r.GetParam<string?>("query", null) ?? task;
        var confirmedTitle = r.GetParam<string?>("candidate", null) ?? r.GetParam<string?>("title", null);
        if (string.IsNullOrWhiteSpace(raw) && string.IsNullOrWhiteSpace(confirmedTitle))
            return ToolResult.Fail("缺少歌名（如：播放 邓紫棋的唯一）。");

        // 歌手-歌名语义解析：「邓紫棋的唯一」→ 搜索词「唯一 邓紫棋」+ 关键词分离
        var query = NeteaseFlow.ParseSongQuery(string.IsNullOrWhiteSpace(raw) ? confirmedTitle! : raw!);
        var log = new List<string>();

        var (ocrRect, winRect, ensureError) = await NeteaseFlow.EnsureAppAsync(Services, log, progress, ct);
        if (ensureError is not null)
            return new ToolResult
            {
                Success = false,
                Error = "WINDOW_NOT_FOUND",
                Message = ensureError,
                Data = new() { ["error_code"] = "WINDOW_NOT_FOUND" },
            };
        await NeteaseFlow.TypeSearchAsync(Services, ocrRect, query.SearchText, query.AllKeywords, log, progress, ct);

        // ① 快车道：点单曲分区「播放全部」（第一首即搜索最佳匹配）。
        //    短歌名（如「唯一」）OCR 常漏识别，精确候选反而找不到——这条是被验证过 17.6s 成功的主路径
        if (string.IsNullOrWhiteSpace(confirmedTitle))
        {
            var (clicked, verified, verify) = await NeteaseFlow.TryPlayAllFastLaneAsync(
                Services, ocrRect, winRect, query, log, progress, ct);
            if (clicked && verified)
                return ToolResult.Ok($"已播放「{query.SearchText}」。\n验证：{verify}\n执行轨迹：\n" + string.Join("\n", log));
            if (clicked)
                log.Add("播放全部未通过验证，改走精确候选（避免播错版本）");
        }

        // ② 精确候选：OCR 找「歌名+歌手」行（cover/原唱已剔除、纵向行合并）
        var candidates = await NeteaseFlow.OcrCandidatesAsync(Services, ocrRect, query, log, progress, ct);
        if (candidates.Count == 0)
            return ToolResult.Fail($"已在 {NeteaseFlow.AppAlias} 完成搜索「{query.SearchText}」，但 OCR 没有命中候选条目。\n执行轨迹：\n" + string.Join("\n", log));

        NeteaseFlow.Candidate? pick;
        if (!string.IsNullOrWhiteSpace(confirmedTitle))
        {
            pick = candidates.FirstOrDefault(c => c.Title.Contains(confirmedTitle!, StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault();
            log.Add($"用户指定播放「{confirmedTitle}」");
        }
        else
        {
            pick = NeteaseFlow.PickAutoPlayable(candidates);
        }

        if (pick is null)
        {
            // 不唯一 → 返回候选请求选择，不默认播第一个（提示词第十节要求）。
            // 必须同时登记挂起候选：否则用户回「第2个」时没有任何东西能接住，
            // 这份列表就成了死路（真实反馈：网易云播放「失效」了）。
            var options = candidates.Take(8)
                .Select(c => new PendingOption(c.Title,
                    new Dictionary<string, object?> { ["candidate"] = c.Title }))
                .ToList();
            PendingChoiceStore.Instance.Record(new PendingChoice
            {
                ToolId = "netmusic.play",
                BaseParameters = new Dictionary<string, object?> { ["task"] = query.SearchText },
                Options = options,
            });
            return new ToolResult
            {
                Success = false,
                Error = "AMBIGUOUS",
                Message = $"搜索「{query.SearchText}」"
                        + (candidates.All(c => c.Versioned)
                            ? "只找到伴奏/DJ/翻唱这类版本，没有原唱，所以没替你播。"
                            : "没能确定就是原唱那一首，所以没替你播。")
                        + $"对我说「第 2 个」就播那首：\n"
                        + string.Join("\n", options.Select((o, i) =>
                        {
                            var c = candidates[i];
                            return $"{i + 1}. {TruncateTitle(c.Title)}（{(c.SongHit && c.ArtistHit ? "歌名+歌手全命中" : $"命中 {c.Hits}")}{(c.Versioned ? "·非原唱版本" : "")}）";
                        })),
                Data = new()
                {
                    ["error_code"] = "AMBIGUOUS",
                    ["needs_user_input"] = true,
                    ["candidates"] = candidates.Select(c => new Dictionary<string, object?>
                        { ["title"] = c.Title, ["hits"] = c.Hits, ["song_hit"] = c.SongHit, ["artist_hit"] = c.ArtistHit }).ToList(),
                    ["trace"] = string.Join("\n", log),
                },
            };
        }

        var verdict = await NeteaseFlow.PlayCandidateAsync(Services, pick, query.AllKeywords, winRect, log, progress, ct);
        var trace = "\n执行轨迹：\n" + string.Join("\n", log);
        return verdict.Ok
            ? ToolResult.Ok($"已播放「{pick.Title}」。\n验证：{verdict.Verify}{trace}")
            : new ToolResult
            {
                Success = false,
                Error = $"播放未确认（{verdict.Verify}）",
                Message = $"已双击「{pick.Title}」，但未确认播放成功：{verdict.Verify}。可在播放器里手动确认或让我重试。{trace}",
            };
    }

    /// <summary>候选标题是 OCR 拼出来的行，可能很长；气泡窄，留前 26 字足够认歌。</summary>
    private static string TruncateTitle(string title) =>
        title.Length <= 26 ? title : title[..26] + "…";
}

public sealed class NetmusicControlTool : QiangToolBase
{
    private readonly string _action;
    public NetmusicControlTool(ToolServices s, string id, string name, string description, string action) : base(s)
    {
        _action = action;
        Id = id;
        Name = name;
        Description = description;
    }
    public override string Id { get; }
    public override string Name { get; }
    public override string Description { get; }
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var input = Services.Input;
        if (input is null) return Task.FromResult(NeedPlatform("输入服务"));
        byte vk = _action switch
        {
            "pause" or "play_pause" => 0xB3, // VK_MEDIA_PLAY_PAUSE
            "next" => 0xB0,
            "prev" => 0xB1,
            _ => 0,
        };
        if (vk == 0) return Task.FromResult(ToolResult.Fail($"未知动作 {_action}"));
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
        var said = _action switch
        {
            "next" => "已切到下一首。",
            "prev" => "已切到上一首。",
            _ => "已切换播放/暂停。",
        };
        return Task.FromResult(ToolResult.Ok(said));
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}

public sealed class NetmusicVerifyTool : QiangToolBase
{
    public NetmusicVerifyTool(ToolServices s) : base(s) { }
    public override string Id => "netmusic.verify_playing";
    public override string Name => "验证播放状态";
    public override string Description => "客观验证网易云是否在播目标歌曲（SMTC + 底部播放条 + 声卡峰值三重证据）。";
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanExecute(ToolRequest r) => Services.Agent is not null && Services.Capture is not null;

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var agent = Services.Agent;
        if (agent is null || !agent.EnsureAlive()) return ToolResult.Fail("需要内置识别组件。");
        var query = r.GetParam<string?>("query", null) ?? r.UserText ?? "";
        var keywords = NeteaseFlow.ParseSongQuery(query).AllKeywords;
        if (keywords.Count == 0) return ToolResult.Fail("缺少 query 参数（歌名或歌手）。");
        var winRect = NeteaseFlow.GetForegroundWindowRectOrDefault(Services);
        var (ok, verify) = await NeteaseFlow.VerifyPlayingAsync(Services, keywords, winRect, ct);
        return new ToolResult
        {
            Success = ok,
            Error = ok ? null : "NOT_PLAYING",
            Message = verify,
            Data = new() { ["evidence"] = verify },
        };
    }
}
