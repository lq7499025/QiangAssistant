using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 微信 Skill 工具集（HIGH 风险边界清晰）：
///   wechat.find_contact   搜索联系人 → 候选（LOW）
///   wechat.open_chat      打开指定联系人聊天（LOW）
///   wechat.prepare_message 打开聊天 + 输入消息，但不发送（MEDIUM）
///   wechat.preview_message 读回输入框当前内容（LOW）
///   wechat.send_message   确认后发送 + 幂等保护 + 发送后验证（HIGH，SafetyChecker 按 send 升级）
///   wechat.verify_message_sent 验证聊天记录最后一条 == 消息（LOW）
/// 强制规则：不支持批量；联系人有多个候选时按微信「最常使用」的行序默认最上面那条（同名也一样），
/// 但必须把"替你选了谁"说清楚，且非唯一精确同名一律停在待确认（绝不猜着发送）；
/// 发送前有确认与幂等；遇登录墙/验证码暂停；
/// 不读 Cookie/密码；不使用私有协议；身份信息尽力展示（备注/昵称），拿不到就明说。
/// 实现说明：微信 3.x（WeUIClass）UIA 可读性尚可；4.x（Weixin.exe）自绘界面 → OCR 兜底。
/// </summary>
public static class WeChatFlow
{
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public const string AppId = "wechat";

    /// <summary>确保微信在前台；返回主窗口句柄。托盘态（hwnd=0）时重新拉起 exe 让单实例应用带出窗口。
    /// 返回 error 非 null 时调用方必须止损（最小化/离屏窗口会让后续 OCR 读错区域——真实事故）。</summary>
    public static async Task<(long Hwnd, string? Error)> EnsureForegroundAsync(ToolServices s, List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var resolver = s.AppResolver;
        if (resolver is null) return (0, "缺少应用管理服务");
        var desc = resolver.FindDescriptor(AppId);
        if (desc is null) return (0, "应用目录里没有微信");
        var match = resolver.FindRunning(desc);
        var hwnd = match.Found ? AppToolHelpers.PickBestWindow(s, match.Instances) : 0;

        // 托盘态：窗口不可见 → 拉起 exe（微信单实例会自己带出主窗口），再轮询等待
        if (hwnd == 0)
        {
            progress?.Report(new ToolProgress { Message = "微信在托盘/后台，唤出主窗口…" });
            if (!resolver.Launch(desc))
                return (0, null); // 无 hwnd 但非错误：调用方按「未找到窗口」处理
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(600, ct);
                match = resolver.FindRunning(desc);
                hwnd = match.Found ? AppToolHelpers.PickBestWindow(s, match.Instances) : 0;
                if (hwnd != 0) break;
            }
            if (hwnd == 0) return (0, null);
        }

        s.WindowManager?.Activate(hwnd);
        await Task.Delay(500, ct);

        // 状态校验用实时 IsIconic（DWM 边界在还原后有缓存滞后，会误报 -32000——真实踩坑）
        var state = s.WindowManager?.GetState(hwnd) ?? "closed";
        for (int i = 0; i < 3 && (state == "minimized" || state == "closed"); i++)
        {
            s.WindowManager?.Activate(hwnd); // Activate 内部会先 SW_RESTORE
            await Task.Delay(1000, ct);
            state = s.WindowManager?.GetState(hwnd) ?? "closed";
        }
        if (state == "minimized" || state == "closed")
            return (hwnd, "微信窗口处于最小化或异常位置，OCR 无法定位。请把微信窗口打开后重试。");

        // 前台确认-重试-诚实失败：键击和 OCR 都依赖微信真实在前台（CLI 控制台附加瞬间抢焦点——真实踩坑）
        var procNames = desc.ProcessNames.Length > 0 ? desc.ProcessNames : new[] { "weixin" };
        for (int i = 0; i < 3 && !procNames.Any(p => NeteaseFlow.IsForegroundProcess(p)); i++)
        {
            s.WindowManager?.Activate(hwnd);
            await Task.Delay(900, ct);
        }
        if (!procNames.Any(p => NeteaseFlow.IsForegroundProcess(p)))
            return (hwnd, "无法把微信带到前台（焦点被其他窗口占用）。请关闭抢焦点的窗口后重试。");

