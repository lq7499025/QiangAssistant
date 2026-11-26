# -*- coding: utf-8 -*-
"""DOM 快车道的十道自测：python agent/test_browser_guard.py（无需 pytest、不联网）。

1) 不可逆动作硬拦——产品红线，AI 只能做到「发布/发送/付款」那一下之前。
   误放 = 替用户把视频发出去了；误伤 = 创作者中心的「定时发布」点不动，功能直接废一半。
2) 计划 JSON 的容错——模型爱在 JSON 里写 `//` 注释和尾逗号，解析炸了整份计划就作废，
   整个网页任务退回转一圈截图识别（就是用户报"过分慢"的那条老路）。
3) 页面身份判定——搜索引擎每次交互都重写 cvid，判成换页就等于每步重新规划（同样慢）。
4) 浏览器死活判定——用户把那扇窗口点掉之后 context 还留着但已断连，认不出来就每个端点都抛异常。
5) 引用号重定位——抖音的作品网格快照完就整块重建，xpath 落空时只认唯一命中，猜错等于乱点。
6) 名字滞后判定——xpath 还解析得动但已经指向别的卡，点到别人身上比点不到更糟。
7) 历史引用号标注——模型会把上一轮的 e29 原样抄进新计划，重新快照后那个号已经换人。
8) 人机验证页识别——抖音连搜几次就把页面换成整页验证码，认不出来规划器会空转到轮数烧光。
9) 站点直连提示——抖音首页搜索框会把人带到另一个页面，结果页有稳定网址，冷启动那一步就得给出去。
"""
import sys
import pathlib

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))

from browser_agent import (_context_alive, _history_text, _is_challenge, _name_stale,  # noqa: E402
                           _node_line, _page_key, _pick_file_input, _relocate_by_name,
                           _site_hint, filter_plan_steps, irreversible_hit)
from llm import extract_json  # noqa: E402

# (元素名, 是否应被拦, 说明)
CASES = [
    # ── 必须拦住：最后那一下 ──
    ("发布", True, "抖音创作者中心的最终发布键"),
    ("立即发布", True, "变体"),
    ("确认发布", True, "变体"),
    ("发布视频", True, "带宾语的发布"),
    ("发送", True, "微信/网页邮箱"),
    ("发送消息", True, "带宾语"),
    ("提交", True, "通用表单"),
    ("提交订单", True, "电商"),
    ("付款", True, "钱"),
    ("立即付款", True, "钱"),
    ("确认支付", True, "钱"),
    ("转账", True, "钱"),
    ("立即购买", True, "下单"),
    ("Publish", True, "英文站"),
    ("Send", True, "英文站"),
    ("Submit order", True, "英文站带宾语"),
    ("Pay now", True, "英文站钱"),
    # ── 绝不能误伤：准备动作 ──
    ("定时发布", False, "用户点名要留的：设定发布时间，不是发布"),
    ("发布设置", False, "进设置面板"),
    ("发布时间", False, "日期选择器标签"),
    ("发布计划", False, "查看计划"),
    ("保存草稿", False, "草稿"),
    ("存草稿", False, "草稿"),
    ("草稿箱", False, "草稿"),
    ("预览", False, "预览"),
    ("预览发布效果", False, "带宾语的预览"),
    ("下一步", False, "分步表单"),
    ("保存并关闭", False, "保存"),
    ("重新填写", False, "重排词里的「发布」不该被前面的动词带出来"),
    ("修改提交信息", False, "编辑类"),
    ("搜索", False, "搜索框不是提交"),
    ("登录", False, "登录不是不可逆"),
    ("上传视频", False, "上传是填充，不是发布"),
    ("添加话题", False, "填话题"),
    ("", False, "空名字放行（没证据就不拦，但调用方拿不到名字时会走实时文本复核）"),
    # ── 组合：允许词吃掉一半，剩下的仍要拦 ──
    ("保存并发布", True, "「保存」被剥掉后还剩「发布」"),
    ("预览后提交", True, "「预览」被剥掉后还剩「提交」"),
    ("取消发送", False, "取消是撤销，不是发送"),
]


REFS = {
    "e1": {"tag": "input", "role": "textbox", "name": "请输入标题", "xpath": "/x", "frame_url": "f"},
    "e2": {"tag": "button", "role": "button", "name": "保存草稿", "xpath": "/x", "frame_url": "f"},
    "e3": {"tag": "button", "role": "button", "name": "定时发布", "xpath": "/x", "frame_url": "f"},
    "e4": {"tag": "button", "role": "button", "name": "发布", "xpath": "/x", "frame_url": "f"},
    "e5": {"tag": "button", "role": "button", "name": "预览发布效果", "xpath": "/x", "frame_url": "f"},
}

