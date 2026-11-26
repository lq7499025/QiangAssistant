"""视觉 Agent（单步决策，UI-TARS 风格）。

输入：任务 + 当前屏幕截图（base64）+ 历史动作；
输出：下一个动作 JSON（0-1000 归一化坐标），由 C# 端通过 SendInput/UIA 执行。
用于「打开 X 并搜索/播放 Y」这类需要多步顺序操作的桌面任务。
未配置模型时上层会显示「视觉 Agent 未配置」，绝不假装成功。
"""
from __future__ import annotations

import logging

from llm import extract_json

log = logging.getLogger("qiang.vision")

DEFAULT_BASE_URL = "https://open.bigmodel.cn/api/paas/v4"
DEFAULT_MODEL = "glm-4v-flash"

SYSTEM_PROMPT = """你是 Windows 桌面操作助手「强哥小秘」的视觉决策器。观察屏幕截图，为完成用户任务输出**下一个动作**。
坐标系：point 为 0-1000 归一化坐标（x 相对截图宽度，y 相对截图高度，左上角为原点）。

可输出动作（JSON，只输出一个对象，不要解释）：
{"thought": "一句话理由", "action": "click", "point": [x, y]}
{"action": "double_click", "point": [x, y]}
{"action": "type", "text": "要输入的文字"}
{"action": "hotkey", "key": "组合键如 ctrl+f / enter / win+d"}
{"action": "scroll", "direction": "down 或 up"}
{"action": "wait", "ms": 3000}
{"action": "open_app", "app": "应用名如 netease_cloudmusic / notepad / chrome"}
{"action": "open_url", "url": "https://..."}
{"action": "finish", "text": "完成说明"}
{"action": "fail", "text": "无法完成的原因"}

操作策略：
1. 打开应用类任务：先 open_app 启动，等待加载（wait 3000-5000）再操作界面。
2. 应用内搜索：优先找页面上的搜索框点击后 type；找不到搜索框时试 hotkey ctrl+f。
3. 播放歌曲/视频：搜索结果列表中点击目标条目或其播放按钮；点击后 wait 2000 再判断是否播放成功。
4. 网页任务：地址栏输入网址可 hotkey ctrl+l 后 type。
5. 输入框有占位文字时先 click 获得焦点再 type。
6. 每次只输出一步；已完成的迹象出现（如正在播放、搜索结果正确）就 finish。
7. 弹窗/广告遮挡时点击关闭按钮。不要点击任何付费、发送、发布类按钮。
8. 输入/编辑完成后直接 finish，不要尝试保存文件。
9. 不要重复执行已成功的动作（比如同一文字不要输入两遍）；结合历史判断进度。
10. 想做的动作不在支持列表时，选最接近的动作或 finish/fail 说明。
"""

import json as _json
import re as _re


def parse_uitars_action(content: str) -> dict | None:
    """解析 UI-TARS 动作串：click(start_box='(x1,y1)') / type(content='...') / hotkey(key='...') 等。"""
    content = content.strip().strip("`")
    m = _re.match(r"^(\w+)\((.*)\)\s*$", content, _re.S)
    if not m:
        return None
    action, args_raw = m.group(1).lower(), m.group(2)
    point = [0, 0]
    text = key = app = url = direction = ""
    ms = 2000
    sb = _re.search(r"start_box=['\"]?\(([\d.]+)\s*,\s*([\d.]+)\)", args_raw)
    if sb:
        point = [float(sb.group(1)), float(sb.group(2))]
    def _arg(name: str) -> str:
        am = _re.search(rf"{name}=['\"]([^'\"]*)['\"]", args_raw)
        return am.group(1) if am else ""
    if action == "type":
        text = _arg("content")
    elif action == "hotkey":
        key = _arg("key")
    elif action == "scroll":
        direction = _arg("direction") or "down"
    elif action == "open_app":
        app = _arg("app") or _arg("content")
    elif action == "open_url":
        url = _arg("url") or _arg("content")
    elif action == "wait":
        try:
            ms = int(float(_arg("ms") or _arg("time") or 2000))
        except ValueError:
            ms = 2000
    mapping = {"finished": "finish", "done": "finish", "fail_": "fail", "click_": "click"}
    action = mapping.get(action, action)
    if action not in ACTION_WHITELIST:
        return None
    return {"action": action, "point": point, "text": text, "key": key,
            "direction": direction, "ms": ms, "app": app, "url": url, "thought": "UI-TARS"}


