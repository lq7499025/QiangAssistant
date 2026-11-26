"""OpenAI 兼容 Chat Completions 客户端（默认指向智谱 BigModel）。"""
from __future__ import annotations

import json
import re
import logging
from typing import Any

import httpx

log = logging.getLogger("qiang.llm")


def chat_completion(
    base_url: str,
    api_key: str,
    model: str,
    messages: list[dict],
    temperature: float = 0.2,
    max_tokens: int = 1024,
    timeout: float = 45.0,
) -> str:
    """返回模型输出文本；失败抛异常。不记录 Key。"""
    url = base_url.rstrip("/") + "/chat/completions"
    payload = {
        "model": model,
        "messages": messages,
        "temperature": temperature,
        "max_tokens": max_tokens,
    }
    headers = {"Authorization": f"Bearer {api_key}", "Content-Type": "application/json"}
    with httpx.Client(timeout=timeout) as client:
        resp = client.post(url, json=payload, headers=headers)
    if resp.status_code != 200:
        # 不把 headers/Key 写进日志
        raise RuntimeError(f"LLM HTTP {resp.status_code}: {resp.text[:200]}")
    data = resp.json()
    try:
        return data["choices"][0]["message"]["content"]
    except (KeyError, IndexError) as exc:
        raise RuntimeError(f"LLM 响应格式异常: {json.dumps(data)[:200]}") from exc


def strip_json_noise(s: str) -> str:
    """去掉模型爱加的 `//` 行注释和多余尾逗号，其余原样保留（含 URL 里的 `//`）。

    真实故障：glm 在计划 JSON 里写了行注释 → 整份计划作废 → 浏览器任务白烧一轮截图兜底。
    逐字符扫是为了不误伤字符串里的 `://`，字符串内的 `//` 必须原样留着。
    """
    out: list[str] = []
    in_str = False
    escaped = False
    i = 0
    while i < len(s):
        c = s[i]
        if in_str:
            out.append(c)
            if escaped:
                escaped = False
            elif c == "\\":
                escaped = True
            elif c == '"':
                in_str = False
            i += 1
            continue
        if c == '"':
            in_str = True
            out.append(c)
            i += 1
            continue
        if c == "/" and i + 1 < len(s) and s[i + 1] == "/":
            while i < len(s) and s[i] != "\n":
                i += 1
            continue
        out.append(c)
        i += 1
    cleaned = "".join(out)
    prev = None
    while prev != cleaned:  # 尾逗号可能连着出现好几处
        prev = cleaned
        cleaned = re.sub(r",\s*([}\]])", r"\1", cleaned)
    return cleaned


def _salvage_truncated(text: str, start: int) -> dict[str, Any] | None:
    """模型被 max_tokens 砍断时，把已经写完整的那一段接上括号救回来。

    实测 glm-4-flash 排浏览器计划会一次列十几条 click_ref，500 token 正好砍在最后一条中间：
    整份 JSON 作废等于把前面那几步已经排好的动作一起扔掉，任务当场中断。
    只认「某个成员刚好写完」的位置截断，半截字符串不去猜。
    """
    stack: list[str] = []
    in_str = esc = False
    cut, closers = -1, ""
    for i in range(start, len(text)):
        ch = text[i]
        if in_str:
            if esc:
                esc = False
            elif ch == "\\":
                esc = True
            elif ch == '"':
                in_str = False
            continue
        if ch == '"':
            in_str = True
        elif ch in "[{":
            stack.append(ch)
        elif ch in "]}":
            if not stack:
                return None
            stack.pop()
            if stack:   # 每闭合一个成员就记一个可截断点，取最靠后的那个 = 保住最多的步骤
                cut, closers = i, "".join("]" if c == "[" else "}" for c in reversed(stack))
    if cut < 0:
        return None
    raw = text[start:cut + 1] + closers
    for attempt in (raw, strip_json_noise(raw)):
        try:
            data = json.loads(attempt)
        except json.JSONDecodeError:
            continue
        return data if isinstance(data, dict) else None
    return None


def extract_json(text: str) -> dict[str, Any]:
    """从模型输出里稳健地提取第一个 JSON 对象。"""
    text = text.strip()
    text = re.sub(r"^```(?:json)?\s*|\s*```$", "", text, flags=re.S)
    start = text.find("{")
    if start < 0:
        raise ValueError(f"输出中找不到 JSON: {text[:120]}")
    depth = 0
    for i in range(start, len(text)):
        if text[i] == "{":
            depth += 1
        elif text[i] == "}":
            depth -= 1
            if depth == 0:
                raw = text[start : i + 1]
                try:
                    return json.loads(raw)
                except json.JSONDecodeError:
                    return json.loads(strip_json_noise(raw))
    salvaged = _salvage_truncated(text, start)
    if salvaged is not None:
        return salvaged
    raise ValueError("JSON 未闭合")
