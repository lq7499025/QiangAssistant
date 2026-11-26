"""LLM Task Router：自然语言 + 目标 → 工具调用 JSON。"""
from __future__ import annotations

import json
import logging
from typing import Any

from llm import chat_completion, extract_json

log = logging.getLogger("qiang.router")

BASE_URL = "https://open.bigmodel.cn/api/paas/v4"
MODEL = "glm-4-flash"

SYSTEM_PROMPT = """你是 Windows 桌面助手「强哥小秘」的任务路由器。
用户给出一句中文指令（可能带一个已选目标），你必须选择一个工具并输出参数。
原则：优先确定性工具，不要用视觉/鼠标去做文件处理能完成的事。
parameters 的键名必须严格使用工具目录中出现的参数名（如 targetSizeMB、file、files、pattern、quality、url、text、selector），禁止自创键名。
只输出一个 JSON 对象，不要解释：
{"tool": "工具Id", "parameters": {...}, "say": "给用户的一句话确认(<=30字)", "confidence": 0-1}
判断规则：
- 用户要做一件目录里某个工具能完成的事 → 选那个工具，say 写一句执行前的确认。
- 用户说的话不是任何工具能做的事（闲聊、问近况、问建议、问情况、商量措辞、讨论思路、想了解你能做什么）→
  选 assistant.chat，parameters 写 {"text": "<用户的原话，一字不差>"}，say 留空 ""。assistant.chat 会由小秘自己用自然语言回答，你不必作答。
不要输出 "tool": null，也不要说「不支持」——没有匹配的工具时一律走 assistant.chat。
可用的工具目录（Id | 名称 | 说明）：
"""


def llm_intent(payload: dict, api_key: str) -> dict:
    text: str = payload.get("text", "")
    target: dict | None = payload.get("target")
    files: list[str] = payload.get("files") or []
    catalog: str = payload.get("tools", "")
    base_url: str = payload.get("base_url", BASE_URL)
    model: str = payload.get("model", MODEL)

    user = f"指令：{text}\n"
    if target:
        user += f"当前目标：{json.dumps(target, ensure_ascii=False)}\n"
    if files:
        user += f"拖入文件：{json.dumps(files, ensure_ascii=False)}\n"

    content = chat_completion(
        base_url, api_key, model,
        messages=[
            {"role": "system", "content": SYSTEM_PROMPT + catalog},
            {"role": "user", "content": user},
        ],
        temperature=0.1,
        max_tokens=400,
    )
    data = extract_json(content)
    if not data.get("tool"):
        return {"error": data.get("say") or "没有匹配的工具"}
    parameters = data.get("parameters") or {}
    # 兜底：模型偶尔会把 assistant.chat 的 text 留空，导致 C# 侧报「没有可回答的内容」。
    # 这里强制补上用户原话，保证对话永远有内容可答。
    if data["tool"] == "assistant.chat" and not str(parameters.get("text") or "").strip():
        parameters["text"] = text
    result: dict[str, Any] = {
        "tool": data["tool"],
        "parameters": parameters,
        "say": data.get("say") or "",
        "confidence": data.get("confidence", 0.8),
    }
    log.info("intent: %s -> %s", text[:40], result["tool"])
    return result