        log.Add($"微信窗口已激活（hwnd={hwnd}，状态={state}）");
        return (hwnd, null);
    }

    /// <summary>登录墙/验证码检测：OCR 关键词 + UIA 登录布局探测（微信 4.x 登录窗 AutomationId 含 login）。</summary>
    public static string? DetectLoginWall(ToolServices s, long hwnd)
    {
        // ① UIA：登录窗口的特征 AutomationId（login_layout_ 等）
        if (s.UiQuery is not null && hwnd != 0)
        {
            try
            {
                var nodes = s.UiQuery.Inspect(hwnd, 60);
                if (nodes.Any(n => (n.AutomationId ?? "").Contains("login", StringComparison.OrdinalIgnoreCase)
                                || (n.ClassName ?? "").Contains("login", StringComparison.OrdinalIgnoreCase)))
                    return "微信当前在登录界面（检测到登录窗口）。请扫码/确认登录后重试，小秘不会代填账号密码。";
            }
            catch { }
        }
        // ② OCR：登录/验证码关键词
        if (s.Capture is null || s.Agent is null) return null;
        try
        {
            if (hwnd == 0) return null;
            var items = s.Agent.OcrRegion(s.Capture.CaptureWindowPng(hwnd));
            if (items is null) return null;
            var text = string.Join(" ", items.Select(i => i.Text));
            foreach (var kw in new[] { "扫码登录", "进入微信", "登录二维码", "验证码", "重新登录", "已退出" })
                if (text.Contains(kw))
                    return $"检测到微信处于登录/验证状态（屏幕出现「{kw}」）。请人工完成登录后重试，小秘不会代填验证码。";
            return null;
        }
        catch { return null; }
    }

    /// <summary>界面噪声词（搜索面板里会出现但绝不是联系人）。</summary>
    private static readonly HashSet<string> ChromeNames = new(StringComparer.Ordinal)
    {
        "微信", "通讯录", "搜索", "返回", "取消", "清空", "朋友圈", "收藏", "设置", "聊天",
        "联系人", "好友", "新的朋友", "仅聊天", "添加朋友", "扫一扫", "收付款", "公众帐号", "公众号",
        "发消息", "音视频通话", "发消息", "语音", "视频", "文件传输", "登录", "扫码登录",
    };

    /// <summary>像不像联系人名/候选条目：非空、2~25 字、含文字、非纯符号、不在噪声表。</summary>
    private static bool PlausibleContactName(string? n)
    {
        if (string.IsNullOrWhiteSpace(n)) return false;
        var t = n.Trim();
        if (t.Length is < 2 or > 25) return false;
        if (ChromeNames.Contains(t)) return false;
        if (!t.Any(char.IsLetter)) return false;                       // 纯数字/符号
        if (t.StartsWith("C:\\") || t.StartsWith("http")) return false;
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^[\d\s%+.\-]+$")) return false;
        return true;
    }

    /// <summary>
    /// 搜索变体序列（用户方案：**全拼字母优先**——微信搜索按拼音匹配，搜 xiaole 不管联系人
    /// 是小乐/晓乐/小勒都能中，错别字/模糊音在搜索层直接消失）：
    /// ① 全拼各多音字组合（xiaole / xiaoyue…）；
    /// ② 原词（用户打对了字，或联系人名含特殊写法）；
    /// ③ 前两字（长名被语音截断时缩小目标）。
    /// </summary>
    internal static List<string> BuildSearchAttempts(string name)
    {
        var attempts = new List<string>();
        void Add(string? a)
        {
            if (!string.IsNullOrWhiteSpace(a) && !attempts.Contains(a, StringComparer.OrdinalIgnoreCase))
                attempts.Add(a.Trim());
        }
        var trimmed = name.Trim();
        if (PinyinHelper.Available && trimmed.Any(ch => ch is >= '\u4e00' and <= '\u9fff'))
        {
            var variants = Math.Min(PinyinHelper.MaxVariantCount(trimmed), 3); // 多音字组合上限 3 版
            for (int v = 0; v < variants; v++)
                Add(PinyinHelper.GetPinyinVariant(trimmed, v));
        }
        Add(trimmed);
        if (trimmed.Length > 2)
            Add(trimmed[..2]);
        return attempts;
    }

    /// <summary>
    /// OCR 自定位搜索框：搜索框占位符「搜索」本身就是坐标标记（自适应布局/缩放；
    /// 固定几何 0.07H 实测会点在框上方 20px 导致焦点没进框——真实踩坑）。
    /// 返回屏幕绝对坐标。
    /// </summary>
    public static (int X, int Y)? LocateSearchBox(ToolServices s, long hwnd)
    {
        if (s.Capture is null || s.Agent is null || hwnd == 0) return null;
        try
        {
            var rect = s.Capture.GetWindowRect(hwnd);
            if (rect.IsEmpty) return null;
            var rel = new RectI(0, (int)(rect.Height * 0.03), (int)(rect.Width * 0.4), (int)(rect.Height * 0.16));
            var items = s.Agent.OcrRegion(s.Capture.CaptureWindowSubPng(hwnd, rel)) ?? new();
            foreach (var it in items)
            {
                if (it.Box.Length < 8) continue;
                var t = it.Text.Trim().Replace(" ", "");
                if (t.Length == 0 || !(t.Contains("搜索") || t.Contains("搜素"))) continue;
                var cx = rect.X + rel.X + (it.Box[0] + it.Box[2]) / 2;
                var cy = rect.Y + rel.Y + (it.Box[1] + it.Box[3]) / 2;
                return (cx, cy);
            }
        }
        catch { }
        return null;
    }

    /// <summary>搜索浮层里的区块归属。</summary>
    internal enum PopupSection { Unknown, Contact, Group, Official, MiniProgram, ChatHistory, Web, Junk }

    /// <summary>
    /// 微信 4.x 搜索浮层的区块标题判定。
    /// **实测关键事实**：命中联系人时区块标题是「最常使用」而不是「联系人」——旧表里没有它，
    /// 于是区块标题被当成可选行参与 ↓ 计数，Enter 落到群聊/搜一搜行上（真实事故根因）。
    /// </summary>
    internal static PopupSection ClassifySectionHeader(string text)
    {
        var t = (text ?? "").Trim().Replace(" ", "");
        if (t.Length == 0) return PopupSection.Unknown;
        switch (t)
        {
            case "最常使用":
            case "联系人":
            case "好友":
            case "通讯录好友":
            // 实测：「文件传输助手」不在联系人区块，而在「功能」区块——它是对话对象而非好友，
            // 但同样打开的是一个聊天会话，所以归入可聊天区块（选哪一行仍由名字匹配决定，不会误选其他功能项）。
            case "功能":
                return PopupSection.Contact;
            case "群聊":
            case "群":
                return PopupSection.Group;
            case "公众号":
            case "公众帐号":
            case "订阅号":
            case "服务号":
            case "视频号":
                return PopupSection.Official;
            case "小程序":
                return PopupSection.MiniProgram;
            case "聊天记录":
            case "消息记录":
                return PopupSection.ChatHistory;
            case "更多":
            case "搜索网络结果":
            case "AI搜索":
            case "网页":
                return PopupSection.Web;
            case "文章":
            case "视频":
            case "直播":
            case "文档":
            case "笔记":
            case "朋友圈":
            case "表情":
                return PopupSection.Junk;
        }
        // 「网络查找微信号：xiaole」「查看全部(8)」「包含：小乐」都是行内前缀型标题/副行
        if (t.StartsWith("网络查找") || t.StartsWith("查看全部") || t.StartsWith("搜索网络")) return PopupSection.Web;
        return PopupSection.Unknown;
    }

    /// <summary>
    /// 是否是「一行结果」而非副行。副行 = 群聊/联系人行下方的第二行说明（「包含：小乐」），
    /// 微信 ↓ 导航不会停在副行上，计入序号就会多按一次 ↓（真实事故）。
    /// </summary>
    internal static bool IsSubLine(string text)
    {
        var t = (text ?? "").Trim().Replace(" ", "");
        return t.StartsWith("包含") || t.StartsWith("备注") || t.StartsWith("微信号") || t.StartsWith("昵称");
    }

    /// <summary>浮层里的一行 OCR 结果（y 为浮层图像内中心，Section 由上往下推进）。</summary>
    internal sealed record PopupRow(string Text, int Cy, int Cx, PopupSection Section, bool IsHeader, bool Selectable);

    /// <summary>
    /// 读取搜索浮层的全部行，并标注每行所属区块。整窗 OCR（不裁子区域）——
    /// 裁切带会随区块数量漂移，把「最常使用」标题切掉就退化成 Unknown。
    /// </summary>
    internal static List<PopupRow> ReadPopupRows(ToolServices s, long popup)
    {
        var rows = new List<PopupRow>();
        if (s.Capture is null || s.Agent is null || popup == 0) return rows;
        try
        {
            var items = s.Agent.OcrRegion(s.Capture.CaptureWindowPng(popup)) ?? new();
            var raw = items
                .Where(it => it.Box.Length >= 8 && it.Confidence >= 0.4)
                .Select(it => (Text: it.Text.Trim().Replace(" ", ""), Cy: (it.Box[1] + it.Box[3]) / 2, Cx: (it.Box[0] + it.Box[2]) / 2))
                .Where(x => x.Text.Length > 0)
                .OrderBy(x => x.Cy).ThenBy(x => x.Cx)
                .ToList();
            var section = PopupSection.Unknown;
            foreach (var r in raw)
            {
                var head = ClassifySectionHeader(r.Text);
                var isHeader = head != PopupSection.Unknown;
                if (isHeader) section = head;
                var selectable = !isHeader && !IsSubLine(r.Text) && r.Text.Length >= 2;
                rows.Add(new PopupRow(r.Text, r.Cy, r.Cx, section, isHeader, selectable));
            }
        }
        catch { }
        return rows;
    }

    /// <summary>
    /// 目标行在「可导航行」序列里的 1-based 序号（微信 ↓ 只在可选行之间移动，跳过标题与副行）。
    /// 找不到返回 0。
    /// </summary>
    internal static int SelectableOrdinal(List<PopupRow> rows, PopupRow target)
    {
        int n = 0;
        foreach (var r in rows)
        {
            if (!r.Selectable) continue;
            if (ReferenceEquals(r, target)) return n + 1;
            if (r.Cy >= target.Cy) continue;
            n++;
        }
        return 0;
    }

    /// <summary>
    /// 搜索联系人并返回候选（错别字/模糊音/语音偏差容忍）。
    /// 关键设计：**不做"包含子串"过滤**——微信自己的搜索是按拼音的，语音输入的同音错别字
    /// 微信能搜出来；我们把结果面板的条目全部读回（UIA 优先、OCR 兜底），
    /// 再用 ContactFuzzyMatcher（拼音+模糊音+编辑距离）对原始意图排序；一轮无果自动降级重试。
    /// </summary>
    public static async Task<(List<Dictionary<string, object?>> Candidates, string UsedQuery)> SearchContactsAsync(
        ToolServices s, long hwnd, string name, List<string> log, CancellationToken ct)
    {
        var input = s.Input!;
        var query = name.Trim();
        var pool = new List<(string Name, string Source)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attempts = BuildSearchAttempts(query);
        var ranked = new List<(string Name, double Score)>();
        var usedQuery = attempts.Count > 0 ? attempts[0] : query;

        // 预热：确保有一个打开的会话——微信 4.x 在「无会话占位符」状态下 Ctrl+F 不弹搜索窗（实测）。
        // 点聊天列表第一项打开任意会话（对结果无影响，只为让搜索可用）。
        var preRect = s.Capture.GetWindowRect(hwnd);
        if (!preRect.IsEmpty)
        {
            input.Click(preRect.X + (int)(preRect.Width * 0.15), preRect.Y + (int)(preRect.Height * 0.25));
            await Task.Delay(800, ct);
            log.Add("已预热会话（点击列表首项）");
        }

        foreach (var (attempt, ai) in attempts.Select((a, i) => (a, i)))
        {
            if (ai > 0) log.Add($"第 {ai + 1} 轮搜索（降级尝试）：{attempt}");
            usedQuery = attempt;
            // 点击搜索框（OCR 自定位「搜索」占位符；Ctrl+F 在微信 4.x 实测不打开搜索）
            var r0 = s.Capture.GetWindowRect(hwnd);
            if (r0.IsEmpty) { log.Add("窗口矩形无效，本轮跳过"); continue; }
            var boxPt = WeChatFlow.LocateSearchBox(s, hwnd)
                ?? (r0.X + (int)(r0.Width * 0.13), r0.Y + (int)(r0.Height * 0.075));
            input.Click(boxPt.X, boxPt.Y);
            await Task.Delay(400, ct);
            input.SendHotkey("ctrl+a");
            input.SendHotkey("delete");
            await Task.Delay(150, ct);
            // 微信 4.x 搜索框可能忽略合成 Unicode 键击 → 剪贴板粘贴为主（会覆盖用户剪贴板）
            ClipboardAiTool.SetClipboardText(attempt);
            input.SendHotkey("ctrl+v");
            await Task.Delay(1200, ct);
            // 验证框里有字；没有 → TypeText 兜底
            var boxText = string.Empty;
            try
            {
                var r1 = s.Capture.GetWindowRect(hwnd);
                if (!r1.IsEmpty)
                    boxText = NeteaseFlow.OcrTextSafe(s.Capture, s.Agent,
                        s.Capture.CaptureWindowSubPng(hwnd, new RectI(0, (int)(r1.Height * 0.03), (int)(r1.Width * 0.4), (int)(r1.Height * 0.1))));
            }
            catch { }
            if (!boxText.Replace(" ", "").Contains(attempt.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
            {
                log.Add($"搜索框未见「{attempt}」（读到「{boxText}」），重按并键入兜底");
                input.Click(boxPt.X, boxPt.Y);
                await Task.Delay(300, ct);
                input.SendHotkey("ctrl+a");
                input.SendHotkey("delete");
                await Task.Delay(120, ct);
                input.TypeText(attempt);
                await Task.Delay(1500, ct);
            }
            else log.Add($"搜索框已确认输入「{attempt}」");

            // 读候选：**只认联系人区块**（最常使用/联系人）。
            // 群聊/公众号/小程序/网络结果的行会被点成搜一搜面板或群聊（真实事故），一律不进候选池。
            var popupNow = FindSearchPopup(s, hwnd);
            if (popupNow != 0)
            {
                foreach (var row in ReadPopupRows(s, popupNow))
                {
                    if (row.Section != PopupSection.Contact || !row.Selectable) continue;
                    if (!PlausibleContactName(row.Text) || !seen.Add(row.Text)) continue;
                    pool.Add((row.Text, "popup"));
                }
            }
            // 主窗口左栏 OCR 噪声大（聊天标题/消息正文都会混进候选池），只在最后一轮浮层无果时兜底
            if (pool.Count == 0 && ai == attempts.Count - 1 && s.Capture is not null && s.Agent is not null && hwnd != 0)
            {
                try
                {
                    var listRel = new RectI(0, (int)(preRect.IsEmpty ? 90 : preRect.Height * 0.09), (int)(preRect.IsEmpty ? 380 : preRect.Width * 0.4), (int)(preRect.IsEmpty ? 530 : preRect.Height * 0.86));
                    var ocrLines = s.Agent.OcrRegion(s.Capture.CaptureWindowSubPng(hwnd, listRel)) ?? new();
                    foreach (var it in ocrLines)
                    {
                        var t = it.Text.Trim();
                        if (it.Confidence < 0.5 || !PlausibleContactName(t) || !seen.Add(t)) continue;
                        pool.Add((t, "ocr"));
                    }
                }
                catch (Exception ex) { log.Add($"OCR 读候选失败: {ex.Message}"); }
            }

            ranked = ContactFuzzyMatcher.Rank(query, pool.Select(p => p.Name), threshold: 0.5, max: 8);
            if (ranked.Count > 0) break;
        }

        var sourceOf = pool.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Source, StringComparer.OrdinalIgnoreCase);
        // 浮层行序：微信把最常联系的排在最上面，ResolveContact 靠它决定「多个候选取哪一个」
        var orderOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pool.Count; i++) orderOf.TryAdd(pool[i].Name, i);
        var candidates = ranked.Select(r => new Dictionary<string, object?>
        {
            ["name"] = r.Name,
            ["score"] = Math.Round(r.Score, 2),
            ["order"] = orderOf.GetValueOrDefault(r.Name, 9999),
            ["exact"] = r.Name.Replace(" ", "").Equals(query.Replace(" ", ""), StringComparison.OrdinalIgnoreCase),
            ["source"] = sourceOf.GetValueOrDefault(r.Name, "popup"),
        }).ToList();
        log.Add($"搜索「{query}」（实际用词「{usedQuery}」，尝试 {attempts.Count} 轮）读到 {pool.Count} 个联系人条目，匹配出 {candidates.Count} 个候选"
                + (candidates.Count > 0 ? $"（最高分 {candidates[0]["score"]}）" : "")
                + $"；拼音层={PinyinHelper.Available}"
                + (candidates.Count == 0 && pool.Count > 0
                    ? $"；候选池样本：{string.Join(" / ", pool.Take(10).Select(p => p.Name))}"
                    : ""));
        return (candidates, usedQuery);
    }

    /// <summary>
    /// 定位微信 4.x 的搜索弹窗：Weixin/WeChat 进程下、非主窗口、尺寸像弹窗的可见顶层窗口
    /// （实测 class=Qt51514QWindowToolSaveBits，约 368x573——类名随版本变，按进程+尺寸判定）。
    /// </summary>
    public static long FindSearchPopup(ToolServices s, long mainHwnd)
    {
        var wm = s.WindowManager;
        if (wm is null) return 0;
        foreach (var pname in new[] { "weixin", "wechat" })
        {
            foreach (var w in wm.ListProcessWindows(pname))
            {
                if (w.Hwnd == mainHwnd) continue;
                var b = wm.GetBounds(w.Hwnd);
                if (b.IsEmpty || b.Width < 240 || b.Width > 640 || b.Height < 160) continue;
                if (b.X < -20000) continue;
                return w.Hwnd;
            }
        }
        return 0;
    }

    /// <summary>
    /// 从候选中决定「可自动操作的联系人」。
    /// 精确同名唯一 → 直接选；否则**按搜索浮层的行序取最上面那条**——微信「最常使用」就是按
    /// 联系频率排的，用户明确要求「一个名字有多个联系人时默认最上面那个，同名的也一样」，
    /// 不要再拿「匹配到多个联系人」卡住流程。
    /// 歧义没有消失，只是从「中断」降级成「发送前必须核对人名」：只要不是唯一精确同名，
    /// note 就标 fuzzy（send_message 停在 NEEDS_CONFIRM），multi 标出候选个数供文案说明。
    /// 一个都不像（全 &lt;0.6）仍然停下来列候选——那是根本没搜到，不是选哪个的问题。
    /// </summary>
    public static (Dictionary<string, object?>? Pick, string? Ambiguous) ResolveContact(
        List<Dictionary<string, object?>> candidates, string query)
    {
        static string NameOf(Dictionary<string, object?> c) => (c.GetValueOrDefault("name")?.ToString() ?? "").Replace(" ", "");
        static double ScoreOf(Dictionary<string, object?> c) => Convert.ToDouble(c.GetValueOrDefault("score") ?? 0);
        // 浮层行序（SearchContactsAsync 按读到的先后写入）；缺字段的老数据排最后
        static int OrderOf(Dictionary<string, object?> c) => (int)Convert.ToDouble(c.GetValueOrDefault("order") ?? 9999);
        static Dictionary<string, object?> MarkTopmost(Dictionary<string, object?> pick, int rivals)
        {
            pick["note"] = "fuzzy";
            if (rivals > 1) pick["multi"] = rivals;
            return pick;
        }

        var q = query.Replace(" ", "");
        var exact = candidates.Where(c => NameOf(c).Equals(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return (exact[0], null);
        if (exact.Count > 1)
            return (MarkTopmost(exact.OrderBy(OrderOf).First(), exact.Count), null);

        var scored = candidates.OrderByDescending(ScoreOf).ToList();
        if (scored.Count == 0) return (null, null);
        var top = scored[0];
        var topScore = ScoreOf(top);
        var secondScore = scored.Count > 1 ? ScoreOf(scored[1]) : 0;
        // ≥0.95 且领先 ≥0.03：近同音高置信 → 自动选；0.75~0.9：需唯一领先 ≥0.15。
        // 两条都是"唯一答案"，不需要核对人名，只标 fuzzy 说明按发音匹配的。
        if (topScore >= 0.95 && topScore - secondScore >= 0.03
            || (topScore >= 0.75 && topScore - secondScore >= 0.15))
        {
            top["note"] = "fuzzy"; // 非精确匹配：send_message 会停在「已准备好待确认」而不是直接发送
            return (top, null);
        }
        // 分差咬住（张晓明/张小明、同名两行）→ 取浮层最上面那条，multi 让文案明说「有多个，按最常联系选的」
        var near = candidates.Where(c => ScoreOf(c) >= 0.6).OrderBy(OrderOf).ToList();
        if (near.Count > 0) return (MarkTopmost(near[0], near.Count), null);
        return (null, null); // 一个都不像 → 调用方把候选列给用户
    }

    /// <summary>聊天对象标题核验结果。</summary>
    public enum TitleCheck { Match, Mismatch, Unreadable }

    /// <summary>标题包含判定：整串包含 → full；浮层遮挡导致首字缺失等场景 → 连续子串覆盖 ≥60%（≥2 字）也算命中。</summary>
    internal static (bool Match, string How) TitleContains(string needle, string titleText)
    {
        var n = needle.Trim();
        var t = titleText ?? "";
        if (n.Length == 0 || t.Length == 0) return (false, "");
        if (t.Contains(n, StringComparison.OrdinalIgnoreCase)) return (true, "full");
        var minLen = Math.Max(2, (int)Math.Ceiling(n.Length * 0.6));
        for (int len = n.Length - 1; len >= minLen; len--)
        {
            for (int start = 0; start + len <= n.Length; start++)
            {
                if (t.Contains(n.Substring(start, len), StringComparison.OrdinalIgnoreCase))
                    return (true, $"partial（顶部仅可见「{n.Substring(start, len)}」，疑似被浮层遮挡）");
            }
        }
        return (false, "");
    }

    /// <summary>聊天栏左边界的窗口相对 x（旧比例，窄窗口实测够用）。</summary>
    internal const double ChatLeftLegacyFrac = 0.245;

    /// <summary>
    /// 聊天栏左边界。微信左列是**固定像素**宽（拉宽窗口时它不变），聊天标题实测在 1920 宽时
    /// x≈320（0.166W），而旧的 0.245W 下界 = 474 正好从标题右边开始 → OCR 读不到标题 →
    /// 「核验不过绝不输入」→ 全屏状态下消息永远打不进输入框（用户实测的两个名字都卡在这）。
    /// 锚点用搜索框占位符中心：它和左列同源，随 DPI 缩放，但不随窗口宽度漂移；
    /// 实测占位符中心 111 → 列边界 310（2.8 倍），取 2.6 倍留一点余量又仍在搜索文字右边。
    /// 结果再与旧比例取 min：窄窗口行为一字不变，只有宽窗口才把左边界放下来。
    /// </summary>
    internal static int ChatColumnLeftRel(int winW, int? searchCxRel)
    {
        int legacy = (int)(winW * ChatLeftLegacyFrac);
        if (searchCxRel is not > 0) return legacy;
        return Math.Min((int)(searchCxRel.Value * 2.6), legacy);
    }

    /// <summary>
    /// 核验当前打开聊天的对象。**多区域扫描**：微信右侧常叠着搜一搜/小程序浮层，单一条带会把
    /// 两个标题混在一起（真实事故：读成「那会# +#6微信文件助」导致正确聊天被判 Mismatch）。
    /// 条带：UIA 顶部文本 → OCR 左中条带（聊天标题实际位置）→ OCR 中央条带；
    /// 任一条带整串包含 → Match；都读到了但只有部分可见（连续 ≥60% 子串）→ Match（遮挡场景）；
    /// 读到内容但没有命中 → Mismatch；完全读不到 → Unreadable。
    /// chatLeftRel：调用方已知的搜索框锚点（OpenChatAsync 定位过搜索框，不必再 OCR 一次）。
    /// </summary>
    public static (TitleCheck Check, string Detail) VerifyChatTitle(
        ToolServices s, long hwnd, string contact, CancellationToken ct, int? chatLeftRel = null)
    {
        var needle = contact.Trim();
        // 聊天栏水平范围（窗口相对分数）：左边界排除通讯录列表，右边界排除「搜一搜」面板头部。
        // 右侧搜一搜面板头部会显示「<联系人名> - 搜一搜」，全宽条带把它读成聊天标题 → 误判核验通过（真实事故）。
        const double chatX1 = 0.60;
        if (s.UiQuery is not null && hwnd != 0)
        {
            try
            {
                var wRect = s.Capture?.GetWindowRect(hwnd) ?? default;
                bool InChatHeaderBand(UiElementInfo t)
                {
                    if (t.Bounds.Height <= 0) return false;
                    if (wRect.IsEmpty) return true;
                    if (t.Bounds.Y - wRect.Y >= 100) return false;
                    var cxFrac = (t.Bounds.X - wRect.X + t.Bounds.Width / 2.0) / Math.Max(wRect.Width, 1);
                    return cxFrac > ChatLeftLegacyFrac && cxFrac < chatX1;
                }
                var titleTexts = s.UiQuery.FindElements(hwnd, new UiElementQuery
                {
                    ControlType = "Text",
                    MaxResults = 20,
                });
                if (titleTexts.Any(t => InChatHeaderBand(t) && ContactFuzzyMatcher.Score(needle, t.Name) >= 0.75))
                    return (TitleCheck.Match, $"顶部出现匹配「{needle}」的文本");
            }
            catch { }
        }
        if (s.Capture is null || s.Agent is null || hwnd == 0)
            return (TitleCheck.Unreadable, "UIA 与 OCR 均不可用");

        string? bestText = null;
        try
        {
            var rect = s.Capture.GetWindowRect(hwnd);
            if (rect.IsEmpty) return (TitleCheck.Unreadable, "读不到窗口位置");

            // 条带全部限制在聊天栏内（宽度从窄到宽）：绝不扫到通讯录列或右侧搜一搜面板
            (TitleCheck, string, string?) ScanStrips(int x0Rel)
            {
                string? read = null;
                TitleCheck worst = TitleCheck.Unreadable;
                string detail = "";
                var strips = new List<RectI>
                {
                    new(x0Rel, 0, (int)(rect.Width * 0.20), 90),
                    new(x0Rel, 0, (int)(rect.Width * chatX1) - x0Rel, 90),
                };
                foreach (var strip in strips)
                {
                    if (strip.Width <= 10) continue;
                    var topText = NeteaseFlow.OcrTextSafe(s.Capture, s.Agent, s.Capture.CaptureWindowSubPng(hwnd, strip));
                    if (topText.Trim().Length == 0) continue;
                    read ??= topText;
                    var (match, how) = TitleContains(needle, topText);
                    if (!match && ContactFuzzyMatcher.Score(needle, topText) >= 0.75)
                    { match = true; how = $"pinyin（{topText}）"; }
                    if (match)
                        return (TitleCheck.Match, how == "full" ? $"顶部出现「{needle}」" : $"顶部部分可见（{how}）", read);
                    worst = TitleCheck.Mismatch;
                    detail = $"顶部是「{(topText.Length > 24 ? topText[..24] + "…" : topText)}」，不是「{needle}」";
                }
                return (worst, detail, read);
            }

            int legacyX0 = (int)(rect.Width * ChatLeftLegacyFrac);
            var (check, detailText, read1) = ScanStrips(legacyX0);
            bestText = read1;
            if (check == TitleCheck.Match) return (check, detailText);

            // 旧比例带读不出标题 → 换成搜索框锚点再扫一次（全屏/最大化窗口靠这一步救回来）
            int anchorRel = chatLeftRel ?? 0;
            if (anchorRel <= 0)
            {
                var sp = LocateSearchBox(s, hwnd);
                if (sp.HasValue) anchorRel = sp.Value.X - rect.X;
            }
            int anchoredX0 = ChatColumnLeftRel(rect.Width, anchorRel > 0 ? anchorRel : null);
            if (anchoredX0 >= legacyX0) return (check, detailText);
            var (check2, detail2, read2) = ScanStrips(anchoredX0);
            bestText ??= read2;
            if (check2 == TitleCheck.Match) return (check2, detail2 + "（按搜索框锚点定位聊天栏）");
            return check == TitleCheck.Mismatch ? (check, detailText) : (check2, detail2);
        }
        catch { }
        return bestText is { Length: > 0 }
            ? (TitleCheck.Mismatch, $"顶部是「{(bestText.Length > 24 ? bestText[..24] + "…" : bestText)}」，不是「{needle}」")
            : (TitleCheck.Unreadable, "UIA 与 OCR 均读不到聊天标题");
    }

    /// <summary>
    /// 从浮层行里挑出目标联系人行：**只认联系人区块**（最常使用/联系人）。
    /// 群聊/公众号/小程序/网络结果区块的行永远不选（点它们会打开搜一搜面板或群聊）。
    /// </summary>
    internal static PopupRow? PickContactRow(List<PopupRow> rows, string contact)
    {
        var contacts = rows.Where(r => r.Section == PopupSection.Contact && r.Selectable).ToList();
        var c = contact.Replace(" ", "");
        var exact = contacts.FirstOrDefault(r => r.Text.Equals(c, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        return contacts.FirstOrDefault(r => ContactFuzzyMatcher.Score(contact, r.Text) >= 0.75);
    }

    /// <summary>
    /// 打开与指定联系人的聊天。
    /// 关键：**只按可导航行的序号按 ↓**（微信 ↓ 会跳过区块标题与副行），
    /// Enter 后必须核验聊天标题；不过则撤回重试（相邻序号），绝不带着未核验的会话往下走。
    /// searchTerm 传入 SearchContactsAsync 实际用的拼音词，避免二次搜索换词。
    /// </summary>
    public static async Task<(bool Ok, string Detail)> OpenChatAsync(
        ToolServices s, long hwnd, string contact, List<string> log, CancellationToken ct, string? searchTerm = null)
    {
        var input = s.Input!;
        var term = string.IsNullOrWhiteSpace(searchTerm) ? contact.Trim() : searchTerm.Trim();
        // 搜索框占位符中心（窗口相对 x）：核验聊天标题时用它定位聊天栏左边界，
        // 省掉 VerifyChatTitleAsync 自己再 OCR 一遍搜索框。
        int? searchAnchorRel = null;

        // 重新发起一次搜索并读回浮层行（每次重试都重做——浮层行序会随输入变化）
        async Task<List<PopupRow>> RunSearchAsync()
        {
            input.SendHotkey("escape"); // 关掉上一步误开的浮层/搜一搜面板
            await Task.Delay(300, ct);
            var r0 = s.Capture!.GetWindowRect(hwnd);
            if (r0.IsEmpty) return new();
            var box = LocateSearchBox(s, hwnd);
            var pt = box ?? (r0.X + (int)(r0.Width * 0.13), r0.Y + (int)(r0.Height * 0.075));
            if (box.HasValue) searchAnchorRel = box.Value.X - r0.X;
            for (int tries = 0; tries < 3; tries++)
            {
                input.Click(pt.X, pt.Y);
                await Task.Delay(400, ct);
                input.SendHotkey("ctrl+a");
                input.SendHotkey("delete");
                await Task.Delay(150, ct);
                ClipboardAiTool.SetClipboardText(term);
                input.SendHotkey("ctrl+v");
                for (int i = 0; i < 8; i++)
                {
                    await Task.Delay(300, ct);
                    var popup = FindSearchPopup(s, hwnd);
                    if (popup == 0) continue;
                    await Task.Delay(600, ct); // 等结果行稳定（浮层会先出骨架再填行）
                    return ReadPopupRows(s, popup);
                }
                log.Add($"第 {tries + 1} 次未读到搜索浮层，重试");
            }
            return new();
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var rows = await RunSearchAsync();
            if (rows.Count == 0) continue;
            var target = PickContactRow(rows, contact);
            if (target is null)
            {
                var secs = string.Join(" / ", rows.Where(r => r.Selectable).Take(8).Select(r => $"{r.Section}:{r.Text}"));
                log.Add($"浮层联系人区块里没有「{contact}」；读到：{secs}");
                continue;
            }
            var ord = SelectableOrdinal(rows, target);
            // 微信浮层弹出时**已预选中第一条结果** → ↓ 次数 = 可选序号 - 1；
            // 若该版本不预选，再依次试 ord 与 ord+1（每次都重新搜索并核验标题，宁停勿错）。
            var presses = new[] { Math.Max(0, ord - 1), ord, ord + 1 }[attempt];
            log.Add($"目标行「{target.Text}」（区块={target.Section}，可选序号={ord}）→ 按 {presses} 次 ↓ + Enter");
            for (int i = 0; i < presses; i++)
            {
                input.SendHotkey("down");
                await Task.Delay(300, ct);
            }
            input.SendHotkey("return");
            await Task.Delay(1500, ct);

            var (check, detail) = VerifyChatTitle(s, hwnd, contact, ct, searchAnchorRel);
            if (check == TitleCheck.Match)
                return (true, $"已打开聊天并核验对象（{detail}）");
            log.Add($"第 {attempt + 1} 次核验未过（{detail}），撤回重试");
        }
        return (false, $"多次尝试都未能打开与「{contact}」的聊天（会话标题核验不过）。未输入未发送——请手动打开正确的聊天后对我说「微信输入：内容」。");
    }


    /// <summary>
    /// 输入面板的 y 区间（窗口相对）。输入框贴在窗口**底部**、高度是固定像素，窗口拉高时它不会
    /// 跟着按比例下移：实测 1920x1048 全屏时输入框在 y=900~985（0.86H~0.94H），
    /// 而旧的比例带（0.76H~0.88H）把点击点留在空白消息区 → 字根本没进框（用户实测）。
    /// </summary>
    internal static (int Top, int Bottom) InputPanelBandRel(int winH)
        => (winH - Math.Clamp((int)(winH * 0.145), 140, 260),
            winH - Math.Clamp((int)(winH * 0.04), 40, 80));

    /// <summary>输入框点击候选 y（窗口相对）：底部锚定优先，旧比例留着当兜底（每次点完都读回校验）。</summary>
    internal static List<int> InputClickYs(int winH) =>
        new List<int>
        {
            winH - Math.Clamp((int)(winH * 0.11), 110, 220),
            (int)(winH * 0.81),
            (int)(winH * 0.86),
        }.Distinct().ToList();

    /// <summary>
    /// 定位聊天输入框并写入文字（不发送）。返回 (是否成功, 读回的内容)。
    /// </summary>
    public static async Task<(bool Ok, string Detail)> TypeMessageAsync(
        ToolServices s, long hwnd, string text, List<string> log, CancellationToken ct)
    {
        var input = s.Input!;
        // 1) UIA：聊天区（x 中心 0.33~0.70W）最下方的可写 Edit。
        //    必须按 x 区域过滤：右侧搜一搜面板的搜索框也是 Edit，会被误选（真实事故：
        //    消息打进了搜一搜搜索框，聊天输入框是空的）
        if (s.UiQuery is not null && hwnd != 0)
        {
            try
            {
                var rect = s.Capture?.GetWindowRect(hwnd) ?? default;
                var edits = s.UiQuery.FindElements(hwnd, new UiElementQuery
                {
                    ControlType = "Edit",
                    RequireEnabled = true,
                    MaxResults = 30,
                });
                var edit = edits
                    .Where(e => e.Bounds.Height > 0)
                    .Where(e =>
                    {
                        var cxFrac = rect.IsEmpty ? 0.5 : (e.Bounds.X - rect.X + e.Bounds.Width / 2.0) / Math.Max(rect.Width, 1);
                        return cxFrac is > 0.24 and < 0.66;
                    })
                    .OrderByDescending(e => e.Bounds.Y)
                    .FirstOrDefault();
                if (edit is not null)
                {
                    input.Click(edit.Bounds.X + edit.Bounds.Width / 2, edit.Bounds.Y + edit.Bounds.Height / 2);
                    await Task.Delay(250, ct);
                    input.TypeText(text);
                    await Task.Delay(300, ct);
                    var readBack = s.UiQuery.GetUiValue(hwnd, edit) ?? "";
                    log.Add("已通过 UIA 定位输入框并写入");
                    return (true, readBack.Length > 0 ? $"读回 {readBack.Length} 字符" : "写入完成（控件不支持读回，需 OCR 验证）");
                }
            }
            catch (Exception ex) { log.Add($"UIA 输入失败: {ex.Message}"); }
        }
        // 2) 几何兜底：输入面板贴在窗口底部（固定像素高，见 InputPanelBandRel）。
        //    每个候选点完都立刻读回草稿，读到内容才算写进去——全屏时旧的 0.81H 点在消息区，
        //    按它输入永远"成功"但框里是空的（用户实测：能搜到人，字没进输入框）。
        if (s.Capture is not null && hwnd != 0)
        {
            var rect = s.Capture.GetWindowRect(hwnd);
            if (!rect.IsEmpty)
            {
                var gx = rect.X + (int)(rect.Width * 0.45);   // 输入框横跨聊天栏，中部一定在框内
                foreach (var yRel in InputClickYs(rect.Height))
                {
                    var gy = rect.Y + yRel;
                    // 先全选删除，保证重复执行不串字（真实事故）
                    input.Click(gx, gy);
                    await Task.Delay(250, ct);
                    input.SendHotkey("ctrl+a");
                    input.SendHotkey("delete");
                    await Task.Delay(120, ct);
                    input.TypeText(text);
                    await Task.Delay(300, ct);
                    log.Add($"已按几何位置点击输入框 ({gx},{gy}) 并写入");
                    var back = (await WeChatFlow.ReadDraftAsync(s, hwnd, ct, text)).Trim();
                    if (back.Length > 0)
                        return (true, $"写入完成（读回 {back.Length} 字符）");
                    log.Add("该点位读回为空，换下一个候选点位重输");
                }
                // 诊断证据：所有点位都读不到草稿 → 窗口截图存档（人工/开发者定位输入框真实位置）
                try
                {
                    Paths.CleanOldShots();
                    var shot = System.IO.Path.Combine(Paths.ShotsDir, $"微信输入框_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                    File.WriteAllBytes(shot, s.Capture.CaptureWindowPng(hwnd));
                    log.Add($"输入疑似未生效，窗口截图存档：{shot}");
                }
                catch { }
                return (false, "已按底部锚定与旧比例三个点位试过，输入框仍读不到内容——未确认写入，请人工查看。");
            }
        }
        return (false, "未能定位聊天输入框（UIA 与几何兜底均失败）。");
    }

    /// <summary>
    /// 读回输入框当前内容（UIA 值优先，OCR 输入区横带兜底）。
    /// expect = 刚写进去的文字：给了它就按"内容命中"找草稿（整条底部带内任意 x），
    /// 因为全屏时左边界比例带（0.25W 起）会把左对齐的草稿整个滤掉——左列是固定像素宽，
    /// 窗口越宽 0.25W 越靠右，实测 1920 宽时草稿中心只有 0.22W（真实事故：消息已输入却判空）。
    /// </summary>
    public static async Task<string> ReadDraftAsync(ToolServices s, long hwnd, CancellationToken ct, string? expect = null)
    {
        if (s.UiQuery is not null && hwnd != 0)
        {
            try
            {
                var rect = s.Capture?.GetWindowRect(hwnd) ?? default;
                var edits = s.UiQuery.FindElements(hwnd, new UiElementQuery { ControlType = "Edit", RequireEnabled = true, MaxResults = 30 });
                // 只取聊天区（x 中心 0.33~0.70W）的 Edit，排除右侧搜一搜面板的搜索框
                var edit = edits
                    .Where(e => e.Bounds.Height > 0)
                    .Where(e =>
                    {
                        var cxFrac = rect.IsEmpty ? 0.5 : (e.Bounds.X - rect.X + e.Bounds.Width / 2.0) / Math.Max(rect.Width, 1);
                        return cxFrac is > 0.24 and < 0.66;
                    })
                    .OrderByDescending(e => e.Bounds.Y)
                    .FirstOrDefault();
                if (edit is not null)
                {
                    var v = s.UiQuery.GetUiValue(hwnd, edit);
                    if (!string.IsNullOrEmpty(v)) return v!;
                }
            }
            catch { }
        }
        // 整窗截图 + 输入区横带过滤：对裁剪偏移免疫。
        // x 下界必须到 0.25W：输入框里的草稿左对齐，短文本中心约 0.31W，旧下界 0.35W 会把它滤掉
        // → 消息已输入却判「草稿为空」（真实事故）。全屏时这条带整体失效，改走 expect 内容命中。
        if (s.Capture is not null && s.Agent is not null && hwnd != 0)
        {
            try
            {
                var rect = s.Capture.GetWindowRect(hwnd);
                if (!rect.IsEmpty)
                {
                    // PrintWindow 对 Qt 窗口偶发空白帧 → 抓两次取非空（真实踩坑）
                    var items = s.Agent.OcrRegion(s.Capture.CaptureWindowPng(hwnd)) ?? new();
                    if (items.Count == 0)
                        items = s.Agent.OcrRegion(s.Capture.CaptureWindowPng(hwnd)) ?? new();
                    var read = items
                        .Where(it => it.Box.Length >= 8 && it.Confidence >= 0.4)
                        .Select(it => (cy: rect.Y + (it.Box[1] + it.Box[3]) / 2, cx: rect.X + (it.Box[0] + it.Box[2]) / 2, it.Text))
                        // 「发送」是右下角按钮，不是草稿——但只在窗口右侧才排除。
                        // 早先按"整条含发送就丢"过滤，草稿里出现「发送」两字（如「…这条不会发送」）
                        // 就被连同真草稿一起滤掉 → 输入框明明有字却判空（真实事故）。
                        .Where(x => !IsSendButtonLabel(x.Text, (x.cx - rect.X) / (double)Math.Max(rect.Width, 1)))
                        .ToList();

                    // ① 内容命中：底部带（固定像素、贴窗底）内任意 x，只要文字就是刚输入的那句
                    var probe = Squeeze(expect ?? "");
                    var (pTop, pBottom) = InputPanelBandRel(rect.Height);
                    if (probe.Length >= 2)
                    {
                        var hit = read
                            .Where(x => x.cy >= rect.Y + pTop && x.cy <= rect.Y + pBottom
                                     && Squeeze(x.Text).Contains(probe.Length > 8 ? probe[..8] : probe, StringComparison.OrdinalIgnoreCase))
                            .OrderBy(x => x.cy).ThenBy(x => x.cx)
                            .Select(x => x.Text.Trim());
                        var hitLine = string.Join(" ", hit);
                        if (hitLine.Trim().Length > 0) return hitLine;
                    }
                    // ② 旧比例带（窄窗口实测够用）：y ∈ 0.75H~输入带下沿，x ∈ 聊天栏左界~0.66W。
                    //    左界同样要按锚点放下来：全屏时草稿左对齐在 0.22W，写死 0.25W 会把「草稿是否
                    //    还在」的判断整个读空 → 没发出去也报「已发送」。搜索框占位符就在同一张图里，白捡。
                    int? anchorRel = read
                        .Where(x => x.cy <= rect.Y + rect.Height * 0.2 && x.cx < rect.X + rect.Width * 0.3
                                 && (Squeeze(x.Text).Contains("搜索") || Squeeze(x.Text).Contains("搜素")))
                        .Select(x => (int?)Math.Max(1, x.cx - rect.X))
                        .FirstOrDefault();
                    int chatX0 = ChatColumnLeftRel(rect.Width, anchorRel);
                    var band = read
                        .Where(x => x.cy >= rect.Y + rect.Height * 0.75 && x.cy <= rect.Y + Math.Max(rect.Height * 0.90, pBottom)
                                 && x.cx >= rect.X + chatX0 && x.cx <= rect.X + rect.Width * 0.66)
                        .OrderBy(x => x.cy).ThenBy(x => x.cx);
                    var line = string.Join(" ", band.Select(x => x.Text.Trim()));
                    if (line.Trim().Length > 0) return line;
                }
            }
            catch { }
        }
        return await Task.FromResult("");
    }

    /// <summary>
    /// 发送（确认后调用）。微信的发送快捷键有两种用户配置（Enter 发送 / Ctrl+Enter 发送），
    /// **不能猜**：先发 Enter，再读回输入框——草稿清空才算真发出去；
    /// 草稿还在说明该配置下 Enter 只是换行，才补发 Ctrl+Enter。
    /// 旧实现固定 Ctrl+Enter，在默认配置下只插入换行，消息永远留在输入框（实测根因）。
    /// </summary>
    public static async Task<(bool Ok, string Detail)> SendAsync(ToolServices s, long hwnd, string text, List<string> log, CancellationToken ct)
    {
        var input = s.Input!;
        // 1) UIA 找发送按钮（名字含「发送」的 Button）
        if (s.UiQuery is not null && hwnd != 0)
        {
            try
            {
                var buttons = s.UiQuery.FindElements(hwnd, new UiElementQuery
                {
                    ControlType = "Button",
                    NameContains = "发送",
                    RequireEnabled = true,
                    MaxResults = 5,
                });
                if (buttons.Count > 0)
                {
                    var ok = s.UiQuery.ClickUiElement(hwnd, buttons[0]);
                    log.Add($"点击发送按钮「{buttons[0].Name}」→ {(ok ? "成功" : "失败")}");
                    if (ok && (await WeChatFlow.ReadDraftAsync(s, hwnd, ct)).Trim().Length == 0)
                        return (true, "已点击发送按钮（输入框已清空）。");
                }
            }
            catch (Exception ex) { log.Add($"UIA 找发送按钮失败: {ex.Message}"); }
        }
        // 2) Enter（微信默认）→ 读回草稿判断
        input.SendHotkey("return");
        await Task.Delay(900, ct);
        if ((await ReadDraftAsync(s, hwnd, ct)).Trim().Length == 0)
        {
            log.Add("已按 Enter 发送（输入框已清空）");
            return (true, "已按 Enter 发送。");
        }
        // 3) 草稿仍在 → 该配置是 Ctrl+Enter 发送，Enter 只插了个换行；补发 Ctrl+Enter
        log.Add("Enter 后输入框仍有内容（该微信配置为 Ctrl+Enter 发送），补发 Ctrl+Enter");
        input.SendHotkey("ctrl+return");
        await Task.Delay(900, ct);
        if ((await ReadDraftAsync(s, hwnd, ct)).Trim().Length == 0)
        {
            log.Add("已按 Ctrl+Enter 发送（输入框已清空）");
            return (true, "已按 Ctrl+Enter 发送。");
        }
        return (false, "两种发送快捷键按完后输入框仍有内容，**未确认发送**。请人工按 Enter 发出（小秘不会重复触发，防重发）。");
    }

    /// <summary>去掉所有空白：OCR 读出的文字经常并掉/丢掉空格，比对前先归一。</summary>
    internal static string Squeeze(string? text) =>
        string.Concat((text ?? "").Where(ch => !char.IsWhiteSpace(ch)));

    /// <summary>
    /// 这条 OCR 文本是不是右下角的「发送」按钮（而不是草稿）。
    /// cxFrac = 文本中心 x / 窗口宽：按钮恒在 0.95W 附近，草稿左对齐在 0.2~0.5W。
    /// 只按文字含「发送」判定会误杀草稿（"这条不会发送"是常见验收句）。
    /// </summary>
    internal static bool IsSendButtonLabel(string? text, double cxFrac) =>
        cxFrac >= 0.85 && Squeeze(text).Contains("发送", StringComparison.OrdinalIgnoreCase);

    /// <summary>验证最后一条聊天消息：UIA 消息列表最后项 或 OCR 聊天区域底部。</summary>
    public static async Task<(bool Ok, string Detail)> VerifyLastMessageAsync(
        ToolServices s, long hwnd, string text, List<string> log, CancellationToken ct)
    {
        var needle = text.Trim().Replace("\r", " ").Replace("\n", " ");
        // 1) UIA：消息列表（List/ListItems）里找包含消息文本的项
        if (s.UiQuery is not null && hwnd != 0)
        {
            try
            {
                var items = s.UiQuery.FindElements(hwnd, new UiElementQuery
                {
                    NameContains = needle.Length > 12 ? needle[..12] : needle,
                    MaxResults = 10,
                });
                if (items.Count > 0)
                    return (true, $"聊天记录中出现消息内容（UIA 命中「{items[0].Name}」）");
            }
            catch { }
        }
        // 2) OCR：聊天区右下区域
        if (s.Capture is not null && s.Agent is not null && hwnd != 0)
        {
            var rect = s.Capture.GetWindowRect(hwnd);
            if (!rect.IsEmpty)
            {
                // 只取聊天栏消息区（x 0.24W~0.66W）：旧区域宽到 0.95W，把右侧「搜一搜」面板整片读进来，
                // OCR 全是视频号/笔记文字 → 消息已发出却报 VERIFY_FAILED（实测事故）。
                // 用 CaptureWindowSubPng（窗口自身内容，不受遮挡影响）而非屏幕取图。
                var chatRel = new RectI((int)(rect.Width * 0.24), (int)(rect.Height * 0.10), (int)(rect.Width * 0.42), (int)(rect.Height * 0.64));
                // OCR 常把空格吞掉（「测试 B」读成「测试B」），两侧去掉空白再比，否则消息已发出却报 VERIFY_FAILED。
                var hayNeedle = Squeeze(needle);
                var hayNeedleShort = hayNeedle.Length > 16 ? hayNeedle[..16] : hayNeedle;
                string chatText = "";
                for (int tryIdx = 0; tryIdx < 3; tryIdx++)
                {
                    chatText = NeteaseFlow.OcrTextSafe(s.Capture, s.Agent, s.Capture.CaptureWindowSubPng(hwnd, chatRel));
                    if (Squeeze(chatText).Contains(hayNeedleShort, StringComparison.OrdinalIgnoreCase))
                        return (true, "聊天区域 OCR 出现消息内容");
                    if (tryIdx < 2) await Task.Delay(1200, ct); // 等新气泡重绘
                }
                return (false, $"聊天区域未见消息内容（OCR 读到 {(chatText.Length > 40 ? chatText[..40] + "…" : "空")}）。");
            }
        }
        return (false, "无法验证（UIA 与 OCR 均不可用）。请人工确认，小秘不会因此重发。");
    }
}

// ================= wechat.* 工具 =================

public abstract class WeChatToolBase : QiangToolBase
{
    protected WeChatToolBase(ToolServices s, string id, string name, string description, RiskLevel risk) : base(s)
    {
        Id = id; Name = name; Description = description; Risk = risk;
    }
    public override string Id { get; }
    public override string Name { get; }
    public override string Description { get; }
    public override RiskLevel Risk { get; }

    protected ToolResult NeedWeChat(string why) =>
        ToolResult.Fail($"{why}需要应用管理/截图/输入服务（桌面端完整模式）。");

    /// <summary>公共前置：激活微信 + 登录墙检测。失败返回错误结果。</summary>
    protected async Task<(long Hwnd, ToolResult? Error)> EnsureReadyAsync(
        ToolRequest r, List<string> log, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        if (Services.AppResolver is null || Services.Input is null || Services.Capture is null || Services.Agent is null)
            return (0, NeedWeChat(Name));
        if (!Services.Agent.EnsureAlive())
            return (0, ToolResult.Fail("需要内置识别组件。请重启强哥小秘后再试。"));
        var (hwnd, ensureErr) = await WeChatFlow.EnsureForegroundAsync(Services, log, progress, ct);
        if (ensureErr is not null)
            return (0, new ToolResult
            {
                Success = false,
                Error = "WINDOW_NOT_FOUND",
                Message = ensureErr,
                Data = new() { ["error_code"] = "WINDOW_NOT_FOUND" },
            });
        if (hwnd == 0)
            return (0, new ToolResult
            {
                Success = false,
                Error = "APP_NOT_FOUND",
                Message = "微信未安装或未能启动/找到主窗口。请确认微信已登录且可用。",
                Data = new() { ["error_code"] = "APP_NOT_FOUND" },
            });
        var wall = WeChatFlow.DetectLoginWall(Services, hwnd);
        if (wall is not null)
            return (0, new ToolResult
            {
                Success = false,
                Error = "NEEDS_ATTENTION",
                Message = wall,
                Data = new() { ["error_code"] = "NEEDS_ATTENTION" },
            });
        return (hwnd, null);
    }

    protected static string Trace(List<string> log) => "\n执行轨迹：\n" + string.Join("\n", log);

    /// <summary>候选是否是"模糊/近音"选出来的（这类必须告诉用户"你说的：X"）。</summary>
    protected static bool IsFuzzyPick(Dictionary<string, object?> pick) =>
        string.Equals(pick.GetValueOrDefault("note")?.ToString(), "fuzzy", StringComparison.Ordinal);

    /// <summary>
    /// 多个候选（同名多人 / 近音咬住）时的说明。ResolveContact 不再停下，而是按微信浮层
    /// 「最常使用」的行序取最上面那条（用户要求），所以这里必须把"替你选了谁"讲明白。
    /// </summary>
    protected static string MultiPickNote(Dictionary<string, object?> pick, string contact, string contactName, bool drafted = true)
    {
        var m = pick.GetValueOrDefault("multi");
        if (m is null) return "";
        var n = (int)Convert.ToDouble(m);
        return n > 1
            ? $"\n注意：「{contact}」搜到 {n} 个候选，小秘按微信「最常使用」的顺序选了最上面的「{contactName}」。"
              + (drafted
                    ? "按 Enter 前请核对聊天窗口上方的名字——不是这个人就不要按，手动打开正确的聊天再让我输入。"
                    : "请核对聊天窗口上方的名字——不是这个人就手动打开正确的聊天再让我输入。")
            : "";
    }

    /// <summary>
    /// 一个候选都不像（全 &lt;0.6）：诚实停下（根本没搜到，不是选哪个的问题），
    /// 同时把候选登记成「可续选」。
    /// 只列候选不接「第2个」等于把用户引进死路（真实反馈：微信功能像坏了）。
    /// 基础参数剔掉 confirmed——那是第二段确认的标志，不能顺着候选选择偷偷带过去。
    /// </summary>
    protected static ToolResult AmbiguousContact(string toolId, ToolRequest r,
        List<Dictionary<string, object?>> candidates, string lead)
    {
        var shown = candidates.Take(8).ToList();
        PendingChoiceStore.Instance.Record(new PendingChoice
        {
            ToolId = toolId,
            BaseParameters = r.Parameters
                .Where(kv => kv.Key is not ("confirmed" or "contact"))
                .ToDictionary(kv => kv.Key, kv => kv.Value),
            Options = shown.Select(c => new PendingOption(
                c.GetValueOrDefault("name")?.ToString() ?? "",
                new Dictionary<string, object?> { ["contact"] = c.GetValueOrDefault("name")?.ToString() ?? "" }))
                .ToList(),
        });
        return new ToolResult
        {
            Success = false,
            Error = "AMBIGUOUS",
            Message = lead + string.Join("\n", shown.Select((c, i) =>
                    $"{i + 1}. {c.GetValueOrDefault("name")}（{(c.GetValueOrDefault("exact") is true ? "精确" : $"模糊 {c.GetValueOrDefault("score")}")}）"))
                + "\n对我说「第 2 个」就按那一个继续。",
            Data = new() { ["error_code"] = "AMBIGUOUS", ["candidates"] = candidates, ["needs_user_input"] = true },
        };
    }
}

public sealed class WechatFindContactTool : WeChatToolBase
{
    public WechatFindContactTool(ToolServices s) : base(s, "wechat.find_contact", "微信找联系人",
        "在微信里搜索联系人（容忍错别字/模糊音），返回候选与匹配分。不自动打开聊天。", RiskLevel.Low) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        // 注意：LLM 参数别名会把 name 归一化为 app，因此 app 也作为联系人名兜底
        var name = r.GetParam<string?>("contact", null) ?? r.GetParam<string?>("name", null) ?? r.GetParam<string?>("app", null);
        if (string.IsNullOrWhiteSpace(name)) return ToolResult.Fail("缺少 contact 参数（联系人名/备注，允许有错别字）。");
        var log = new List<string>();
        var (hwnd, err) = await EnsureReadyAsync(r, log, progress, ct);
        if (err is not null) return err;
        var (candidates, _) = await WeChatFlow.SearchContactsAsync(Services, hwnd, name!, log, ct);
        if (candidates.Count == 0)
            return ToolResult.Fail($"微信搜索「{name}」没有可匹配的候选（名字可能差得较远）。换个写法（备注全名/正确字）再试。{Trace(log)}");
        return new ToolResult
        {
            Success = true,
            Message = candidates.Count == 1
                ? $"匹配到「{candidates[0].GetValueOrDefault("name")}」"
                  + $"（{(candidates[0].GetValueOrDefault("exact") is true ? "精确" : $"模糊 {candidates[0].GetValueOrDefault("score")}")}）。"
                : $"找到 {candidates.Count} 个候选（按匹配度排序）：\n"
                + string.Join("\n", candidates.Take(8).Select((c, i) =>
                    $"{i + 1}. {c.GetValueOrDefault("name")}（{(c.GetValueOrDefault("exact") is true ? "精确" : $"模糊 {c.GetValueOrDefault("score")}")}）")),
            Data = new() { ["candidates"] = candidates, ["hwnd"] = hwnd },
        };
    }
}

public sealed class WechatOpenChatTool : WeChatToolBase
{
    public WechatOpenChatTool(ToolServices s) : base(s, "wechat.open_chat", "打开微信聊天",
        "打开与指定联系人的聊天窗口。多个候选（同名/近音）时按微信「最常使用」的行序取最上面那条，并在结果里说明选了谁。", RiskLevel.Low) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var contact = r.GetParam<string?>("contact", null) ?? r.GetParam<string?>("app", null);
        if (string.IsNullOrWhiteSpace(contact)) return ToolResult.Fail("缺少 contact 参数。");
        var log = new List<string>();
        var (hwnd, err) = await EnsureReadyAsync(r, log, progress, ct);
        if (err is not null) return err;
        var (candidates, searchTerm) = await WeChatFlow.SearchContactsAsync(Services, hwnd, contact!, log, ct);
        if (candidates.Count == 0)
            return ToolResult.Fail($"微信搜索「{contact}」没有可匹配的候选。也可以在微信里手动打开与对方的聊天，然后对我说「微信输入：内容」。{Trace(log)}");
        var (pick, ambiguous) = WeChatFlow.ResolveContact(candidates, contact!);
        if (pick is null)
            return AmbiguousContact(Id, r, candidates,
                ambiguous ?? $"联系人「{contact}」匹配不唯一，请选择：\n");
        var contactName = pick.GetValueOrDefault("name")!.ToString()!;
        var (ok, detail) = await WeChatFlow.OpenChatAsync(Services, hwnd, contactName, log, ct, searchTerm);
        if (!ok) return ToolResult.Fail(detail + Trace(log));
        return ToolResult.Ok((IsFuzzyPick(pick)
                ? $"按发音/模糊匹配到「{contactName}」（你说的：{contact}）。"
                : $"已打开与「{contactName}」的聊天。") + detail + MultiPickNote(pick, contact!, contactName, drafted: false) + Trace(log));
    }
}

public sealed class WechatPrepareMessageTool : WeChatToolBase
{
    public WechatPrepareMessageTool(ToolServices s) : base(s, "wechat.prepare_message", "准备微信消息",
        "搜索并核验联系人 → 把消息输入到聊天框后停下，**由用户按 Enter 亲自发送**（按 Enter 即人工确认，无需其他确认步骤）。核验不过绝不输入。", RiskLevel.Low) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var contact = r.GetParam<string?>("contact", null) ?? r.GetParam<string?>("app", null);
        var text = r.GetParam("text", "") ?? r.GetParam("message", "") ?? "";
        if (string.IsNullOrWhiteSpace(text))
            return ToolResult.Fail("缺少 text 参数。");
        var log = new List<string>();
        var (hwnd, err) = await EnsureReadyAsync(r, log, progress, ct);
        if (err is not null) return err;

        // 无 contact = 手动开好聊天后的「只输入」路径（搜索被微信 4.x 搜索框行为阻塞时的保证路径）
        if (string.IsNullOrWhiteSpace(contact))
        {
            var (typeOk0, typeDetail0) = await WeChatFlow.TypeMessageAsync(Services, hwnd, text!, log, ct);
            if (!typeOk0) return ToolResult.Fail(typeDetail0 + Trace(log));
            await Task.Delay(300, ct);
            var draft0 = await WeChatFlow.ReadDraftAsync(Services, hwnd, ct, text);
            var needle0 = text!.Trim().Replace("\n", " ").Replace("\n", " ");
            var ok0 = draft0.Replace("\n", " ").Replace("\n", " ").Contains(needle0.Length > 10 ? needle0[..10] : needle0, StringComparison.OrdinalIgnoreCase);
            return new ToolResult
            {
                Success = ok0,
                Error = ok0 ? null : "VERIFY_FAILED",
                Message = (ok0
                    ? $"消息已输入到当前打开的聊天（读回验证通过）。**你按 Enter 即发送**——发送前请核对聊天窗口上方的名字！"
                    : $"消息已输入，但草稿读回验证未通过。按 Enter 前请务必核对聊天对象与内容。") + Trace(log),
                Data = new() { ["hwnd"] = hwnd, ["draft_verified"] = ok0, ["unverified_contact"] = true },
            };
        }

        var (candidates, searchTerm) = await WeChatFlow.SearchContactsAsync(Services, hwnd, contact!, log, ct);
        if (candidates.Count == 0)
            return ToolResult.Fail($"微信搜索「{contact}」没有可匹配的候选。也可以在微信里手动打开与对方的聊天，然后对我说「微信输入：内容」。{Trace(log)}");
        var (pick, ambiguous) = WeChatFlow.ResolveContact(candidates, contact!);
        if (pick is null)
            return AmbiguousContact(Id, r, candidates,
                ambiguous ?? $"联系人「{contact}」匹配不唯一，已停止。请选择：\n");
        var contactName = pick.GetValueOrDefault("name")!.ToString()!;
        var fuzzy = IsFuzzyPick(pick);

        var (openOk, openDetail) = await WeChatFlow.OpenChatAsync(Services, hwnd, contactName, log, ct, searchTerm);
        if (!openOk) return ToolResult.Fail(openDetail + Trace(log));
        var (typeOk, typeDetail) = await WeChatFlow.TypeMessageAsync(Services, hwnd, text!, log, ct);
        if (!typeOk) return ToolResult.Fail(typeDetail + Trace(log));
        // 读回验证草稿
        await Task.Delay(300, ct);
        var draft = await WeChatFlow.ReadDraftAsync(Services, hwnd, ct, text);
        var needle = text!.Trim().Replace("\r", " ").Replace("\n", " ");
        var verified = draft.Replace("\r", " ").Replace("\n", " ").Contains(needle.Length > 10 ? needle[..10] : needle, StringComparison.OrdinalIgnoreCase);
        var fuzzyNote = fuzzy ? $"\n注意：「{contact}」按发音匹配到「{contactName}」，发送前请核对聊天窗口上方的名字。" : "";
        return new ToolResult
        {
            Success = verified,
            Error = verified ? null : "VERIFY_FAILED",
            Message = (verified
                ? $"消息已输入到「{contactName}」的聊天框（读回验证通过）。"
                : $"消息已输入，但草稿读回验证未通过（OCR/UIA 读到：{(draft.Length > 30 ? draft[..30] + "…" : draft)}）。请人工检查。")
                + "\n**你按 Enter 即发送。**"
                + fuzzyNote
                + MultiPickNote(pick, contact!, contactName)
                + $"（如需小秘代发，说「发送」。）{Trace(log)}",
            Data = new() { ["hwnd"] = hwnd, ["draft_verified"] = verified, ["resolved_contact"] = contactName, ["fuzzy"] = fuzzy },
        };
    }
}

public sealed class WechatPreviewMessageTool : WeChatToolBase
{
    public WechatPreviewMessageTool(ToolServices s) : base(s, "wechat.preview_message", "预览待发消息",
        "读回微信聊天输入框当前草稿内容（不发送）。", RiskLevel.Low) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var log = new List<string>();
        var (hwnd, err) = await EnsureReadyAsync(r, log, progress, ct);
        if (err is not null) return err;
        var draft = await WeChatFlow.ReadDraftAsync(Services, hwnd, ct);
        return ToolResult.Ok(draft.Length == 0
            ? "聊天输入框当前为空。"
            : $"当前草稿：\n{(draft.Length > 200 ? draft[..200] + "…" : draft)}");
    }
}

