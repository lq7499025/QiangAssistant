using System.Diagnostics;
using System.Text.Json;
using QiangAssistant.Core;
using QiangAssistant.Tools.Tools;
using QiangAssistant.Windows.AppManagement;
using QiangAssistant.Windows.Search;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 桌面 Agent 能力单测：应用识别/窗口管理/搜索后端/文件工具/快照引用/Skill 纯逻辑/
/// 幂等守卫/任务状态机/风险与路由。真实微信/网易云/WPS/抖音的桌面验证见人工冒烟清单（HANDOFF）。
/// </summary>
public class DesktopAgentTests
{
    private sealed class StubLog : ILog
    {
        public void Debug(string msg) { } public void Info(string msg) { } public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    private static ToolServices Services(AppSettings? settings = null) =>
        new() { Log = new StubLog(), Settings = settings ?? new AppSettings() };

    // ================= 应用识别 =================

    [Theory]
    [InlineData("微信", "wechat")]
    [InlineData("weixin", "wechat")]
    [InlineData("网易云", "netease_music")]
    [InlineData("wps", "wps")]
    [InlineData("资源管理器", "explorer")]
    [InlineData("谷歌浏览器", "chrome")]
    [InlineData("notepad", "notepad")]
    public void 应用目录_按别名与Id识别(string name, string expectedAppId)
    {
        var desc = AppCatalog.Find(name);
        Assert.NotNull(desc);
        Assert.Equal(expectedAppId, desc!.AppId);
    }

    [Fact]
    public void 应用识别_综合进程名与类名()
    {
        var wechat = AppCatalog.Find("微信")!;
        Assert.True(ApplicationResolver.Matches(wechat, new AppInstance("wechat", 1, 1, "WeChat", "", "WeUIClass")));
        // 进程命中但类名不匹配（子窗口）→ 不算
        Assert.False(ApplicationResolver.Matches(wechat, new AppInstance("wechat", 1, 1, "wechat", "", "SomeChildClass")));
        // 标题关键字兜底（进程未被其他应用认领时）
        Assert.True(ApplicationResolver.Matches(wechat, new AppInstance("", 2, 2, "other", "微信", "")));
    }

    [Fact]
    public void 应用识别_标题关键字不抢别的应用的窗口()
    {
        // 冒烟真实发现：WPS 描述的标题关键字「文档」撞上 Chrome 标签页标题
        var wps = AppCatalog.Find("wps")!;
        var chromeWindow = new AppInstance("", 9, 9, "chrome", "飞书云文档 - Google Chrome", "Chrome_WidgetWin_1");
        Assert.False(ApplicationResolver.Matches(wps, chromeWindow));
    }

    [Fact]
    public void 应用解析_未运行时返回结构化错误()
    {
        var resolver = new ApplicationResolver(new StubLog(), () => []);
        // 用本机没有安装/运行的 QQ 音乐验证「彻底未运行」路径（微信/Chrome 在测试机上在跑，会命中进程级兜底）
        var qqmusic = AppCatalog.Find("qq_music")!;
        var match = resolver.FindRunning(qqmusic);
        Assert.False(match.Found);
        Assert.Equal("APP_NOT_FOUND", match.ErrorCode);
        Assert.Empty(match.Instances);
    }

    [Fact]
    public void 应用解析_进程在跑但窗口不可见时返回托盘态实例()
    {
        // 窗口枚举为空，但进程真实存在 → 返回 hwnd=0 的实例（如微信 4.x 托盘态），不误报「未安装」
        var resolver = new ApplicationResolver(new StubLog(), () => []);
        var wechat = AppCatalog.Find("微信")!;
        var match = resolver.FindRunning(wechat);
        if (Environment.MachineName.Length > 0 && Process.GetProcessesByName("weixin").Length == 0
            && Process.GetProcessesByName("wechat").Length == 0)
        {
            Assert.False(match.Found); // 本机没跑微信 → 仍未找到
            return;
        }
        Assert.True(match.Found);
        Assert.Equal(0, match.Instances[0].Hwnd);
        Assert.Contains("托盘", match.Instances[0].WindowTitle);
    }

    [Fact]
    public void 应用解析_多窗口返回全部候选()
    {
        var instances = new List<AppInstance>
        {
            new("explorer", 100, 111, "explorer", "资料", "CabinetWClass"),
            new("explorer", 100, 222, "explorer", "项目", "CabinetWClass"),
        };
        var resolver = new ApplicationResolver(new StubLog(), () => instances);
        var match = resolver.FindRunning(AppCatalog.Find("explorer")!);
        Assert.True(match.Found);
        Assert.Equal(2, match.Instances.Count);
    }

    [Fact]
    public void 未注册解析器时_app工具诚实报错()
    {
        var tool = new AppFindTool(Services());
        var result = tool.ExecuteAsync(new ToolRequest { ToolId = "app.find", Parameters = new() { ["app"] = "微信" } }, null, CancellationToken.None).Result;
        Assert.False(result.Success);
        Assert.Contains("应用管理服务", result.Error);
    }

    // ================= 窗口管理 =================

    [Fact]
    public void 窗口状态_无效句柄返回closed_关闭无效句柄返回false()
    {
        var wm = new WindowManager(new StubLog());
        Assert.Equal("closed", wm.GetState(0));
        Assert.False(wm.Close(0));
        Assert.Null(wm.GetWindow(0));
    }

    [Fact]
    public void 窗口枚举_至少有任务栏级别的真窗口或为空()
    {
        var wm = new WindowManager(new StubLog());
        var list = wm.ListWindows();
        Assert.All(list, w => Assert.NotEqual(0, w.Hwnd));
    }

    // ================= 搜索后端 =================

