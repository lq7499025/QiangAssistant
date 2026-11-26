using QiangAssistant.Core;
using QiangAssistant.Tools.Tools;
using Xunit;
using Xunit.Abstractions;

namespace QiangAssistant.Tests;

/// <summary>
/// 微信发消息的容错能力：错别字/模糊音匹配（拼音来自 Windows IME 反查，不可用时自动退化）、
/// 候选唯一性判定、路由句式（正序/倒序/联系人后缀/第二段确认）。
/// </summary>
public class WechatFuzzyTests
{
    private readonly ITestOutputHelper _output;
    public WechatFuzzyTests(ITestOutputHelper output) => _output = output;

    /// <summary>注入最小拼音表（模拟 Agent /pinyin/table 的数据），使拼音相关用例在任何机器可确定性运行。</summary>
    static WechatFuzzyTests()
    {
        PinyinHelper.InjectTable(new Dictionary<char, IReadOnlyList<string>>
        {
            ['小'] = ["xiao"], ['晓'] = ["xiao"], ['乐'] = ["le", "yue"], ['勒'] = ["le"],
            ['仔'] = ["zai", "zi"], ['崽'] = ["zai"], ['在'] = ["zai"], ['子'] = ["zi"],
            ['曾'] = ["ceng", "zeng"], ['长'] = ["chang", "zhang"],
            ['张'] = ["zhang"], ['明'] = ["ming"], ['鸣'] = ["ming"],
            ['东'] = ["dong"], ['三'] = ["san"], ['赵'] = ["zhao"], ['钱'] = ["qian"], ['六'] = ["liu"], ['七'] = ["qi"],
            ['中'] = ["zhong"],
        });
    }

    private sealed class StubLog : ILog
    {
        public void Debug(string msg) { } public void Info(string msg) { } public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    // ================= 模糊音归并（纯逻辑，不依赖 IME） =================

    [Theory]
    [InlineData("zhang", "zan")]   // zh→z 且 ang→an
    [InlineData("cheng", "cen")]   // ch→c 且 eng→en
    [InlineData("shu", "su")]
    [InlineData("xiao", "xiao")]
    public void 模糊音归并_翘舌与平舌(string syllable, string expected)
    {
        Assert.Equal(expected, ContactFuzzyMatcher.CanonicalSyllable(syllable));
    }

    [Fact]
    public void 模糊音归并_鼻音与前后鼻音()
    {
        // l/n 混淆：lian 与 nian 归并后相同
        Assert.Equal(ContactFuzzyMatcher.CanonicalSyllable("nian"), ContactFuzzyMatcher.CanonicalSyllable("lian"));
        // h/f 混淆：han 与 fan 归并后相同
        Assert.Equal(ContactFuzzyMatcher.CanonicalSyllable("fan"), ContactFuzzyMatcher.CanonicalSyllable("han"));
        // 前后鼻音：xiaoMING 与 xiaoMIN 归并后 ming==min? 不——ming 尾 ing→in、mang 尾 ang→an
        Assert.Equal(ContactFuzzyMatcher.CanonicalSyllable("ming"), ContactFuzzyMatcher.CanonicalSyllable("min"));
        Assert.Equal(ContactFuzzyMatcher.CanonicalSyllable("zhang"), ContactFuzzyMatcher.CanonicalSyllable("zan"));
    }

    // ================= 评分与唯一性 =================

    [Fact]
    public void 评分_全等与包含()
    {
        Assert.Equal(1.0, ContactFuzzyMatcher.Score("张三", "张三"));
        Assert.True(ContactFuzzyMatcher.Score("张三", "张三（销售部）") >= 0.75); // 备注后缀
        Assert.True(ContactFuzzyMatcher.Score("赵六", "钱七") < 0.5);           // 完全不同
    }

    [Fact]
    public void 评分_同音错别字需要拼音或编辑距离兜底()
    {
        var s = ContactFuzzyMatcher.Score("张小明", "张晓明");
        // IME 拼音可用 → 同音判 0.9+；不可用 → 退化为编辑距离(2/3 相同)≈0.47
        if (PinyinHelper.Available)
            Assert.True(s >= 0.9, $"同音错别字应高分，实际 {s}");
        else
            Assert.True(s < 0.55, $"拼音不可用时应诚实低分，实际 {s}");
    }