public sealed class WechatSendMessageTool : WeChatToolBase
{
    public WechatSendMessageTool(ToolServices s) : base(s, "wechat.send_message", "发送微信消息",
        "向指定联系人发送消息。HIGH 风险：必须二次确认；模糊匹配到的联系人不会直接发送（先输入草稿，确认人名后说「确认发送给XX」）；幂等保护防重发；发送后验证。", RiskLevel.High) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var contact = r.GetParam<string?>("contact", null) ?? r.GetParam<string?>("app", null) ?? "";
        var text = (r.GetParam("text", "") ?? r.GetParam("message", "") ?? "").Trim();
        var confirmed = r.GetParam("confirmed", false);
        if (string.IsNullOrWhiteSpace(contact) && !confirmed)
            return ToolResult.Fail("缺少 contact 参数。若是对已准备好的消息，说「确认发送给联系人名」。");

        var log = new List<string>();
        var (hwnd, err) = await EnsureReadyAsync(r, log, progress, ct);
        if (err is not null) return err;

        string contactName = contact;
        var fuzzy = false;

        // 指定了联系人 → 搜索并打开聊天（模糊匹配到的联系人**不直接发送**，见下方 fuzzy 分支）
        if (!string.IsNullOrWhiteSpace(contact))
        {
            var (candidates, searchTerm) = await WeChatFlow.SearchContactsAsync(Services, hwnd, contact, log, ct);
            if (candidates.Count == 0)
                return ToolResult.Fail($"微信搜索「{contact}」没有可匹配的候选。也可以在微信里手动打开与对方的聊天，然后对我说「微信输入：内容」。{Trace(log)}");
            var (pick, ambiguous) = WeChatFlow.ResolveContact(candidates, contact);
            if (pick is null)
                return AmbiguousContact(Id, r, candidates,
                    ambiguous ?? $"联系人「{contact}」匹配不唯一，已停止（绝不猜着发）。请选择：\n");
            contactName = pick.GetValueOrDefault("name")!.ToString()!;
            fuzzy = IsFuzzyPick(pick);

            var (openOk, openDetail) = await WeChatFlow.OpenChatAsync(Services, hwnd, contactName, log, ct, searchTerm);
            if (!openOk) return ToolResult.Fail(openDetail + Trace(log));

            // 文本缺失 → 用输入框里已有的草稿（prepare 阶段留下的）
            if (text.Length == 0)
            {
                text = (await WeChatFlow.ReadDraftAsync(Services, hwnd, ct)).Trim();
                if (text.Length == 0)
                    return ToolResult.Fail("聊天输入框是空的：请告诉我发什么内容，或先说「给" + contactName + "发消息：内容」。");
                log.Add("使用输入框中已有草稿（内容不落日志）");
            }

            // 模糊匹配 → 停在「已准备好」，让用户核对联系人后二次确认；绝不直接发送
            if (fuzzy && !confirmed)
            {
                var (typeOkF, typeDetailF) = await WeChatFlow.TypeMessageAsync(Services, hwnd, text, log, ct);
                if (!typeOkF) return ToolResult.Fail("输入消息失败：" + typeDetailF + Trace(log));
                return new ToolResult
                {
                    Success = false,
                    Error = "NEEDS_CONFIRM",
                    Message = $"「{contact}」按发音匹配到「{contactName}」。消息已输入但**未发送**。"
                              + MultiPickNote(pick, contact, contactName) + "\n"
                              + $"确认无误请说「确认发送给{contactName}」；不是这个人请说「取消」。{Trace(log)}",
                    Data = new()
                    {
                        ["error_code"] = "NEEDS_CONFIRM",
                        ["resolved_contact"] = contactName,
                        ["spoken_name"] = contact,
                        ["needs_user_input"] = true,
                    },
                };
            }

            // 草稿未包含目标文本（含输入框为空）→ 必须输入，否则就是对空输入框按 Enter（真实事故：
            // 旧条件要求「草稿非空且不一致」，空草稿时直接跳过输入，什么都没发出去却报发送成功）
            var draft = await WeChatFlow.ReadDraftAsync(Services, hwnd, ct, text);
            var needle = text.Replace("\r", " ").Replace("\n", " ");
            if (!draft.Replace("\r", " ").Replace("\n", " ").Contains(needle.Length > 10 ? needle[..10] : needle, StringComparison.OrdinalIgnoreCase))
            {
                log.Add(draft.Trim().Length > 0 ? "输入框草稿与目标消息不一致，重新输入" : "输入框为空，写入目标消息");
                var (typeOk, typeDetail) = await WeChatFlow.TypeMessageAsync(Services, hwnd, text, log, ct);
                if (!typeOk) return ToolResult.Fail("发送前输入消息失败：" + typeDetail + Trace(log));
                var draft2 = await WeChatFlow.ReadDraftAsync(Services, hwnd, ct);
                if (draft2.Trim().Length == 0)
                    return ToolResult.Fail("消息写入后读回仍为空，未发送（避免对着空输入框按发送）。" + Trace(log));
            }
        }
        else
        {
            // 无 contact 的确认发送：以当前打开的聊天 + 输入框草稿为准
            text = (await WeChatFlow.ReadDraftAsync(Services, hwnd, ct)).Trim();
            if (text.Length == 0)
                return ToolResult.Fail("聊天输入框是空的，没有可发送的内容。");
            log.Add("草稿直发模式（联系人=当前打开的聊天，内容不落日志）");
        }