ACTION_WHITELIST = {"click", "double_click", "right_click", "type", "hotkey", "scroll",
                    "wait", "open_app", "open_url", "finish", "fail"}


def vision_step(payload: dict, api_key: str) -> dict:
    from llm import chat_completion

    task = payload.get("task", "")
    image_b64 = payload["image_base64"]
    history = payload.get("history") or []
    # 视觉模型可用独立端点/Key（如字节火山引擎的 UI-TARS：doubao-1.5-ui-tars）
    base_url = payload.get("base_url") or DEFAULT_BASE_URL
    model = payload.get("model") or DEFAULT_MODEL
    api_key = payload.get("api_key") or api_key

    history_text = "\n".join(
        f"{i + 1}. {h.get('action')} {h.get('point') or ''} {h.get('text') or h.get('key') or h.get('app') or h.get('url') or ''}".strip()
        for i, h in enumerate(history[-10:])
    )
    content = chat_completion(
        base_url,
        api_key,
        model,
        messages=[
            {"role": "system", "content": SYSTEM_PROMPT},
            {
                "role": "user",
                "content": [
                    {"type": "image_url", "image_url": {"url": f"data:image/png;base64,{image_b64}"}},
                    {"type": "text", "text": f"任务：{task}\n已执行动作：\n{history_text or '（无）'}\n请给出下一步动作。"},
                ],
            },
        ],
        temperature=0.1,
        max_tokens=300,
        timeout=60.0,
    )
    # 优先 JSON；失败则尝试 UI-TARS 动作串格式（click(start_box='(x,y)')），
    # 兼容字节 UI-TARS / doubao-1.5-ui-tars 等专攻 GUI 定位的模型（在设置里配火山引擎端点即可）。
    try:
        data = extract_json(content)
    except (ValueError, json.JSONDecodeError):
        data = parse_uitars_action(content)
        if data is None:
            return {"error": f"无法解析视觉模型输出: {content[:160]}"}

    action = str(data.get("action", "")).lower()
    if action not in ACTION_WHITELIST:
        # 未知动作不终止任务：转化为短暂等待并提示模型换动作
        return {
            "thought": f"动作 {action} 不受支持，请改用支持的动作",
            "action": "wait", "point": [0, 0], "text": "", "key": "", "direction": "down",
            "ms": 300, "app": "", "url": "",
        }
    point = data.get("point") or [0, 0]
    try:
        px = max(0, min(1000, int(float(point[0]))))
        py = max(0, min(1000, int(float(point[1]))))
    except (ValueError, IndexError, TypeError):
        px = py = 0
    return {
        "thought": data.get("thought", ""),
        "action": action,
        "point": [px, py],
        "text": str(data.get("text", "")),
        "key": str(data.get("key", "")),
        "direction": str(data.get("direction", "down")),
        "ms": data.get("ms", 2000),
        "app": str(data.get("app", "")),
        "url": str(data.get("url", "")),
    }