    [Fact]
    public void 唯一性判定_领先才自动操作()
    {
        Assert.True(ContactFuzzyMatcher.IsUniquePick([("张小明", 0.95), ("张晓东", 0.55)]));
        Assert.False(ContactFuzzyMatcher.IsUniquePick([("张小明", 0.95), ("张晓明", 0.93)])); // 不唯一 → 问用户
        Assert.False(ContactFuzzyMatcher.IsUniquePick([("赵六", 0.6)]));                      // 分数不够高
        Assert.False(ContactFuzzyMatcher.IsUniquePick([]));
    }

    // ================= ResolveContact =================

    private static Dictionary<string, object?> Cand(string name, double score, bool exact = false, int order = 9) =>
        new() { ["name"] = name, ["score"] = score, ["exact"] = exact, ["order"] = order };

    [Fact]
    public void 解析联系人_精确同名直接选()
    {
        var (pick, ambiguous) = WeChatFlow.ResolveContact(
            [Cand("张小明", 1.0, true), Cand("张伟", 0.4)], "张小明");
        Assert.NotNull(pick);
        Assert.Equal("张小明", pick!["name"]);
        Assert.Null(ambiguous);
        Assert.NotEqual("fuzzy", pick.GetValueOrDefault("note"));
    }

    [Fact]
    public void 解析联系人_模糊唯一领先时标注fuzzy()
    {
        var (pick, ambiguous) = WeChatFlow.ResolveContact(
            [Cand("张晓明", 0.93), Cand("张伟", 0.4)], "张小明");
        Assert.NotNull(pick);
        Assert.Equal("张晓明", pick!["name"]);
        Assert.Equal("fuzzy", pick.GetValueOrDefault("note")); // send 工具据此不直接发送
        Assert.Null(ambiguous);
    }

    [Fact]
    public void 解析联系人_分数接近取浮层最上面那条()
    {
        // 用户要求（2026-09-26）：多个候选别再拿「匹配到多个联系人」卡住，默认最上面那个
        // ——微信「最常使用」就是按联系频率排的。order 小的排上面。
        var (pick, ambiguous) = WeChatFlow.ResolveContact(
            [Cand("张晓明", 0.93, order: 2), Cand("张小明", 0.91, order: 1)], "张晓名");
        Assert.Null(ambiguous);
        Assert.NotNull(pick);
        Assert.Equal("张小明", pick!["name"]);
        Assert.Equal("fuzzy", pick.GetValueOrDefault("note")); // 仍不是唯一精确同名 → send 停在待确认
        Assert.Equal(2, Convert.ToInt32(pick.GetValueOrDefault("multi")));
    }

    [Fact]
    public void 解析联系人_同名多个取最上面那条()
    {
        var (pick, ambiguous) = WeChatFlow.ResolveContact(
            [Cand("王五", 1.0, true, order: 5), Cand("王五", 1.0, true, order: 1)], "王五");
        Assert.Null(ambiguous);   // 不再返回「有 N 个同名联系人」
        Assert.NotNull(pick);
        Assert.Equal(1, Convert.ToInt32(pick!.GetValueOrDefault("order")));
        Assert.Equal("fuzzy", pick.GetValueOrDefault("note"));
        Assert.Equal(2, Convert.ToInt32(pick.GetValueOrDefault("multi")));
    }

    [Fact]
    public void 解析联系人_一个都不像才列候选()
    {
        var (pick, _) = WeChatFlow.ResolveContact(
            [Cand("文件传输助手", 0.4, order: 0), Cand("微信支付", 0.35, order: 1)], "王五");
        Assert.Null(pick); // 根本没搜到 ≠ 选哪个，仍然把候选交给用户
    }

    // ================= 全屏/最大化几何（左列固定像素，比例带会整体失效） =================

    [Fact]
    public void 聊天栏左边界_全屏时按搜索框锚点放下来()
    {
        // 实测 1920x1048 全屏：搜索占位符中心 x=111，聊天标题 x=320，旧比例下界 474 把标题切掉
        Assert.Equal(474, WeChatFlow.ChatColumnLeftRel(1936, null));            // 无锚点 → 旧行为
        Assert.Equal(288, WeChatFlow.ChatColumnLeftRel(1936, 111));             // 锚点 → 标题(320)落进条带
        Assert.True(WeChatFlow.ChatColumnLeftRel(1936, 111) < 320, "全屏时左边界必须在标题左边");
        // 窄窗口（1000 宽）旧比例本来就在标题左边 → 取 min 后行为一字不变
        Assert.Equal(245, WeChatFlow.ChatColumnLeftRel(1000, 111));
        // 锚点异常偏大（OCR 认错东西）也不会越过旧比例
        Assert.Equal(474, WeChatFlow.ChatColumnLeftRel(1936, 900));
    }