# 模型输出的一步 → 期望留在计划里吗
PLAN_CASES = [
    ({"action": "fill_ref", "ref": "e1", "text": "标题", "submit": False}, True, "正常填标题"),
    ({"action": "click_ref", "ref": "e2"}, True, "保存草稿可以点"),
    ({"action": "click_ref", "ref": "e3"}, True, "定时发布是设置，可以点"),
    ({"action": "click_ref", "ref": "e5"}, True, "预览发布效果可以点"),
    ({"action": "click_ref", "ref": "e4"}, False, "模型排了「发布」→ 必须被闸掉"),
    ({"action": "click_ref", "ref": "e99"}, False, "幻觉出来的引用号"),
    ({"action": "delete_account", "ref": "e1"}, False, "词表外的动作"),
    ({"action": "observe", "purpose": "等结果"}, True, "observe 无 ref"),
    ({"action": "finish", "text": "停在发布前，请自己点"}, True, "收尾"),
    ({"action": "fill_ref", "ref": "e1", "text": ""}, False, "空值 fill = 清空输入框，必须挡掉"),
    ({"action": "fill_ref", "ref": "e1", "text": "  "}, False, "只有空格的 fill 同样算空"),
]


def check_plan() -> list[str]:
    errs = []
    for raw, want, why in PLAN_CASES:
        steps, dropped = filter_plan_steps([raw], REFS)
        got = bool(steps)
        if got != want:
            errs.append("计划闸 %r 期望 kept=%s 实际=%s｜%s（dropped=%s）" % (raw, want, got, why, dropped))
        blocked = [d for d in dropped if "e4" in d]
        if raw.get("ref") == "e4" and not blocked:
            errs.append("被闸掉的「发布」应当出现在 dropped 里回报给调用方，实际=%s" % dropped)
    # 一次最多 8 步：多了要能看出来，否则调用方以为计划执行完了
    steps, dropped = filter_plan_steps([{"action": "wait", "ms": 100}] * 11, REFS)
    if len(steps) != 8 or not any("最多执行 8 步" in d for d in dropped):
        errs.append("截断到 8 步这条没生效：steps=%d dropped=%s" % (len(steps), dropped))
    # 一轮最多两下点击：抖音实测模型一次排 8~31 条 click_ref，拿同一份清单点穿结果页
    steps, dropped = filter_plan_steps([{"action": "click_ref", "ref": "e2"}] * 6, REFS)
    if len(steps) != 2 or not any("一轮最多点两下" in d for d in dropped):
        errs.append("两下点击的闸没生效：steps=%d dropped=%s" % (len(steps), dropped))
    # 模型写元素名不写引用号（抖音实测 click_ref「最新视频」）：唯一命中就认领，多命中宁可不点
    named = {"e1": {"name": "最新视频"}, "e2": {"name": "最新视频合集"}, "e3": {"name": "罗永浩"},
             "e4": {"name": "发布"}}
    for label, want_ref, why in (
        ("最新视频", "e1", "全等唯一命中"),
        ("罗永浩", "e3", "全等唯一命中（短名）"),
        ("视频", None, "两个元素都含「视频」= 有歧义，不能替用户猜"),
        ("e77", None, "长得像引用号的幻觉不拿去猜名字"),
        ("发布", None, "按名字认领也必须过不可逆这道闸"),
        ("3", "e3", "模型漏写前缀的 e（抖音实测只排了一步 click_ref 33，整轮空转）"),
        ("99", None, "补不出 e99 也不能退回去按名字猜"),
    ):
        steps, dropped = filter_plan_steps([{"action": "click_ref", "ref": label}], named)
        got = steps[0]["ref"] if steps else None
        if got != want_ref:
            errs.append("名字认领引用号 %r 期望 %r 实际 %s｜%s（dropped=%s）" % (label, want_ref, got, why, dropped))
        # trace 里必须同时留下模型原来写的名字和认领到的引用号，否则事后看不出是哪一步被换了
        if want_ref and not any(label in d and want_ref in d for d in dropped):
            errs.append("认领 trace 应当写明「%s」→ %s，实际=%s" % (label, want_ref, dropped))
    return errs