OCR_STEP_PROMPT = """你是 Windows 桌面操作决策器。下面是当前屏幕上 OCR 识别出的可点击/可见文字元素清单（编号 i：文字，坐标为中心点）。
根据用户任务与已执行历史，输出**下一步动作**（只输出一个 JSON 对象）。

单个动作格式：
{"thought": "一句话", "action": "click", "index": 元素编号}
{"action": "type", "text": "..."}          # 输入前通常需要先 click 目标输入框
{"action": "hotkey", "key": "enter / ctrl+f / ..."}
{"action": "wait", "ms": 3000}
{"action": "open_app", "app": "应用名"}
{"action": "open_url", "url": "..."}
{"action": "finish", "text": "完成说明"}
{"action": "fail", "text": "原因"}

动作批格式（推荐，减少来回观察）：确定能连续执行的 2~4 个小动作一次输出：
{"thought": "一句话", "actions": [{"action": "click", "index": 1}, {"action": "type", "text": "..."}, {"action": "hotkey", "key": "enter"}]}

规则：
1. click 的目标必须来自清单编号（index）；每项带屏幕像素坐标 x/y：顶部搜索框通常 y 最小且靠窗口上部，可据此判断"顶部/左侧/居中"。清单里没有目标时用 hotkey（如 ctrl+f）。
10. 不要连续点击同一个元素；同一坐标点击后画面没变化时换方式（hotkey 或观察其他元素）。
2. 搜索流程：click 搜索框 → type 关键词 → hotkey enter（这三个可以放进一个动作批）。
3. 播放歌曲：搜索结果里找到目标条目编号，click 两次（列表双击播放）或 click 播放按钮。
4. finish 前自问：屏幕清单里是否有证据表明任务完成？没有就继续操作。finish 只能单独输出，不放进动作批。
5. 通用动作：等待加载 wait；打开应用 open_app。
6. 动作批里只放「结果确定」的连续动作；点击结果未知（如搜索结果列表）时不放批里，单独输出让它先执行再观察。
"""


def ocr_step(payload: dict, api_key: str) -> dict:
    """OCR 元素清单 + 文本模型决策：比视觉模型快数倍且坐标来自 OCR 框，精确。"""
    from llm import chat_completion

    task = payload.get("task", "")
    items = payload.get("ocr_items") or []
    history = payload.get("history") or []
    base_url = payload.get("base_url") or DEFAULT_BASE_URL
    model = payload.get("model") or "glm-4-flash"  # 文本模型：快、便宜、不幻觉坐标
    api_key = payload.get("api_key") or api_key

    if not items:
        return {"fallback": True, "reason": "OCR 未识别到任何文字"}
    # items 每项需含 i/text/cx/cy：cx,cy 为屏幕像素坐标，供模型判断元素位置（顶部/左侧/居中）

    lines = "\n".join(f"{it['i']}: {it['text']}  (x={it['cx']}, y={it['cy']})" for it in items[:60])
    history_text = "\n".join(
        f"{i + 1}. {h.get('action')} {h.get('index') if h.get('index') is not None else h.get('point') or ''} {h.get('text') or h.get('key') or h.get('app') or ''}".strip()
        for i, h in enumerate(history[-10:])
    )
    content = chat_completion(
        base_url, api_key, model,
        messages=[
            {"role": "system", "content": OCR_STEP_PROMPT},
            {"role": "user", "content": f"任务：{task}\n\n屏幕元素清单：\n{lines}\n\n已执行动作：\n{history_text or '（无）'}\n\n给出下一步动作。"},
        ],
        temperature=0.1,
        max_tokens=200,
        timeout=30.0,
    )
    data = extract_json(content)
    # 动作批格式：{"thought","actions":[...]} —— 展开为多动作列表
    if isinstance(data.get("actions"), list) and data["actions"]:
        batch = []
        for raw in data["actions"]:
            if not isinstance(raw, dict):
                continue
            act = str(raw.get("action", "")).lower()
            if act not in ACTION_WHITELIST:
                continue
            batch.append({
                "action": act,
                "index": raw.get("index", -1),
                "text": str(raw.get("text", "")),
                "key": str(raw.get("key", "")),
                "direction": str(raw.get("direction", "down")),
                "ms": raw.get("ms", 2000),
                "app": str(raw.get("app", "")),
                "url": str(raw.get("url", "")),
            })
        if batch:
            return {"thought": str(data.get("thought", "")), "actions": batch, "mode": "ocr"}

    action = str(data.get("action", "")).lower()
    if action not in ACTION_WHITELIST | {"ocr_more"}:
        return {"fallback": True, "reason": f"未知动作 {action}"}
    return {
        "thought": data.get("thought", ""),
        "action": action,
        "index": data.get("index", -1),
        "text": str(data.get("text", "")),
        "key": str(data.get("key", "")),
        "direction": str(data.get("direction", "down")),
        "ms": data.get("ms", 2000),
        "app": str(data.get("app", "")),
        "url": str(data.get("url", "")),
        "mode": "ocr",
    }