    [Fact]
    public void 输入框点位_全屏时贴在窗口底部()
    {
        // 实测 1920x1048：输入框 y=900~985，旧的 0.81H=849 点在空白消息区 → 字没进框
        var ys = WeChatFlow.InputClickYs(1048);
        Assert.True(ys[0] is >= 900 and <= 985, $"首选点位必须落在输入框内，实际 {ys[0]}");
        Assert.Contains((int)(1048 * 0.81), ys);   // 旧比例保留为兜底点位
        // 窄窗口（700 高）：输入框 552~637，旧点位也仍在候选里
        var narrow = WeChatFlow.InputClickYs(700);
        Assert.True(narrow[0] is >= 552 and <= 637, $"窄窗口首选点位 {narrow[0]} 应在输入框内");
        Assert.Equal(narrow.Distinct().Count(), narrow.Count); // 不重复点击同一行
    }

    [Fact]
    public void 输入区横带_全屏时覆盖整个输入框()
    {
        var (top, bottom) = WeChatFlow.InputPanelBandRel(1048);
        Assert.True(top <= 900 && bottom >= 985, $"横带 {top}~{bottom} 必须盖住输入框 900~985");
        Assert.True(bottom < 1048, "不能扫到窗口外的任务栏");
        var (nTop, nBottom) = WeChatFlow.InputPanelBandRel(700);
        Assert.True(nTop <= 560 && nBottom >= 630, $"窄窗口横带 {nTop}~{nBottom} 应盖住输入框 552~637");
    }

    [Fact]
    public void 发送按钮识别_含发送二字的草稿不能被滤掉()
    {
        // 实测 1920 宽全屏：草稿「验收测试：这行字不会发送」中心 x=414（0.216W），
        // 右下角「发送」按钮中心 x=1881（0.98W）。旧写法"文本含发送就丢"把草稿整个滤掉
        // → 输入框明明有字却判「读回为空」，三次重点位全白跑（真实事故）。
        Assert.False(WeChatFlow.IsSendButtonLabel("验收测试：这行字不会发送", 414.5 / 1920));
        Assert.False(WeChatFlow.IsSendButtonLabel("发送", 0.5));          // 聊天内容里单独的"发送"
        Assert.True(WeChatFlow.IsSendButtonLabel("发送", 1881.0 / 1920));
        Assert.True(WeChatFlow.IsSendButtonLabel("发 送", 0.96));          // OCR 丢掉空格也算按钮
        Assert.False(WeChatFlow.IsSendButtonLabel("明天下午三点开会", 0.96));
    }

    // ================= 路由句式 =================

    private static TaskRouter NewRouter() =>
        new(ToolFactory.CreateDefault(new QiangAssistant.Core.ToolServices { Log = new StubLog(), Settings = new AppSettings() }));

    [Fact]
    public void 路由_正序发消息_默认只输入待按Enter()
    {
        var intent = NewRouter().Parse("微信给张三发消息明天下午三点开会", new(), new());
        Assert.Equal("wechat.prepare_message", intent!.ToolId);
        Assert.Equal("张三", intent.Parameters["contact"]);
        Assert.Equal("明天下午三点开会", intent.Parameters["text"]);
    }

    [Fact]
    public void 路由_明确说发送才代发()
    {
        var intent = NewRouter().Parse("微信给张三发消息明天开会并发送", new(), new());
        Assert.Equal("wechat.send_message", intent!.ToolId);
        Assert.Equal("明天开会", intent.Parameters["text"]);
    }

    [Fact]
    public void 路由_口语前缀清理()
    {
        // 用户原话示例：「给小乐发消息了，问他下班了没有」→ 内容应为「下班了没有」
        var intent = NewRouter().Parse("给小乐发消息了，问他下班了没有", new(), new());
        Assert.Equal("wechat.prepare_message", intent!.ToolId);
        Assert.Equal("小乐", intent.Parameters["contact"]);
        Assert.Equal("下班了没有", intent.Parameters["text"]);
    }