def check_json() -> list[str]:
    errs = []
    # glm 实测原样输出（行注释写在数组元素后面），这条挂了 = 快车道整轮作废
    commented = """```json
{
  "thought": "在Bing搜索页并搜索",
  "steps": [
    {"action": "fill_ref", "ref": "e13", "text": "https://cn.bing.com", "submit": true},
    {"action": "click_ref", "ref": "e12"} // 点这里第一条结果的标题
  ]
}
```"""
    d = extract_json(commented)
    steps = d.get("steps") or []
    if len(steps) != 2:
        errs.append("带 // 注释的计划应当能解析，实际步数=%d" % len(steps))
    elif steps[1].get("action") != "click_ref":
        errs.append("注释后的那一步被吃掉了：%s" % steps)
    if steps and steps[0].get("text") != "https://cn.bing.com":
        errs.append("字符串里的 :// 被当成注释删掉了：%s" % steps[0])
    for bad, why in (
        ('{"a": 1,}', "尾逗号"),
        ('{"a": "他说\\"发\\"", "b": 2}', "转义引号"),
        ('{"a": "http://x//y"}', "值里连续斜杠"),
    ):
        try:
            extract_json(bad)
        except Exception as exc:  # noqa: BLE001
            errs.append("%s 这种输出解析不了：%s（%s）" % (bad, exc, why))
    # 被 max_tokens 砍断的计划：抖音实测 glm-4-flash 一次列了十几条 click_ref，
    # 500 token 砍在最后一条中间。整份作废 = 前面排好的几步全扔，任务当场中断，
    # 所以已经写完整的那一段必须接上括号救回来。
    truncated = ('```json\n{\n  "thought": "打开抖音搜索结果页，点筛选标签里的最新发布，然后点第一条视频卡片播放视频。",\n'
                 '  "steps": [\n    {"action": "click_ref", "ref": "e31"},\n'
                 '    {"action": "click_ref", "ref": "e32"},\n    {"action": "click_ref", "ref": "e3')
    t = extract_json(truncated)
    tsteps = t.get("steps") or []
    if [s.get("ref") for s in tsteps] != ["e31", "e32"]:
        errs.append("截断的计划只救回了完整的那几步：%s" % tsteps)
    if not t.get("thought"):
        errs.append("截断救回时把 thought 弄丢了：%s" % t)
    try:
        extract_json("抱歉，我做不了")
        errs.append("完全没有 JSON 时必须抛错，不能返回空 dict")
    except ValueError:
        pass
    try:
        extract_json('{"steps": [{"action": "click_ref", "ref": "e3')   # 只有半截字符串，没救
        errs.append("半截字符串没有完整成员可救，应当抛错")
    except ValueError:
        pass
    return errs


def check_page_key() -> list[str]:
    """页面身份判定：query 抖动不算换页，换路径/换域名才算。

    Bing 每点一下结果就重写 cvid，按整串 URL 比会每一步都 PAGE_CHANGED → 重新快照+规划，
    DOM 快车道退化成逐轮截图识别；反过来如果把换关键词也当成同一页，就会在旧结果上乱点。
    """
    same = [
        ("https://cn.bing.com/search?q=小秘&cvid=343D260A", "https://cn.bing.com/search?q=小秘&cvid=183DF5DD"),
        ("https://a.com/s?q=x#top", "https://a.com/s?q=x"),
        ("https://a.com/s", "https://a.com/s/"),
        ("https://a.com/", "https://a.com"),
    ]
    diff = [
        ("https://a.com/s?q=苹果", "https://a.com/video/123"),
        ("https://a.com/search", "https://www.a.com/search"),
        ("https://a.com/next?page=2", "https://a.com/"),
    ]
    errs = []
    for a, b in same:
        if _page_key(a) != _page_key(b):
            errs.append("query/锚点/尾斜杠抖动被判成换页：%r vs %r → %r / %r" % (a, b, _page_key(a), _page_key(b)))
    for a, b in diff:
        if _page_key(a) == _page_key(b):
            errs.append("真换页被判成同一页：%r vs %r" % (a, b))
    return errs