PLAN_PROMPT = """你是 Windows 桌面操作规划器。根据任务与当前屏幕 OCR 元素清单，一次性输出**完整动作计划**，本地将按顺序确定性执行（不会每步都重新看屏幕）。

只输出一个 JSON 对象：
{"thought": "一句话", "steps": [ ... ]}

steps 里可用的动作：
{"action": "open_app", "app": "应用名"}
{"action": "open_url", "url": "https://..."}
{"action": "hotkey", "key": "ctrl+f / enter / ctrl+l / ctrl+a / ctrl+v ..."}
{"action": "type", "text": "要输入的文字"}
{"action": "click_text", "text": "清单里已有的按钮/入口文字"}   # 本地按 OCR 文字定位点击，无需坐标
{"action": "wait", "ms": 3000}
{"action": "observe", "purpose": "为什么必须停下来看屏幕"}       # 例如：搜索结果出现后才能选择要点哪个条目
{"action": "finish", "text": "完成说明"}

规则：
1. 一次给出完整计划（最多 8 步）。能确定的动作全部排进去，不要逐步试探。
2. 「执行后必须看到屏幕结果才能决定下一步」的节点放 observe 占位（如：点击搜索结果中的具体条目、等待弹窗出现）。
3. click_text 的 text 必须逐字来自元素清单；清单里没有的入口改用快捷键（如 ctrl+f / ctrl+l）。
4. 输入前先确保焦点：搜索框位置未知时用应用通用快捷键（浏览器地址栏 ctrl+l，应用内搜索 ctrl+f，全选 ctrl+a）。
5. 禁止安排任何付费、发送、发布、删除、卸载类动作。
6. 任务如果只是打开应用并输入文字/搜索，通常不需要 observe，直接排到底并在最后 finish。
"""


def plan_step(payload: dict, api_key: str) -> dict:
    """一次规划整段动作计划：确定性动作本地连跑，observe 占位处才回到观察循环。"""
    from llm import chat_completion

    task = payload.get("task", "")
    items = payload.get("ocr_items") or []
    history = payload.get("history") or []
    base_url = payload.get("base_url") or DEFAULT_BASE_URL
    model = payload.get("model") or "glm-4-flash"
    api_key = payload.get("api_key") or api_key

    lines = "\n".join(f"{it['i']}: {it['text']}  (x={it['cx']}, y={it['cy']})" for it in items[:60]) or "（OCR 未识别到文字）"
    history_text = "\n".join(
        f"{i + 1}. {h.get('action')} {h.get('text') or h.get('key') or h.get('app') or h.get('url') or ''}".strip()
        for i, h in enumerate(history[-10:])
    )
    content = chat_completion(
        base_url, api_key, model,
        messages=[
            {"role": "system", "content": PLAN_PROMPT},
            {"role": "user", "content": f"任务：{task}\n\n屏幕元素清单：\n{lines}\n\n已执行动作：\n{history_text or '（无）'}\n\n输出动作计划。"},
        ],
        temperature=0.1,
        max_tokens=400,
        timeout=30.0,
    )
    data = extract_json(content)
    steps_raw = data.get("steps")
    if not isinstance(steps_raw, list) or not steps_raw:
        return {"fallback": True, "reason": "计划为空"}

    plan_actions = {"open_app", "open_url", "hotkey", "type", "click_text", "wait", "observe", "finish"}
    steps = []
    for raw in steps_raw[:8]:
        if not isinstance(raw, dict):
            continue
        act = str(raw.get("action", "")).lower()
        if act not in plan_actions:
            continue
        steps.append({
            "action": act,
            "text": str(raw.get("text", "")),
            "key": str(raw.get("key", "")),
            "ms": raw.get("ms", 2000),
            "app": str(raw.get("app", "")),
            "url": str(raw.get("url", "")),
            "purpose": str(raw.get("purpose", "")),
        })
    if not steps:
        return {"fallback": True, "reason": "计划里没有可用动作"}
    return {"thought": str(data.get("thought", "")), "steps": steps, "mode": "plan"}