    [Fact]
    public void 路由_联系人后缀被剥离()
    {
        var intent = NewRouter().Parse("给李四联系人发消息你好呀", new(), new());
        Assert.Equal("wechat.prepare_message", intent!.ToolId);
        Assert.Equal("李四", intent.Parameters["contact"]);
        Assert.Equal("你好呀", intent.Parameters["text"]);
    }

    [Fact]
    public void 路由_倒序发消息()
    {
        var intent = NewRouter().Parse("微信发消息给王五：下午三点开会", new(), new());
        Assert.Equal("wechat.prepare_message", intent!.ToolId);
        Assert.Equal("王五", intent.Parameters["contact"]);
        Assert.Equal("下午三点开会", intent.Parameters["text"]);
    }

    [Fact]
    public void 路由_没有内容的发消息先找联系人()
    {
        var intent = NewRouter().Parse("微信给赵六发消息", new(), new());
        Assert.Equal("wechat.find_contact", intent!.ToolId);
        Assert.Equal("赵六", intent.Parameters["contact"]);
    }

    [Fact]
    public void 路由_问某人某事就是发消息不是只开聊天()
    {
        // 用户原话（真实回归）：这句掉给 LLM 后它挑了 wechat.open_chat，聊天框打开、话没输入，
        // 看起来就像「微信发消息功能坏了」。规则层必须自己接住。
        var intent = NewRouter().Parse("打开微信，问小乐要买鞋子干什么", new(), new());
        Assert.Equal("wechat.prepare_message", intent!.ToolId);
        Assert.Equal("小乐", intent.Parameters["contact"]);
        Assert.Equal("要买鞋子干什么", intent.Parameters["text"]);
    }

    [Fact]
    public void 路由_问下加内容也只输入不代发()
    {
        var intent = NewRouter().Parse("打开微信问下小李明天几点到", new(), new());
        Assert.Equal("wechat.prepare_message", intent!.ToolId);
        Assert.Equal("小李", intent.Parameters["contact"]);
        Assert.Equal("明天几点到", intent.Parameters["text"]);
    }

    [Fact]
    public void 路由_没提微信的问字句不会被误当成发消息()
    {
        foreach (var text in new[] { "问一下这个文件怎么转", "询问最大的三个文件", "这照片是谁问我要的" })
        {
            var intent = NewRouter().Parse(text, new(), new());
            // 未解析（null）也算通过：这里钉的是「别把它当成微信发消息」，不是要求它必须被接住。
            Assert.True(intent is null || !intent.ToolId.StartsWith("wechat."), $"{text} 不该走微信");
        }
    }

    [Theory]
    [InlineData("确认发送给张小明", "张小明")]
    [InlineData("确认发送", "")]
    public void 路由_第二段确认发送(string text, string contact)
    {
        var intent = NewRouter().Parse(text, new(), new());
        Assert.Equal("wechat.send_message", intent!.ToolId);
        Assert.Equal(true, intent.Parameters["confirmed"]);
        Assert.Equal(contact, intent.Parameters.GetValueOrDefault("contact")?.ToString() ?? "");
    }

    [Fact]
    public void 路由_涉及钱的不接微信规则()
    {
        var intent = NewRouter().Parse("微信给张三转账500", new(), new());
        Assert.NotEqual("wechat.send_message", intent?.ToolId);
    }

    [Fact]
    public void 路由_告诉句式()
    {
        var intent = NewRouter().Parse("微信告诉妈妈我到家了", new(), new());
        Assert.Equal("wechat.prepare_message", intent!.ToolId);
        Assert.Equal("妈妈", intent.Parameters["contact"]);
        Assert.Equal("我到家了", intent.Parameters["text"]);
    }

    // ================= 多读音人名（小乐 le/yue）场景：同音/多音/降级搜索 =================

    [Fact]
    public void 拼音反查_诊断输出_小乐相关字()
    {
        // 诊断用例：打印本机 IME 反查结果（小/晓 同音；乐 多音 le/yue）
        _output.WriteLine($"Available={PinyinHelper.Available} | {PinyinHelper.LastProbeDetail}");
        if (!PinyinHelper.Available)
        {
            _output.WriteLine("IME 拼音反查不可用（无中文 IME），模糊匹配退化为编辑距离");
            return;
        }
        foreach (var ch in new[] { '小', '晓', '乐', '勒', '仔', '崽', '在', '曾', '长' })
            _output.WriteLine($"{ch} → [{string.Join(", ", PinyinHelper.LookupAll(ch))}]");
        Assert.Contains("xiao", PinyinHelper.LookupAll('小'));
        Assert.Contains("yue", PinyinHelper.LookupAll('乐'));
    }