def check_context_alive() -> list[str]:
    """浏览器窗口的死活判定：用户点掉那扇窗口后 context 还在、pages 变空、browser 断连。

    判错的方向很要命：把死的当活的 → 每个浏览器端点抛异常，功能整体瘫掉直到重启。
    """
    class Dead:
        pages = []
        browser = type("B", (), {"is_connected": lambda self: False})()

    class Alive:
        pages = ["x"]
        browser = type("B", (), {"is_connected": lambda self: True})()

    class NoBrowser:      # connect_over_cdp 之类没有 browser 句柄的 context
        pages = ["x"]
        browser = None

    class Explodes:
        @property
        def pages(self):
            raise RuntimeError("closed")

    errs = []
    for ctx, want, why in ((None, False, "空 context"), (Dead(), False, "窗口已被关掉"),
                           (Alive(), True, "正常在用"), (NoBrowser(), True, "拿不到 browser 句柄时别乱重开"),
                           (Explodes(), False, "访问 pages 就抛")):
        got = _context_alive(ctx)
        if got != want:
            errs.append(f"{why}：期望 alive={want} 实际={got}")
    return errs


def check_relocate() -> list[str]:
    """xpath 落空后按名字重新定位：抖音作品网格快照完就整块重建，认不出唯一命中会连烧几轮。

    误判方向要命：猜错元素 = 替用户点了一个没打算点的东西，那一下可能不可逆；
    所以唯一命中才动手，多命中/无命中一律回 REF_EXPIRED 让上层重新快照。
    """
    import asyncio

    class Loc:
        def __init__(self, n: int, label: str):
            self._n, self.first = n, label

        async def count(self):
            return self._n

    class Frame:
        def __init__(self, roles: dict | None = None, texts: dict | None = None):
            self.roles, self.texts = roles or {}, texts or {}

        def get_by_role(self, role, name=""):
            if role not in self.roles:
                raise ValueError(f"unknown role {role}")   # 抖音快照里 role 常是 tag 名
            n = self.roles[role]
            return Loc(n, f"role:{role}:{n}") if n else Loc(0, "")

        def get_by_text(self, name, exact=False):
            n = self.texts.get(name, 0)
            return Loc(n, f"text:{n}") if n else Loc(0, "")

    errs = []
    # (frame 里的角色命中数, 文本命中数, 快照记录, 期望结果, 说明)
    # 期望 None = 不重定位（回 REF_EXPIRED 重新快照），字符串 = 认领到了哪条路
    for roles, texts, rec, want, why in (
        ({"link": 1}, {}, {"name": "罗永浩 的最新视频", "role": "link"}, "role:link:1", "角色+名字唯一命中"),
        ({"button": 3}, {}, {"name": "最新视频", "role": "button"}, None, "三个同名按钮 = 有歧义，宁可不点"),
        ({"video": 0}, {"最新视频": 1}, {"name": "最新视频", "role": "video"}, "text:1", "角色查不到就退到文本，唯一命中就点"),
        ({}, {"最新视频": 2}, {"name": "最新视频", "role": "nope"}, None, "角色不认识且文本多命中 → 不猜"),
        ({}, {}, {"name": "", "role": "link"}, None, "空名不去查"),
        ({}, {}, {"name": None, "role": "link"}, None, "名字缺失不去查"),
        ({"link": 1}, {"a": 1}, {"name": "a", "role": "link"}, None, "单字名不去猜，页面上到处都是"),
    ):
        got = asyncio.run(_relocate_by_name(Frame(roles, texts), rec))
        if got != want:
            errs.append(f"{why}：期望 {want!r} 实际 {got!r}")
    # 快照记的名字 vs 实时文本：网格中间插卡后索引型 xpath 会指向另一个元素
    for name, live, want, why in (
        ("罗永浩的最新视频", "罗永浩的最新视频 12.3万播放", False, "实时文本包含快照名字 = 还是同一个元素"),
        ("老罗的发布会", "罗永浩的最新视频", True, "内容对不上 = xpath 已指向别的元素"),
        ("罗永浩", "别的标题", False, "名字太短判不动，宁可不去猜"),
        ("a  b", "a b", False, "换行/连续空格只是排版差异"),
        ("", "别的标题", False, "没记名字就不判"),
    ):
        got = _name_stale(name, live)
        if got != want:
            errs.append(f"名字滞后判定 {why}：期望 stale={want} 实际={got}")
    return errs