    [Fact]
    public void 托管搜索_命中与评分排序()
    {
        var root = Directory.CreateTempSubdirectory("qiang_search_").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "合同_2026.docx"), "x");
            File.WriteAllText(Path.Combine(root, "合同备份.docx"), "x");
            Directory.CreateDirectory(Path.Combine(root, "合同文件夹"));
            var backend = new ManagedSearchBackend(new StubLog());
            var result = backend.Search(new FileSearchRequest { Query = "合同", Root = root, Limit = 10 }, CancellationToken.None);
            Assert.Equal("managed", result.Backend);
            Assert.Equal(3, result.Hits.Count);
            Assert.All(result.Hits, h => Assert.Contains("合同", h.MatchedName));
            // 全名匹配 1.0 > 前缀 0.7：两个文件都是前缀命中，文件夹包含「合同」也在列
            Assert.True(result.DurationMs >= 0);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void 托管搜索_通配符与目录过滤()
    {
        var root = Directory.CreateTempSubdirectory("qiang_search_").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "a.docx"), "x");
            File.WriteAllText(Path.Combine(root, "b.txt"), "x");
            var backend = new ManagedSearchBackend(new StubLog());
            var result = backend.Search(new FileSearchRequest
            { Query = "", Pattern = "*.docx", Root = root, Limit = 10, IncludeDirectories = false }, CancellationToken.None);
            Assert.Single(result.Hits);
            Assert.Contains("a.docx", result.Hits[0].Path);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void 托管搜索_支持取消()
    {
        var root = Directory.CreateTempSubdirectory("qiang_cancel_").FullName;
        try
        {
            for (int i = 0; i < 800; i++)
                File.WriteAllText(Path.Combine(root, $"f{i:00000}.dat"), "x");
            var backend = new ManagedSearchBackend(new StubLog());
            using var cts = new CancellationTokenSource();
            var task = Task.Run(() => backend.Search(new FileSearchRequest
            { Query = "f", Root = root, Limit = 800 }, cts.Token));
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => task.GetAwaiter().GetResult());
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void Everything缺失时自动回退托管后端()
    {
        // "C:\disabled" 是显式禁用哨兵：即使本机装了 Everything 也强制走回退路径（确定性测试）
        var settings = new AppSettings { EverythingPath = @"C:\disabled" };
        var everything = new EverythingSearchBackend(settings, new StubLog());
        var managed = new ManagedSearchBackend(new StubLog());
        var baseServices = Services(settings);
        var services = new ToolServices
        {
            Log = baseServices.Log,
            Settings = settings,
            SearchBackends = new ISearchBackend[] { everything, managed },
        };
        var tool = new FileSearchTool(services);
        var root = Directory.CreateTempSubdirectory("qiang_fallback_").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "目标文件.txt"), "x");
            Assert.False(everything.IsAvailable());
            var result = tool.ExecuteAsync(new ToolRequest
            {
                ToolId = "file.search",
                Parameters = new() { ["query"] = "目标文件", ["root"] = root },
            }, null, CancellationToken.None).Result;
            Assert.True(result.Success);
            Assert.Equal("managed", result.Data["backend"]);
            Assert.Equal(1, Convert.ToInt32(result.Data["result_count"]));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void AllowedSearchRoots_白名单外拒绝搜索()
    {
        var settings = new AppSettings();
        settings.AllowedSearchRoots.Add(@"C:\AllowedOnly");
        var (root1, err1) = SearchScope.Validate(settings, @"C:\Windows\System32");
        Assert.Null(root1);
        Assert.Contains("不在允许范围", err1);
        var (root2, err2) = SearchScope.Validate(settings, null); // 默认根（用户目录）
        Assert.Null(root2);
        Assert.Contains("不在允许范围", err2);
    }

    // ================= 文件工具 =================

    [Fact]
    public void 路径校验_存在与不存在()
    {
        var tool = new VerifyPathTool(Services());
        var dir = Directory.CreateTempSubdirectory("qiang_verify_");
        var file = Path.Combine(dir.FullName, "x.txt");
        File.WriteAllText(file, "x");

        var ok1 = tool.ExecuteAsync(new ToolRequest { Parameters = new() { ["path"] = dir.FullName } }, null, CancellationToken.None).Result;
        Assert.True(ok1.Success);
        Assert.Equal(true, ok1.Data["is_directory"]);

        var ok2 = tool.ExecuteAsync(new ToolRequest { Parameters = new() { ["path"] = file } }, null, CancellationToken.None).Result;
        Assert.True(ok2.Success);
        Assert.Equal(false, ok2.Data["is_directory"]);

        var bad = tool.ExecuteAsync(new ToolRequest { Parameters = new() { ["path"] = @"C:\nope\nope\nope" } }, null, CancellationToken.None).Result;
        Assert.False(bad.Success);
        Assert.Equal("PATH_NOT_FOUND", bad.Data["error_code"]);
        try { dir.Delete(true); } catch { }
    }

    [Fact]
    public void 找文件夹_唯一命中返回路径_多个候选不猜测()
    {
        var root = Directory.CreateTempSubdirectory("qiang_folder_").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "合同资料"));
            Directory.CreateDirectory(Path.Combine(root, "备份"));
            var baseServices = Services();
            var services = new ToolServices
            {
                Log = baseServices.Log,
                Settings = baseServices.Settings,
                SearchBackends = new ISearchBackend[] { new ManagedSearchBackend(baseServices.Log) },
            };

            var tool = new FindFolderTool(services);
            var unique = tool.ExecuteAsync(new ToolRequest
            { Parameters = new() { ["name"] = "合同资料", ["root"] = root } }, null, CancellationToken.None).Result;
            Assert.True(unique.Success);
            Assert.Contains("合同资料", unique.Message);

            Directory.CreateDirectory(Path.Combine(root, "合同资料2025"));
            var multi = tool.ExecuteAsync(new ToolRequest
            { Parameters = new() { ["name"] = "合同资料", ["root"] = root } }, null, CancellationToken.None).Result;
            Assert.False(multi.Success);
            Assert.Equal("AMBIGUOUS", multi.Data["error_code"]);
            Assert.Equal(true, multi.Data["needs_user_input"]);

            var none = tool.ExecuteAsync(new ToolRequest
            { Parameters = new() { ["name"] = "根本不存在的目录xyz", ["root"] = root } }, null, CancellationToken.None).Result;
            Assert.False(none.Success);
            Assert.Equal("PATH_NOT_FOUND", none.Data["error_code"]);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    // ================= 浏览器快照/引用号 =================

    [Fact]
    public void 快照有效期_C端双重校验()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var fresh = new Dictionary<string, object?> { ["expires_at"] = now + 60 };
        var expired = new Dictionary<string, object?> { ["expires_at"] = now - 1 };
        Assert.Null(BrowserRefHelpers.CheckSnapshotFresh(fresh, (int)now).Error);
        Assert.StartsWith("REF_EXPIRED", BrowserRefHelpers.CheckSnapshotFresh(expired, (int)now).Error);
        Assert.StartsWith("快照不可用", BrowserRefHelpers.CheckSnapshotFresh(null, (int)now).Error);
    }

    [Fact]
    public void 快照查找_命中_未命中_多候选()
    {
        var snapshot = new Dictionary<string, object?>
        {
            ["nodes"] = JsonSerializer.Deserialize<JsonElement>(
                """
                [
                  {"ref":"e1","role":"link","name":"首页","text":"","href":"https://x.com/"},
                  {"ref":"e2","role":"button","name":"搜索","text":"","href":null},
                  {"ref":"e3","role":"link","name":"搜索结果页","text":"","href":"https://x.com/s"}
                ]
                """),
        };
        var multi = BrowserRefHelpers.FindNodes(snapshot, "搜索");
        Assert.Equal(2, multi.Count);
        var miss = BrowserRefHelpers.FindNodes(snapshot, "不存在的东西");
        Assert.Empty(miss);
        var single = BrowserRefHelpers.FindNodes(snapshot, "首页");
        Assert.Single(single);
        Assert.Equal("e1", single[0]["ref"]!.ToString());
    }

    // ================= DOM 快车道：多段网页命令 =================

    [Fact]
    public void 快照失效类错误_回到重新规划而不是报错()
    {
        Assert.True(BrowserRunFlow.NeedsReplan(new Dictionary<string, object?> { ["error"] = "REF_EXPIRED" }));
        Assert.True(BrowserRunFlow.NeedsReplan(new Dictionary<string, object?> { ["error"] = "PAGE_CHANGED" }));
        Assert.True(BrowserRunFlow.NeedsReplan(new Dictionary<string, object?> { ["error"] = "REF_NOT_FOUND" }));
        Assert.False(BrowserRunFlow.NeedsReplan(new Dictionary<string, object?> { ["error"] = "VERIFY_FAILED" }));
        Assert.False(BrowserRunFlow.NeedsReplan(new Dictionary<string, object?>()));
        Assert.False(BrowserRunFlow.NeedsReplan(null));
    }

    [Fact]
    public void 不可逆拦截_按预期结局处理不重试()
    {
        var blocked = new Dictionary<string, object?>
        {
            ["error"] = "IRREVERSIBLE_ACTION_BLOCKED",
            ["message"] = "目标「发布」是不可逆操作，请自己点最后一下。",
        };
        Assert.True(BrowserRunFlow.IsBlocked(blocked));
        // 被拦时不能被 NeedsReplan 抓走：那会变成"换个引用号再撞一次发布"
        Assert.False(BrowserRunFlow.NeedsReplan(blocked));
        Assert.Contains("自己点", BrowserRunFlow.UserMessage(blocked, "兜底文案"));
        Assert.Equal("兜底文案", BrowserRunFlow.UserMessage(new Dictionary<string, object?>(), "兜底文案"));
    }

    /// <summary>
    /// 抖音真机（2026-09-25）：连着自动搜几次后整页换成「验证码中间页」，DOM 里 0 个元素。
    /// 快照必须把这页标出来——不标的话规划器把它当空白页一轮一轮空转，7 轮 / 60 秒才说实话。
    /// </summary>
    [Fact]
    public void 整页人机验证_快照这一步就停手()
    {
        var challenge = new Dictionary<string, object?>
        {
            ["title"] = "验证码中间页", ["node_count"] = 0, ["challenge"] = true,
        };
        Assert.True(BrowserRunFlow.IsChallenge(challenge));
        Assert.Contains("验证码", BrowserRunFlow.ChallengeMessage);
        Assert.DoesNotContain("pointer events", BrowserRunFlow.ChallengeMessage);
        // 红线：不能变成"我来替你点验证"
        Assert.Contains("自己点", BrowserRunFlow.ChallengeMessage);
        Assert.False(BrowserRunFlow.IsChallenge(new Dictionary<string, object?> { ["title"] = "抖音", ["node_count"] = 87 }));
        Assert.False(BrowserRunFlow.IsChallenge(null));
    }

    /// <summary>
    /// 抖音真机（2026-09-25）：搜索词已经填上，正要提交时右侧弹出登录面板，
    /// Playwright 报的是几百字的 click 重试日志。判成登录墙要停下来让人登录（红线：不碰账号密码），
    /// 判不成也不能把那坨日志原样端给用户。
    /// </summary>
    [Theory]
    [InlineData("点击失败: Locator.click: Timeout 8000ms exceeded. - <div id=\"login-full-panel-17irx\"> subtree intercepts pointer events", true)]
    [InlineData("点击失败: 页面上有验证码弹窗", true)]
    [InlineData("点击失败: 扫码登录面板挡住了", true)]
    [InlineData("REF_EXPIRED", false)]
    [InlineData("元素已经不在页面上了", false)]
    // 抖音真机（2026-09-25 傍晚）：视频弹层盖住背后的搜索结果卡片，报的也是 intercepts pointer events，
    // 但那一页根本没让登录——判成登录墙会把用户支去登录一个已经播起来的页面。
    [InlineData("点击失败: Locator.click: Timeout 8000ms exceeded. - <div class=\"player-root modal-mask\"> subtree intercepts pointer events", false)]
    [InlineData("", false)]
    public void 登录墙判定(string err, bool expectWall)
    {
        var resp = new Dictionary<string, object?> { ["error"] = err };
        var wall = BrowserRunFlow.LoginWall(resp);
        Assert.Equal(expectWall, wall is not null);
        if (wall is not null)
        {
            Assert.Contains("登录", wall);
            Assert.DoesNotContain("pointer events", wall);   // 引擎内部话术不能出现在给用户的那句里
        }
    }

    [Fact]
    public void 浮层挡住_不是登录墙就重新读页面()
    {
        var overlay = new Dictionary<string, object?>
        {
            ["error"] = "点击失败: <div class=\"player-root\"> subtree intercepts pointer events",
        };
        Assert.True(BrowserRunFlow.BlockedByOverlay(overlay));
        Assert.Null(BrowserRunFlow.LoginWall(overlay));

        var login = new Dictionary<string, object?>
        {
            ["error"] = "点击失败: <div id=\"login-full-panel-17irx\"> subtree intercepts pointer events",
        };
        Assert.False(BrowserRunFlow.BlockedByOverlay(login));  // 这一下得留给用户登录，不能反复重规划
        Assert.NotNull(BrowserRunFlow.LoginWall(login));

        // 抖音实测：没滚到的结果卡片被 content-visibility 跳过，click_ref 等满 8 秒报这个，
        // 同样该回炉重读页面，而不是把 Playwright 的重试日志当结论丢给用户
        Assert.True(BrowserRunFlow.BlockedByOverlay(new Dictionary<string, object?>
        {
            ["error"] = "点击失败: Locator.click: Timeout 8000ms exceeded. - element is not visible",
        }));

        Assert.False(BrowserRunFlow.BlockedByOverlay(new Dictionary<string, object?> { ["error"] = "REF_EXPIRED" }));
    }

    /// <summary>
    /// 抖音真机（2026-09-25 晚）：模型一次排了 8 步 click_ref，第一张卡片点开的是 in-page 弹层
    /// （网址只多了 ?modal_id=），Navigated 判不出跳转，于是第二、第三张也照旧清单点下去——
    /// 结果页被一路点穿。click 这一步的判据必须比 Navigated 严；但点了网址没动的（展开菜单）
    /// 不能也回炉，否则快车道就退化成每步一问模型。
    /// </summary>
    [Theory]
    [InlineData("https://www.douyin.com/search/%E7%BD%97%E6%B0%B8%E6%B5%A9", "https://www.douyin.com/search/%E7%BD%97%E6%B0%B8%E6%B5%A9?modal_id=7654", true)]
    [InlineData("https://www.douyin.com/search/x", "https://www.douyin.com/search/x#hot", true)]
    [InlineData("https://www.douyin.com/search/x?type=video", "https://www.douyin.com/search/x?type=video&cvid=1", true)]
    [InlineData("https://www.douyin.com/search/x", "https://www.douyin.com/search/x", false)]
    [InlineData("https://www.douyin.com/search/x", "", false)]      // 取不到网址时不瞎折返
    public void 点完网址有任何变化就重新读页面(string before, string after, bool expectReplan) =>
        Assert.Equal(expectReplan, BrowserRunFlow.ClickMoved(before, after));

    [Fact]
    public void 引擎长错误_收成一句人话()
    {
        var blob = "点击失败: Locator.click: Timeout 8000ms exceeded.\n" +
                   string.Join("\n", Enumerable.Repeat("  - retrying click action", 40));
        var shorted = BrowserRunFlow.Shorten(blob);
        Assert.True(shorted.Length <= 161);            // 160 字 + 省略号
        Assert.DoesNotContain("\n", shorted);
        Assert.EndsWith("…", shorted);
        Assert.Equal("", BrowserRunFlow.Shorten(null));
        Assert.Equal("REF_EXPIRED", BrowserRunFlow.Shorten("REF_EXPIRED"));
    }

    [Fact]
    public void 页面跳转判定_只看源与路径()
    {
        Assert.False(BrowserRunFlow.Navigated("https://a.com/s?q=x#top", "https://a.com/s?q=x"));
        Assert.False(BrowserRunFlow.Navigated("https://a.com/s", "https://a.com/s/"));
        Assert.True(BrowserRunFlow.Navigated("https://a.com/s?q=x", "https://a.com/video/123"));
        // Bing 点一下结果就重写 cvid：这不算换页，否则每个动作都要重新快照+规划，快车道白做
        Assert.False(BrowserRunFlow.Navigated("https://cn.bing.com/search?q=小秘&cvid=343D260A",
                                             "https://cn.bing.com/search?q=小秘&cvid=183DF5DD"));
        // 拿不到 URL（组件没回）时不能凭空判定跳转
        Assert.False(BrowserRunFlow.Navigated("https://a.com/s", ""));
        Assert.False(BrowserRunFlow.Navigated(null, "https://a.com/s"));
    }

    [Fact]
    public void 重复open判定_连query一起看()
    {
        // 换关键词是一次正经跳转，不能被"已经在这一页"跳掉
        Assert.False(BrowserRunFlow.AlreadyOn("https://a.com/search?q=苹果", "https://a.com/search?q=小秘"));
        Assert.True(BrowserRunFlow.AlreadyOn("https://a.com/search?q=小秘&cvid=1", "https://a.com/search?q=小秘#top"));
        Assert.True(BrowserRunFlow.AlreadyOn("https://a.com/", "https://a.com"));
        // URL 缺失时放行 open，不能把跳转判成重复
        Assert.False(BrowserRunFlow.AlreadyOn("", "https://a.com"));
    }

    [Fact]
    public void 识别规划器从头重排()
    {
        var visited = new[] { "https://www.bing.com/", "https://www.bing.com/search?q=%E6%A9%99" };
        var reopen = new List<Dictionary<string, object?>>
        {
            new() { ["action"] = "open", ["url"] = "https://cn.bing.com" },
            new() { ["action"] = "fill_ref", ["ref"] = "e13", ["text"] = "强哥小秘" },
        };
        // 人已经在点开的答案页上，计划却回头要开去过的搜索站：这就是重排信号
        Assert.True(BrowserRunFlow.RestartsFromScratch(reopen, visited, "https://www.pcsoft.com.cn/soft/177054.html"));
        // 刚 open 完首页、计划接着 open 同站结果页：正常推进，不是重排
        Assert.False(BrowserRunFlow.RestartsFromScratch(reopen, visited, "https://www.bing.com/?mkt=zh-CN"));
        // 第一句不是 open 就不算重排
        Assert.False(BrowserRunFlow.RestartsFromScratch(
            new List<Dictionary<string, object?>> { new() { ["action"] = "click_ref", ["ref"] = "e5" } }, visited,
            "https://www.pcsoft.com.cn/soft/1"));
        // 去的是一个没去过的站（多站任务是正经的）不算重排
        Assert.False(BrowserRunFlow.RestartsFromScratch(
            new List<Dictionary<string, object?>> { new() { ["action"] = "open", ["url"] = "https://bilibili.com" } }, visited,
            "https://www.pcsoft.com.cn/soft/1"));
        Assert.Empty(BrowserRunFlow.VisitedUrls(new()));
        Assert.Equal("bing.com", BrowserRunFlow.SiteOf("https://cn.bing.com/search?q=1"));
        Assert.Equal("", BrowserRunFlow.SiteOf("不是网址"));
    }

    [Fact]
    public void 计划解析_词表外动作与submit布尔都按DOM契约走()
    {
        var plan = new Dictionary<string, object?>
        {
            ["steps"] = JsonSerializer.Deserialize<JsonElement>(
                """
                [
                  {"action":"fill_ref","ref":"e2","text":"罗永浩","submit":true},
                  {"action":"rm_rf_root","ref":"e1"},
                  {"action":"click_ref","ref":"e7"},
                  {"action":"wait","ms":800},
                  {"action":"observe","purpose":"等结果渲染"},
                  {"action":"finish","text":"停在发布前"}
                ]
                """),
        };
        var steps = BrowserRunFlow.ParseSteps(plan);
        Assert.Equal(5, steps.Count);   // 越界动作被丢掉，其余全保留
        Assert.DoesNotContain(steps, s => s.GetValueOrDefault("action")?.ToString() == "rm_rf_root");
        Assert.True(BrowserRunFlow.JsonBool(steps[0].GetValueOrDefault("submit")));
        Assert.False(BrowserRunFlow.JsonBool(steps[1].GetValueOrDefault("submit")));
        Assert.True(BrowserRunFlow.JsonBool(true));
    }

    [Fact]
    public void 同一元素重复动作_两次就止损()
    {
        var done = new List<string> { "fill_ref e13 强哥小秘", "click_ref e5" };
        // 同一个框填不同内容不算打转
        Assert.False(BrowserRunFlow.IsStuck(done, "fill_ref e13 杭州天气"));
        Assert.False(BrowserRunFlow.IsStuck(done, "click_ref e5"));
        Assert.True(BrowserRunFlow.IsStuck(done.Concat(new[] { "click_ref e5" }), "click_ref e5"));
    }

    [Fact]
    public void 播放类任务收尾才做video校验()
    {
        Assert.True(BrowserRunFlow.LooksLikePlayback("打开抖音网页版，播放罗永浩的最新的抖音视频"));
        Assert.True(BrowserRunFlow.LooksLikePlayback("帮我在b站看老罗的采访"));
        Assert.False(BrowserRunFlow.LooksLikePlayback("打开网易网页邮箱把草稿箱里那封看一下"));
    }

    // ================= 网易云 Skill 纯逻辑 =================

    private static OcrItem Item(string text, int x, int y, double conf = 0.9)
    {
        var cx = x; var cy = y;
        return new OcrItem(text, conf, new[] { cx - 30, cy - 8, cx + 30, cy - 8, cx + 30, cy + 8, cx - 30, cy + 8 });
    }

    [Fact]
    public void 网易云_歌手歌名语义解析()
    {
        // 「播放邓紫棋的唯一」→ 搜索词「唯一 邓紫棋」（歌名在前），不是整句任务
        var q1 = NeteaseFlow.ParseSongQuery("打开网易云音乐播放邓紫棋的唯一");
        Assert.Equal("邓紫棋", q1.Artist);
        Assert.Equal("唯一", q1.Song);
        Assert.Equal("唯一 邓紫棋", q1.SearchText);
        Assert.Contains("唯一", q1.SongKeywords);
        Assert.Contains("邓紫棋", q1.ArtistKeywords);

        var q2 = NeteaseFlow.ParseSongQuery("播放周杰伦的稻香");
        Assert.Equal("周杰伦", q2.Artist);
        Assert.Equal("稻香", q2.Song);
        Assert.Equal("稻香 周杰伦", q2.SearchText);

        // 无「X的Y」结构 → 清洗后整段作为搜索词
        var q3 = NeteaseFlow.ParseSongQuery("播放晴天");
        Assert.Null(q3.Artist);
        Assert.Contains("晴天", q3.SearchText);
        Assert.NotEmpty(q3.AllKeywords);
    }

    [Fact]
    public void 网易云_候选过滤_排除分类卡片与顶部区()
    {
        var query = new NeteaseFlow.SongQuery("唯一 邓紫棋", "邓紫棋", "唯一",
            new List<string> { "唯一", "邓紫棋" }, new List<string> { "唯一" }, new List<string> { "邓紫棋" });
        var rect = new RectI(0, 0, 1000, 800);
        var items = new List<OcrItem>
        {
            Item("搜索 唯一 邓紫棋", 500, 60),     // 顶部搜索区 → 排除
            Item("歌单 邓紫棋独家", 500, 200),      // 分类卡片 → 排除
            Item("邓紫棋 唯一", 500, 300),          // 歌名+歌手全命中（强）
            Item("唯一", 500, 360),                 // 仅歌名（弱）
        };
        // 强命中优先：只返回「邓紫棋 唯一」这一条
        var candidates = NeteaseFlow.FindCandidates(items, query, rect);
        Assert.Single(candidates);
        Assert.True(candidates[0].SongHit && candidates[0].ArtistHit);
        Assert.NotNull(NeteaseFlow.PickAutoPlayable(candidates));
    }

    [Fact]
    public void 网易云_cover翻唱不当作歌手本人()
    {
        // 用户截图真实场景：「唯一(cover:邓紫棋)」是别人翻唱，不能因文字含「邓紫棋」就当强命中；
        // 「稻香(原唱：周杰伦)」同理——演奏者不是周杰伦（真实冒烟发现）
        var query = new NeteaseFlow.SongQuery("唯一 邓紫棋", "邓紫棋", "唯一",
            new List<string> { "唯一", "邓紫棋" }, new List<string> { "唯一" }, new List<string> { "邓紫棋" });
        var rect = new RectI(0, 0, 1000, 800);
        var coverOnly = new List<OcrItem> { Item("唯一（cover:邓紫棋） 你的憧憬 弥猫7七", 500, 300) };
        var cover = NeteaseFlow.FindCandidates(coverOnly, query, rect).Single();
        Assert.True(cover.SongHit);
        Assert.False(cover.ArtistHit); // cover 段剔除后歌手不命中
        Assert.Null(NeteaseFlow.PickAutoPlayable(new List<NeteaseFlow.Candidate> { cover })); // 不自动播翻唱

        // 真身与翻唱同屏 → 只会选中真身
        var mixed = new List<OcrItem>
        {
            Item("唯一（cover:邓紫棋） 你的憧憬 弥猫7七", 500, 300),
            Item("邓紫棋 唯一", 500, 380),
        };
        var pick = NeteaseFlow.PickAutoPlayable(NeteaseFlow.FindCandidates(mixed, query, rect));
        Assert.NotNull(pick);
        Assert.Equal("邓紫棋 唯一", pick!.Title);

        // 原唱标记同理
        var yuanchang = new List<OcrItem> { Item("稻香 (钢琴版) (原唱：周杰伦)", 500, 300) };
        var q2 = new NeteaseFlow.SongQuery("稻香 周杰伦", "周杰伦", "稻香",
            new List<string> { "稻香", "周杰伦" }, new List<string> { "稻香" }, new List<string> { "周杰伦" });
        var c2 = NeteaseFlow.FindCandidates(yuanchang, q2, rect).Single();
        Assert.False(c2.ArtistHit);
        Assert.Null(NeteaseFlow.PickAutoPlayable(new List<NeteaseFlow.Candidate> { c2 }));
    }

    [Fact]
    public void 网易云_纵向行合并歌手与歌名()
    {
        // 真实布局：网易云列表歌名一行、「歌手-专辑」紧贴下一行，单行匹配看不到歌手（稻香 周杰伦 冒烟发现）
        var query = new NeteaseFlow.SongQuery("稻香 周杰伦", "周杰伦", "稻香",
            new List<string> { "稻香", "周杰伦" }, new List<string> { "稻香" }, new List<string> { "周杰伦" });
        var rect = new RectI(0, 0, 1000, 800);
        var items = new List<OcrItem>
        {
            Item("稻香", 500, 300),                       // 歌名行
            Item("周杰伦 - 魔杰座", 500, 332),            // 歌手行（纵相邻 32px）
            Item("稻香", 500, 420),                       // 另一首同名歌（歌手行不相邻）
            Item("某某翻唱组合", 500, 452),
        };
        var candidates = NeteaseFlow.FindCandidates(items, query, rect);
        var strong = candidates.Where(c => c.SongHit && c.ArtistHit).ToList();
        Assert.Single(strong); // 只有第一组（稻香+周杰伦）被合并成强候选
        Assert.Contains("周杰伦", strong[0].Title);
        Assert.Equal("稻香 周杰伦 - 魔杰座", strong[0].Title);
        Assert.NotNull(NeteaseFlow.PickAutoPlayable(candidates));
    }

    [Fact]
    public void 网易云_双列布局跨列不误合并()
    {
        // 用户截图真实布局：综合页双列，右列「唯一(cover:邓紫棋)」与左列歌手行「G.E.M.邓紫棋」
        // 纵距仅 ~25px——x 邻接 guard 太松时会吸成第二个假强候选 → 误判 AMBIGUOUS 不播放
        var query = new NeteaseFlow.SongQuery("唯一 邓紫棋", "邓紫棋", "唯一",
            new List<string> { "唯一", "邓紫棋" }, new List<string> { "唯一" }, new List<string> { "邓紫棋" });
        var rect = new RectI(0, 0, 1600, 900);
        var items = new List<OcrItem>
        {
            Item("歌手：G.E.M.邓紫棋", 800, 375),            // 歌手卡 → 分类排除
            Item("单曲", 430, 478),
            Item("播放", 490, 478),                           // 播放全部按钮（无关键词）
            Item("唯一", 430, 520),                           // 左列目标歌名
            Item("G.E.M.邓紫棋", 470, 545),                   // 左列歌手行（纵相邻 25px）
            Item("唯一（cover：邓紫棋）", 930, 520),          // 右列翻唱标题
            Item("小螺如语", 930, 545),                       // 右列歌手（无关键词）
            Item("唯一", 430, 590),                           // 左列第二首「唯一」(苦五人)
            Item("苦五人", 470, 615),
            Item("多远都要在一起", 930, 590),                 // 右列另一首
            Item("G.E.M.邓紫棋", 970, 615),
        };
        var candidates = NeteaseFlow.FindCandidates(items, query, rect);
        var strong = candidates.Where(c => c.SongHit && c.ArtistHit).ToList();
        Assert.Single(strong); // 只有左列「唯一 + G.E.M.邓紫棋」是真强候选
        Assert.Equal("唯一 G.E.M.邓紫棋", strong[0].Title);
        var pick = NeteaseFlow.PickAutoPlayable(candidates);
        Assert.NotNull(pick);
        Assert.Equal("唯一 G.E.M.邓紫棋", pick!.Title);
    }

    [Fact]
    public void 网易云_多强候选或仅弱命中不自动播放()
    {
        var ambiguous = new List<NeteaseFlow.Candidate>
        {
            new("邓紫棋 唯一 live", 1, 2, 2, true, true),
            new("邓紫棋 唯一 remix", 1, 3, 2, true, true),
        };
        Assert.Null(NeteaseFlow.PickAutoPlayable(ambiguous)); // 不唯一 → 必须问用户

        var weakOnly = new List<NeteaseFlow.Candidate> { new("唯一", 1, 2, 1, true, false) };
        Assert.Null(NeteaseFlow.PickAutoPlayable(weakOnly)); // 只有弱命中 → 不自动播
    }

    // ---- 2026-09-23 真实事故：回车被搜索联想下拉吃掉，OCR 读到的是联想行不是单曲列表 ----

    private static NeteaseFlow.SongQuery 唯一邓紫棋() =>
        new("唯一 邓紫棋", "邓紫棋", "唯一",
            new List<string> { "唯一", "邓紫棋" }, new List<string> { "唯一" }, new List<string> { "邓紫棋" });

    [Fact]
    public void 网易云_联想下拉相邻行不粘成怪物候选()
    {
        // 真实日志原文（app-20260923.log 20:20:59）：候选被拼成
        // 「Q唯—邓紫棋dj Q唯—邓紫棋时光音乐会」——两行联想词各带歌手，本就不该互相补齐。
        var rect = new RectI(0, 0, 1000, 800);
        var items = new List<OcrItem>
        {
            Item("Q唯一—邓紫棋", 270, 113),          // 最该播的那行，落在顶部排除区
            Item("Q唯—邓紫棋伴奏", 270, 153),
            Item("Q唯—邓紫棋dj", 270, 233),
            Item("Q唯—邓紫棋时光音乐会", 270, 273),
            Item("Q唯—邓紫棋mv", 270, 313),
            Item("Q唯—邓紫棋0.8", 270, 353),
            Item("Q唯—邓紫棋钢琴版", 270, 393),
        };
        var candidates = NeteaseFlow.FindCandidates(items, 唯一邓紫棋(), rect);
        Assert.NotEmpty(candidates);
        // 一行联想词最多一个「—」；粘成怪物候选时会出现两个（真实日志：两行拼一行）
        Assert.All(candidates, c => Assert.True(
            System.Text.RegularExpressions.Regex.Matches(c.Title, "—").Count <= 1,
            $"一行只可能有一个分隔符：{c.Title}"));
        Assert.All(candidates, c => Assert.True(
            System.Text.RegularExpressions.Regex.Matches(c.Title, "邓紫棋").Count == 1,
            $"歌手名只出现一次：{c.Title}"));
        Assert.Null(NeteaseFlow.PickAutoPlayable(candidates)); // 且绝不自动播这些
    }

    [Fact]
    public void 网易云_底部播放条不当作搜索结果()
    {
        // 真实日志（21:22 冒烟）：结果页还在转圈，整屏唯一读得到的就是常驻的「正在播放」条
        // ——上一首歌的「唯一 / G.E.M.邓紫棋」。它成了唯一弱候选 → AMBIGUOUS 反问用户，
        // 而双击那条什么也不会发生。列表带必须把它排掉。
        var rect = new RectI(0, 0, 1280, 760);
        var stripOnly = new List<OcrItem>
        {
            Item("综合 单曲 歌单 歌手", 640, 200),   // 页签行（无关键词）
            Item("唯一", 200, 715),                  // 播放条：上一首歌名
            Item("G.E.M.邓紫棋", 200, 733),          // 播放条：上一首歌手
        };
        Assert.Empty(NeteaseFlow.FindCandidates(stripOnly, 唯一邓紫棋(), rect));

        // 列表真渲染了 → 照常命中，播放条那两行不参与
        var loaded = new List<OcrItem>
        {
            Item("唯一", 430, 300),
            Item("G.E.M.邓紫棋 - 启示录", 470, 325),
            Item("唯一", 200, 715),
            Item("G.E.M.邓紫棋", 200, 733),
        };
        var pick = NeteaseFlow.PickAutoPlayable(NeteaseFlow.FindCandidates(loaded, 唯一邓紫棋(), rect));
        Assert.NotNull(pick);
        Assert.Equal("唯一 G.E.M.邓紫棋 - 启示录", pick!.Title);
    }

    [Fact]
    public void 网易云_原唱与版本变体同屏只自动播原唱()
    {
        // 「一步到位」的判据：结果页里原唱那行必须单独成为强候选，变体行不能把它挤成歧义。
        var rect = new RectI(0, 0, 1000, 800);
        var items = new List<OcrItem>
        {
            Item("唯一", 300, 300),
            Item("G.E.M.邓紫棋 - 启示录", 300, 332),
            Item("唯一—邓紫棋钢琴版", 300, 400),
            Item("唯一—邓紫棋dj", 300, 440),
        };
        var candidates = NeteaseFlow.FindCandidates(items, 唯一邓紫棋(), rect);
        var pick = NeteaseFlow.PickAutoPlayable(candidates);
        Assert.NotNull(pick);
        Assert.Equal("唯一 G.E.M.邓紫棋 - 启示录", pick!.Title);
        Assert.All(candidates.Where(c => c.Title.Contains("钢琴版") || c.Title.Contains("dj")),
            c => Assert.True(c.Versioned));
    }

    [Theory]
    [InlineData("唯一—邓紫棋dj", true)]
    [InlineData("唯一—邓紫棋0.8", true)]
    [InlineData("唯一—邓紫棋钢琴版", true)]
    [InlineData("唯一—邓紫棋伴奏", true)]
    [InlineData("唯一 (Live)", true)]
    [InlineData("邓紫棋 唯一", false)]
    [InlineData("G.E.M.邓紫棋 - 启示录", false)]
    [InlineData("唯一", false)]
    public void 网易云_非原唱版本标记识别(string text, bool expected) =>
        Assert.Equal(expected, NeteaseFlow.IsVersionTake(text));

    [Theory]
    [InlineData("Q唯一—邓紫棋", "唯一—邓紫棋")]
    [InlineData("Q唯—邓紫棋dj", "唯—邓紫棋dj")]
    [InlineData("G.E.M.邓紫棋", "G.E.M.邓紫棋")] // 真·英文开头不动
    [InlineData("Q 小姐", "Q 小姐")]
    public void 网易云_放大镜图标噪声剥除(string text, string expected) =>
        Assert.Equal(expected, NeteaseFlow.StripIconNoise(text));

    // ================= 抖音 Skill 纯逻辑 =================

    [Fact]
    public void 抖音_搜索框与视频候选解析()
    {
        var snapshot = new Dictionary<string, object?>
        {
            ["nodes"] = JsonSerializer.Deserialize<JsonElement>(
                """
                [
                  {"ref":"e1","role":"searchbox","name":"搜索视频、用户","text":"","href":null},
                  {"ref":"e2","role":"link","name":"罗永浩","text":"","href":"https://www.douyin.com/video/7101"},
                  {"ref":"e3","role":"link","name":"同视频封面","text":"","href":"https://www.douyin.com/video/7101"},
                  {"ref":"e4","role":"link","name":"用户主页","text":"","href":"https://www.douyin.com/user/99"}
                ]
                """),
        };
        Assert.Equal("e1", DouyinFlow.FindSearchBox(snapshot)!["ref"]!.ToString());
        var videos = DouyinFlow.FindVideos(snapshot);
        Assert.Single(videos); // 同 href 去重；/user/ 不算视频
        Assert.Equal("e2", videos[0]["ref"]!.ToString());
    }

    /// <summary>
    /// 站点守卫判的是当前页面归属，不是"有没有搜索框"。真实事故：浏览器停在博客园，
    /// 快照照样有搜索框，douyin.search 就把整句任务打进别人的站点。
    /// </summary>
    [Theory]
    [InlineData("https://www.douyin.com/?recommend=1", true)]
    [InlineData("https://so.douyin.com/cse/search?q=罗永浩", true)]
    [InlineData("https://zzk.cnblogs.com/s?w=blog%3Abgzxs%20罗永浩", false)]
    [InlineData("https://cn.bing.com/search?q=%E6%9C%97%E6%B0%B8%E6%B5%A9", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 抖音_只在抖音站点上动手(string? url, bool expected) =>
        Assert.Equal(expected, DouyinFlow.IsDouyin(url));

    [Fact]
    public void 抖音_发布类工具风险直接拉满()
    {
        var intent = new ParsedIntent { ToolId = "douyin.publish", Parameters = new() };
        var risk = SafetyChecker.EvaluateRisk(null, intent, new List<TargetContext>());
        Assert.Equal(RiskLevel.Critical, risk);
        Assert.True(SafetyChecker.RequiresConfirmation(risk));
    }

    // ================= 微信 Skill：幂等与风险 =================

    [Fact]
    public void 微信发送_幂等守卫_同内容窗口期拒绝()
    {
        SentMessageGuard.Reset();
        Assert.True(SentMessageGuard.TryAcquire("张三", "明天开会", DateTimeOffset.Now, TimeSpan.FromSeconds(120), out _));
        Assert.False(SentMessageGuard.TryAcquire("张三", "明天开会", DateTimeOffset.Now.AddSeconds(30), TimeSpan.FromSeconds(120), out var reason));
        Assert.Contains("重复发送", reason);
        // 不同内容放行
        Assert.True(SentMessageGuard.TryAcquire("张三", "改成下午三点", DateTimeOffset.Now.AddSeconds(31), TimeSpan.FromSeconds(120), out _));
        // 窗口过后同内容放行
        Assert.True(SentMessageGuard.TryAcquire("张三", "明天开会", DateTimeOffset.Now.AddSeconds(130), TimeSpan.FromSeconds(120), out _));
        SentMessageGuard.Reset();
    }

    [Fact]
    public void 微信发送_幂等守卫只存哈希不存原文()
    {
        var h = SentMessageGuard.Hash("张三", "明天开会");
        Assert.Equal(32, h.Length);
        Assert.DoesNotContain("明天开会", h);
    }

    [Fact]
    public void 微信发送消息_高风钳制且必须确认()
    {
        var registry = new ToolRegistry(new StubLog());
        var services = Services();
        var tool = new WechatSendMessageTool(services);
        registry.Register(tool);
        var intent = new ParsedIntent { ToolId = "wechat.send_message", Parameters = new() { ["contact"] = "张三", ["text"] = "hi" } };
        var risk = SafetyChecker.EvaluateRisk(registry.Get("wechat.send_message"), intent, new List<TargetContext>());
        Assert.Equal(RiskLevel.High, risk);
        Assert.True(SafetyChecker.RequiresConfirmation(risk));
    }

    // ================= WPS Skill：无 COM 时的诚实失败 =================

    [Fact]
    public void Wps保存_目标已存在时先拒绝再谈COM()
    {
        var dir = Directory.CreateTempSubdirectory("qiang_wps_");
        try
        {
            var target = Path.Combine(dir.FullName, "已存在.docx");
            File.WriteAllText(target, "x");
            var tool = new WpsSaveDocumentTool(Services());
            var result = tool.ExecuteAsync(new ToolRequest
            { Parameters = new() { ["path"] = target } }, null, CancellationToken.None).Result;
            Assert.False(result.Success);
            Assert.Equal("OVERWRITE_REFUSED", result.Data["error_code"]);
            // 显式 overwrite=true 时才继续（无 COM 环境下走到 COM 缺失错误，而不是覆盖拒绝）
            var result2 = tool.ExecuteAsync(new ToolRequest
            { Parameters = new() { ["path"] = target, ["overwrite"] = true } }, null, CancellationToken.None).Result;
            Assert.NotEqual("OVERWRITE_REFUSED", result2.Data.GetValueOrDefault("error_code")?.ToString() ?? "");
        }
        finally { try { dir.Delete(true); } catch { } }
    }

    // ================= OpenCLI 默认关闭 =================

    [Fact]
    public void OpenCLI_默认关闭时只读命令被拒且探测诚实()
    {
        var settings = new AppSettings(); // OpenCliEnabled = false
        var (ok, _, err) = OpenCliClient.ExecuteReadOnly(settings, new StubLog(), "read_page", [], CancellationToken.None);
        Assert.False(ok);
        Assert.Contains("未启用", err);
        var (probeOk, detail, _) = OpenCliClient.Probe(settings, new StubLog());
        Assert.False(probeOk);
        Assert.Contains("未启用", detail);
    }

    [Fact]
    public void OpenCLI_非白名单命令被拒()
    {
        var settings = new AppSettings { OpenCliEnabled = true };
        var (ok, _, err) = OpenCliClient.ExecuteReadOnly(settings, new StubLog(), "publish_video", [], CancellationToken.None);
        Assert.False(ok);
        Assert.Contains("白名单", err);
    }

    // ================= 任务状态机 =================

    [Fact]
    public void 任务状态机_记录流转且可查询()
    {
        var store = new TaskStateStore();
        store.Transition("t1", QiangTaskState.Received, "收到指令");
        store.Transition("t1", QiangTaskState.AppLocated, "微信已定位");
        store.Transition("t1", QiangTaskState.WaitingConfirmation, "等确认");
        store.Transition("t1", QiangTaskState.Executing, "");
        store.Transition("t1", QiangTaskState.Verifying, "");
        store.Transition("t1", QiangTaskState.Completed, "已验证");
        var history = store.HistoryOf("t1");
        Assert.Equal(6, history.Count);
        Assert.Equal(QiangTaskState.Completed, store.Current("t1"));
        Assert.Equal("微信已定位", history[1].Detail);
        Assert.True(TaskStateStore.IsTransient(QiangTaskState.Executing));
        Assert.False(TaskStateStore.IsTransient(QiangTaskState.Failed));
    }

    // ================= UI 查询参数解析 =================

    [Fact]
    public void Ui查询_参数映射()
    {
        var r = new ToolRequest
        {
            Parameters = new()
            {
                ["name_contains"] = "发送",
                ["control_type"] = "Button",
                ["automation_id"] = "sendBtn",
                ["max_results"] = 50,
            },
        };
        var q = UiToolHelpers.ParseQuery(r);
        Assert.Equal("发送", q.NameContains);
        Assert.Equal("Button", q.ControlType);
        Assert.Equal("sendBtn", q.AutomationId);
        Assert.Equal(50, q.MaxResults);
        Assert.True(q.RequireVisible);
        Assert.False(q.RequireEnabled);
    }

    // ================= 应用描述符别名 =================

    [Fact]
    public void 应用描述_进程名匹配兼容exe后缀()
    {
        var wechat = AppCatalog.Find("微信")!;
        Assert.True(wechat.MatchesProcess("WeChat.exe"));
        Assert.True(wechat.MatchesProcess("weixin"));
        Assert.False(wechat.MatchesProcess("qq"));
    }
}