    [Fact]
    public void 拼音反查_多音字全部读音()
    {
        if (!PinyinHelper.Available) return; // 无 IME 环境诚实跳过（匹配器自动退化）
        Assert.True(PinyinHelper.LookupAll('长').Count >= 2, "长 应有多读音（chang/zhang）");
        Assert.True(PinyinHelper.LookupAll('曾').Count >= 2, "曾 应有多读音（ceng/zeng）");
    }

    [Fact]
    public void 匹配_小乐的同音变体()
    {
        if (!PinyinHelper.Available) return;
        // 语音输入「晓乐/小勒/晓勒」都应高分命中目标联系人「小乐」
        Assert.True(ContactFuzzyMatcher.Score("小乐", "晓乐") >= 0.9,
            $"实际 {ContactFuzzyMatcher.Score("小乐", "晓乐")}");
        Assert.True(ContactFuzzyMatcher.Score("小乐", "小勒") >= 0.9);
        Assert.True(ContactFuzzyMatcher.Score("小乐", "晓勒") >= 0.85,
            $"实际 {ContactFuzzyMatcher.Score("小乐", "晓勒")}");
    }

    [Fact]
    public void 匹配_多音字任一读音对上即可()
    {
        if (!PinyinHelper.Available) return;
        // 仔 有 zai/zi 两读：曾子 vs 曾仔 应判同音（子/仔 任一读音对上）
        Assert.True(ContactFuzzyMatcher.Score("曾子", "曾仔") >= 0.9,
            $"多音字任一读音应命中，实际 {ContactFuzzyMatcher.Score("曾子", "曾仔")}");
    }

    [Fact]
    public void 降级搜索_尝试序列()
    {
        // 用户方案：全拼字母优先（微信按拼音搜索，直接绕开错别字/模糊音）
        var a1 = WeChatFlow.BuildSearchAttempts("小乐");
        Assert.True(a1[0].StartsWith("xiao"), $"首选应为全拼 xiao…，实际 {a1[0]}");
        Assert.Contains("小乐", a1); // 原词兜底
        Assert.Single(a1.Where(a => a == "小乐")); // 不重复

        var a2 = WeChatFlow.BuildSearchAttempts("张小明");
        Assert.Equal("zhangxiaoming", a2[0]);
        Assert.Contains("张小", a2); // 前两字兜底
    }

    [Fact]
    public void 降级搜索_多音字出多个全拼变体()
    {
        // 乐 le/yue 两读 → 小乐 至少出 xiaole/xiaoyue 两个变体（搜哪个都能被微信按音匹配）
        var a = WeChatFlow.BuildSearchAttempts("小乐");
        Assert.True(a.Any(x => x.StartsWith("xiao") && (x.EndsWith("le") || x.EndsWith("yue"))),
            $"应包含多音变体，实际 [{string.Join(", ", a)}]");
    }

    [Fact]
    public void 降级搜索_纯字母原样直搜()
    {
        // 用户直接说/输入 xiaole → 原样就是最佳搜索词
        var a = WeChatFlow.BuildSearchAttempts("xiaole");
        Assert.Equal("xiaole", a[0]);
        Assert.Equal(2, a.Count); // xiaole + 前两字母 xi
    }

    // ================= 聊天标题核验（浮层遮挡场景） =================

    [Fact]
    public void 标题核验_整串与部分可见()
    {
        // 真实场景：右侧搜一搜浮层压住标题，OCR 读成「海海# +#6微信文件助」（首字被遮）
        var (m1, how1) = WeChatFlow.TitleContains("小海海", "海海# +#6微信文件助");
        Assert.True(m1);
        Assert.StartsWith("partial", how1);
        Assert.True(WeChatFlow.TitleContains("小海海", "小海海").Match);
        // 完全无关的标题不能蒙混过关
        Assert.False(WeChatFlow.TitleContains("小海海", "微信文件助手 文件传输").Match);
        Assert.False(WeChatFlow.TitleContains("小乐", "那孩子放学了").Match); // 「那孩子」≠「小乐」的任何子串
    }
}