def check_history_refs() -> list[str]:
    """历史里的引用号要标成"已作废"：模型会把上一轮的 e29 原样抄进新计划，
    而重新快照后同一个号已经对上别的元素（抖音实测连烧三轮就栽在这）。
    """
    refs = {"e5": {"name": "罗永浩 的主页"}, "e9": {"name": "搜索"}}
    hist = [{"action": "fill_ref", "ref": "e29", "text": "罗永浩"},
            {"action": "click_ref", "ref": "e5", "url": "https://www.douyin.com/user/MS4wLw"}]
    text = _history_text(hist, refs)
    errs = []
    if "e29（旧清单的号，已作废）" not in text:
        errs.append("旧快照的引用号没标作废：%r" % text)
    if "e5=罗永浩 的主页" not in text:
        errs.append("仍然有效的引用号没带元素名：%r" % text)
    if "已作废" in _history_text([{"action": "observe"}], refs):
        errs.append("没有 ref 的步骤不该出现作废标注")
    return errs


def check_challenge() -> list[str]:
    """整页人机验证要能在快照这一步就认出来：抖音连搜几次就把页面换成「验证码中间页」，
    DOM 里 0 个元素。认不出来，规划器会把它当空白页一轮一轮空转到轮数烧光。
    """
    errs = []
    for title, url, want, why in (
        ("验证码中间页", "https://www.douyin.com/search/%E7%BD%97%E6%B0%B8%E6%B5%A9", True, "抖音的验证中间页"),
        ("百度安全验证", "https://wappass.baidu.com/captcha", True, "百度的安全验证"),
        ("抖音", "https://www.douyin.com/jingxuan/search/x", False, "正常搜索结果页不能误判"),
        ("", "", False, "空标题空地址不算"),
        (None, None, False, "字段缺失不算"),
    ):
        got = _is_challenge(title, url)
        if got != want:
            errs.append(f"{why}：期望 challenge={want} 实际={got}（{title!r} {url!r}）")
    return errs


def check_site_hint() -> list[str]:
    """抖音首页的搜索框一填就跳到 /jingxuan，实测规划器为此来回 open 空转 5 轮。
    结果页有稳定网址——但提示要在「还没进那个站」的时候就给，等进了错页面再说已经晚了。
    """
    errs = []
    for text, want_hit, why in (
        ("打开抖音网页版，搜索罗永浩", True, "任务里点名了抖音，冷启动这一步就该给直连网址"),
        ("https://www.douyin.com/jingxuan", True, "已经在抖音的页面上也要给"),
        ("在 Bing 搜索强哥小秘", False, "别的站不该被塞抖音配方"),
        ("", False, "空输入不能炸"),
    ):
        got = _site_hint(text)
        if bool(got) != want_hit:
            errs.append(f"{why}：期望 hint={want_hit} 实际={bool(got)}（{text!r}）")
        elif got and "douyin.com/search/" not in got:
            errs.append(f"提示里必须给能直接 open 的网址，实际={got!r}")
        elif got and "type=video" not in got:
            # 综合页清单前面全是页脚链接和人物卡，模型照着「第一条卡片」点到的是「关注」按钮（实测）
            errs.append(f"冷启动就要直连视频结果页，实际={got!r}")
    # 元素清单要把 clickable 这个角色露出来，否则模型看见 div 就不敢点（实测它回去填搜索框）
    line = _node_line("e64", {"tag": "div", "role": "clickable", "name": "这么多年来，我第一次受到这么压倒性的支持"})
    if "clickable" not in line or "e64" not in line:
        errs.append(f"元素清单没把 clickable 露给模型：{line!r}")
    # 结果页上实测点错三样（人物卡跳百科、筛选标签、空名字封面），所以要给「带时长才是视频卡」这条判据
    on_results = _site_hint("播放罗永浩的最新视频 https://www.douyin.com/search/%E7%BD%97%E6%B0%B8%E6%B5%A9")
    if "时长" not in on_results or "筛选" not in on_results:
        errs.append(f"结果页提示没教模型认出视频卡片：{on_results!r}")
    # 「先点筛选里的最新发布」这句是删掉不能再回来的：它把模型送去点筛选标签，连着 4 轮空转
    if "最新发布" in on_results or "别点" not in on_results:
        errs.append(f"结果页提示还在教它去点筛选：{on_results!r}")
    return errs