        // 幂等保护放在真正发送前：前置步骤失败（搜索无候选/核验不过）不占用重试窗口
        //（真实反馈：第一次因搜索失败退出后，120 秒内的重试被误判 DUPLICATE_SEND_BLOCKED）
        var guardKey = string.IsNullOrWhiteSpace(contactName) ? $"hwnd:{hwnd}" : contactName;
        if (!SentMessageGuard.TryAcquire(guardKey, text, DateTimeOffset.Now, TimeSpan.FromSeconds(120), out var guardReason))
            return new ToolResult
            {
                Success = false,
                Error = "DUPLICATE_SEND_BLOCKED",
                Message = guardReason,
                Data = new() { ["error_code"] = "DUPLICATE_SEND_BLOCKED" },
            };

        var (sendOk, sendDetail) = await WeChatFlow.SendAsync(Services, hwnd, text, log, ct);
        if (!sendOk) return ToolResult.Fail(sendDetail + Trace(log));
        await Task.Delay(1200, ct);
        var (verifyOk, verifyDetail) = await WeChatFlow.VerifyLastMessageAsync(Services, hwnd, text, log, ct);
        if (verifyOk)
            return ToolResult.Ok($"消息已发送给「{contactName}」并验证出现在聊天记录。{Trace(log)}");
        return new ToolResult
        {
            Success = false,
            Error = "VERIFY_FAILED",
            Message = $"发送动作已执行，但未能验证消息出现在聊天记录（{verifyDetail}）。请人工确认；小秘不会自动重发（防重复）。{Trace(log)}",
            Data = new() { ["error_code"] = "VERIFY_FAILED" },
        };
    }
}

public sealed class WechatVerifySentTool : WeChatToolBase
{
    public WechatVerifySentTool(ToolServices s) : base(s, "wechat.verify_message_sent", "验证消息已发送",
        "客观验证聊天记录里是否出现指定消息内容（UIA/OCR），不产生任何动作。", RiskLevel.Low) { }

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var text = r.GetParam("text", "") ?? r.GetParam("message", "") ?? "";
        if (string.IsNullOrWhiteSpace(text)) return ToolResult.Fail("缺少 text 参数（要验证的消息内容）。");
        var log = new List<string>();
        var (hwnd, err) = await EnsureReadyAsync(r, log, progress, ct);
        if (err is not null) return err;
        var (ok, detail) = await WeChatFlow.VerifyLastMessageAsync(Services, hwnd, text!, log, ct);
        return new ToolResult
        {
            Success = ok,
            Error = ok ? null : "VERIFY_FAILED",
            Message = detail + Trace(log),
            Data = new() { ["error_code"] = ok ? null : "VERIFY_FAILED" },
        };
    }
}