def check_upload_pick() -> list[str]:
    """创作者中心同时挂着「上传视频」和「上传封面」两个 input[type=file]，塞错那个 = 站点报格式不支持，
    比报「找不到控件」更难查。所以挑框只能按 accept 对，认不出就不塞。"""
    import asyncio

    class Input:
        def __init__(self, accept, tag):
            self._accept, self.tag = accept, tag

        async def get_attribute(self, name):
            return self._accept

    class Many:
        def __init__(self, items):
            self.items = items

        async def count(self):
            return len(self.items)

        def nth(self, i):
            return self.items[i]

    class Scope:
        def __init__(self, items):
            self._many = Many(items)

        def locator(self, selector):
            assert selector == "input[type=file]", selector
            return self._many

    def pick(accepts, wanted):
        inputs = [Input(a, i) for i, a in enumerate(accepts)]
        tgt, total = asyncio.run(_pick_file_input(Scope(inputs), wanted))
        return (tgt.tag if tgt is not None else None), total

    errs = []
    cases = [
        # (accept 列表, 要传的文件, 期望选中第几个, 说明)
        (["image/*", "video/*"], "a.mp4", 1, "封面框在前，视频必须落进视频框"),
        (["video/*", "image/*"], "a.mp4", 0, "顺序反过来也一样"),
        ([".jpg", ".mp4,.mov"], "片名.mp4", 1, "accept 写扩展名列表的站点"),
        ([None], "a.mp4", 0, "一个都不声明 accept 时用第一个"),
        ([".png"], "a.mp4", None, "声明了却对不上：宁可不塞"),
        ([], "a.mp4", None, "这一页压根没有上传框"),
        # 只声明 audio/* 的框也当媒体框收下：mp4 本身能装音频，站点常把 accept 写成 audio/video 混排，
        # 真挑错了站点会自己报「格式不支持」，比因为猜不透 accept 而压根不传要好。
        (["audio/*"], "a.mp4", 0, "audio/* 也算媒体框"),
        (["image/*"], "a.mp4", None, "只有封面框时不把视频塞进去"),
    ]
    for accepts, wanted, want, why in cases:
        got, total = pick(accepts, wanted)
        if got != want:
            errs.append(f"{why}：期望 {want} 实际 {got}（{accepts} + {wanted}）")
        if total != len(accepts):
            errs.append(f"{why}：上报的框数不对 {total} vs {len(accepts)}")
    return errs


def main() -> int:
    bad = []
    for name, should_block, why in CASES:
        hit = irreversible_hit(name)
        blocked = hit is not None
        if blocked != should_block:
            bad.append("判定表 %r 期望 blocked=%s 实际=%s（命中 %r）｜%s"
                       % (name, should_block, blocked, hit, why))
    print("判定表 %d/%d 通过" % (len(CASES) - len(bad), len(CASES)))
    plan_errs = check_plan()
    for e in plan_errs:
        print("FAIL", e)
    n_plan = len(PLAN_CASES) + 8
    print("计划闸 %d/%d 通过" % (n_plan - len(plan_errs), n_plan))
    json_errs = check_json()
    for e in json_errs:
        print("FAIL", e)
    print("计划JSON容错 %s" % ("通过" if not json_errs else f"{len(json_errs)} 条失败"))
    key_errs = check_page_key()
    for e in key_errs:
        print("FAIL", e)
    print("页面身份判定 %s" % ("通过" if not key_errs else f"{len(key_errs)} 条失败"))
    alive_errs = check_context_alive()
    for e in alive_errs:
        print("FAIL", e)
    print("浏览器死活判定 %s" % ("通过" if not alive_errs else f"{len(alive_errs)} 条失败"))
    rel_errs = check_relocate()
    for e in rel_errs:
        print("FAIL", e)
    print("引用号重定位 %s" % ("通过" if not rel_errs else f"{len(rel_errs)} 条失败"))
    hist_errs = check_history_refs()
    for e in hist_errs:
        print("FAIL", e)
    print("历史引用号标注 %s" % ("通过" if not hist_errs else f"{len(hist_errs)} 条失败"))
    chal_errs = check_challenge()
    for e in chal_errs:
        print("FAIL", e)
    print("人机验证页识别 %s" % ("通过" if not chal_errs else f"{len(chal_errs)} 条失败"))
    hint_errs = check_site_hint()
    for e in hint_errs:
        print("FAIL", e)
    print("站点直连提示 %s" % ("通过" if not hint_errs else f"{len(hint_errs)} 条失败"))
    up_errs = check_upload_pick()
    for e in up_errs:
        print("FAIL", e)
    print("上传框挑选 %s" % ("通过" if not up_errs else f"{len(up_errs)} 条失败"))
    return 1 if (bad or plan_errs or json_errs or key_errs or alive_errs
                or rel_errs or hist_errs or chal_errs or hint_errs or up_errs) else 0


if __name__ == "__main__":
    sys.exit(main())
