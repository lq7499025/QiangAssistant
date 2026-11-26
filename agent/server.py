"""强哥小秘 Python Agent Service。

只监听 127.0.0.1。能力：
- /llm/intent        LLM 意图路由（OpenAI 兼容 API，Key 来自请求头 X-Api-Key）
- /ocr/region        本地 RapidOCR（截图不离开本机）
- /browser/*         Playwright Chromium（小秘的 AI 浏览器）
- /doc/pdf_to_word   PDF → DOCX（按类型分流：文本直取/扫描 OCR/可选高保真；带缓存与页数校验）
- /doc/html_to_pdf   XHTML → 排好版的 PDF（PyMuPDF 分页排版，内嵌开源中文字体，供电子书转 PDF 用）
- /vision/step       视觉 Agent 单步（UI-TARS 风格，未配置模型时明确报错）
- /tests/*           静态托管项目测试页面
"""
from __future__ import annotations

import argparse
import base64
import io
import json
import logging
import os
import pathlib
import re
from contextlib import asynccontextmanager
import sys
import time
from typing import Any

import httpx
from fastapi import FastAPI, File, Header, HTTPException, Request, UploadFile
from fastapi.responses import JSONResponse
from fastapi.staticfiles import StaticFiles

from llm import chat_completion
from router import llm_intent
from browser_agent import router as browser_router
from ocr import ocr_bytes
from vision import vision_step, ocr_step, plan_step
from docproc import pdf_to_word_ex, html_to_pdf

logging.basicConfig(level=logging.INFO, format="%(asctime)s [%(levelname)s] %(name)s: %(message)s")
# pdf2docx 每页刷 3-4 条 INFO，几百页会淹掉真实日志也有 IO 成本，压到 WARNING
logging.getLogger("pdf2docx").setLevel(logging.WARNING)
log = logging.getLogger("qiang.agent")

# 文档引擎预热标记：首次转换不必再付 fitz/cv2/docx 的 import 冷启动
_DOC_WARM = False

ROOT = pathlib.Path(__file__).resolve().parent.parent
DOWNLOADS_DIR = pathlib.Path.home() / "Downloads" / "QiangAssistant"
DOWNLOADS_DIR.mkdir(parents=True, exist_ok=True)


@asynccontextmanager
async def _lifespan(_app: FastAPI):
    global _DOC_WARM
    # 预热文档引擎：把 fitz/docx/pdf2docx 的 import 从"首次转换"挪到"服务启动"
    try:
        import pymupdf, docx  # noqa: F401
        _DOC_WARM = True
        log.info("文档引擎已预热（PyMuPDF + python-docx）")
    except Exception as exc:  # noqa: BLE001
        log.warning("文档引擎预热失败：%s", exc)
    yield
    # agent 正常退出时干净收尾，把 AI 浏览器的 cookie 刷进 profile（否则用户下次要重新登录）
    try:
        from browser_agent import close_context
        await close_context()
    except Exception:  # noqa: BLE001
        pass


app = FastAPI(title="QiangAssistant Agent", docs_url=None, redoc_url=None, lifespan=_lifespan)


@app.exception_handler(Exception)
async def _unhandled(_request: Request, exc: Exception) -> JSONResponse:
    """漏到框架外的异常一律收敛成 {"error": ...}。

    FastAPI 默认回的是 {"detail": "Internal Server Error"}，而 C# 端只认 error 键，
    拿不到 error 就当这一步没出错——用户看到的是一句答非所问的空结果，或者
    干脆是「内置 AI 组件无响应」。真实事故：浏览器窗口被用户关掉后 /browser/open 抛异常，
    整个功能从此只能重启。
    """
    log.warning("未捕获异常 %s：%s", getattr(_request, "url", None), exc)
    return JSONResponse(status_code=500, content={"error": f"{type(exc).__name__}: {str(exc)[:160]}"})


def api_key(x_api_key: str | None = Header(default=None)) -> str | None:
    """API Key 只从 C# 端的 DPAPI 密文里解出后随请求头传入，本服务不落盘。"""
    return x_api_key or os.environ.get("QIANG_API_KEY")


# ---------------- 基础 ----------------

@app.get("/health")
def health() -> dict:
    caps = {"browser": False, "ocr": False, "llm": True, "doc": False}
    try:
        from browser_agent import browser_ready
        caps["browser"] = browser_ready()
    except Exception:
        pass
    try:
        import rapidocr_onnxruntime  # noqa: F401
        caps["ocr"] = True
    except Exception:
        pass
    try:
        import pypdf, docx  # noqa: F401
        caps["doc"] = True
    except Exception:
        pass
    try:
        import pdf2docx  # noqa: F401
        caps["doc_engine"] = "hybrid"
    except Exception:
        caps["doc_engine"] = "fast"
    caps["doc_warm"] = _DOC_WARM
    return {"status": "ok", "capabilities": caps, "time": time.time()}


@app.post("/llm/intent")
def post_llm_intent(payload: dict, x_api_key: str | None = Header(default=None)) -> dict:
    key = x_api_key or os.environ.get("QIANG_API_KEY")
    if not key:
        return {"error": "未配置 LLM API Key"}
    try:
        return llm_intent(payload, key)
    except Exception as exc:  # noqa: BLE001
        log.exception("llm intent failed")
        return {"error": str(exc)}


@app.post("/ocr/region")
async def post_ocr_region(image: UploadFile = File(...)) -> dict:
    data = await image.read()
    try:
        items = ocr_bytes(data)
        return {"items": items or []}
    except ModuleNotFoundError:
        return {"error": "RapidOCR 未安装：请在 agent 目录执行 pip install rapidocr_onnxruntime"}
    except Exception as exc:  # noqa: BLE001
        log.exception("ocr failed")
        return {"error": str(exc)}


@app.post("/doc/pdf_to_word")
def post_pdf_to_word(payload: dict) -> dict:
    path = payload.get("path", "")
    if not path or not pathlib.Path(path).exists():
        return {"error": f"文件不存在: {path}"}
    out_path = payload.get("out_path") or None
    mode = (payload.get("mode") or "auto")
    if mode not in ("auto", "text", "ocr", "faithful"):
        mode = "auto"
    try:
        return pdf_to_word_ex(path, out_path=out_path, mode=mode)
    except ModuleNotFoundError as exc:
        return {"error": f"缺少依赖（{exc.name}），PDF→Word 无法进行"}
    except Exception as exc:  # noqa: BLE001
        log.exception("pdf_to_word failed")
        return {"error": str(exc)}


@app.post("/doc/html_to_pdf")
def post_html_to_pdf(payload: dict) -> dict:
    """XHTML（小秘那边从 epub 抽出来的正文）→ 排好版的 PDF。整本书几兆字，所以走临时文件不塞 JSON。"""
    html_path = payload.get("html_path", "")
    out_path = payload.get("out_path", "")
    if not html_path or not pathlib.Path(html_path).exists():
        return {"error": f"待排版文件不存在: {html_path}"}
    if not out_path:
        return {"error": "缺少 out_path"}
    try:
        return {"output_path": html_to_pdf(html_path, out_path, payload.get("page_size") or "a5")}
    except ModuleNotFoundError as exc:
        return {"error": f"缺少排版组件（{exc.name}），转 PDF 无法进行"}
    except Exception as exc:  # noqa: BLE001
        log.exception("html_to_pdf failed")
        return {"error": str(exc)}


@app.post("/vision/ocr_step")
def post_vision_ocr_step(payload: dict, x_api_key: str | None = Header(default=None)) -> dict:
    """OCR 元素清单 + 文本 LLM 决策（快速路径）。allow_upload=False 时也可用（不传图，纯文本）。"""
    key = x_api_key or os.environ.get("QIANG_API_KEY")
    if not key:
        return {"error": "视觉 Agent 未配置：请先在设置里填写 API Key 并保存密钥"}
    try:
        return ocr_step(payload, key)
    except Exception as exc:  # noqa: BLE001
        log.exception("ocr step failed")
        return {"fallback": True, "reason": str(exc)}


@app.post("/vision/plan")
def post_vision_plan(payload: dict, x_api_key: str | None = Header(default=None)) -> dict:
    """一次规划整段动作计划：确定性动作由 C# 端本地连跑，observe 占位处回到观察循环。"""
    key = x_api_key or os.environ.get("QIANG_API_KEY")
    if not key:
        return {"error": "视觉 Agent 未配置：请先在设置里填写 API Key 并保存密钥"}
    try:
        return plan_step(payload, key)
    except Exception as exc:  # noqa: BLE001
        log.exception("vision plan failed")
        return {"fallback": True, "reason": str(exc)}


@app.post("/llm/chat")
def post_llm_chat(payload: dict, x_api_key: str | None = Header(default=None)) -> dict:
    """通用文本对话（剪贴板 AI 等使用）。{messages:[{role,content}], system?, model?} → {reply}"""
    key = x_api_key or os.environ.get("QIANG_API_KEY")
    if not key:
        return {"error": "未配置 LLM API Key"}
    try:
        from llm import chat_completion

        base_url = payload.get("base_url") or "https://open.bigmodel.cn/api/paas/v4"
        model = payload.get("model") or "glm-4-flash"
        messages = []
        if payload.get("system"):
            messages.append({"role": "system", "content": payload["system"]})
        messages.extend(payload.get("messages") or [])
        reply = chat_completion(base_url, key, model, messages=messages,
                                temperature=payload.get("temperature", 0.4),
                                max_tokens=payload.get("max_tokens", 1500),
                                timeout=60.0)
        return {"reply": reply}
    except Exception as exc:  # noqa: BLE001
        log.exception("llm chat failed")
        return {"error": str(exc)}


@app.post("/vision/ask")
def post_vision_ask(payload: dict, x_api_key: str | None = Header(default=None)) -> dict:
    """屏幕问答：截图 + 问题 → 视觉模型回答（screen.ask 工具使用）。"""
    key = x_api_key or os.environ.get("QIANG_API_KEY")
    if not key:
        return {"error": "未配置 LLM API Key"}
    if not payload.get("image_base64"):
        return {"error": "缺少截图数据"}
    try:
        from llm import chat_completion

        base_url = payload.get("base_url") or "https://open.bigmodel.cn/api/paas/v4"
        model = payload.get("model") or "glm-4v-flash"
        question = str(payload.get("question") or "描述这个屏幕上有什么。")
        reply = chat_completion(
            base_url, key, model,
            messages=[
                {"role": "system", "content":
                    "你是 Windows 桌面助手「强哥小秘」的眼睛。用户会给你一张屏幕截图和一个问题，"
                    "请用简洁的中文回答（≤200字）。看到报错就解释原因和解决办法；看到界面就说明下一步该点哪里。"
                    "不确定的内容不要编造。"},
                {"role": "user", "content": [
                    {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{payload['image_base64']}"}},
                    {"type": "text", "text": question},
                ]},
            ],
            temperature=0.3, max_tokens=500, timeout=90.0)
        return {"reply": reply}
    except Exception as exc:  # noqa: BLE001
        log.exception("vision ask failed")
        return {"error": str(exc)}


_pinyin_table_cache = None


@app.post("/pinyin/table")
def post_pinyin_table() -> dict:
    """全量汉字拼音表（BMP CJK 0x4E00-0x9FFF，多音字列全读音）。
    C# 端启动时拉一次缓存，用于联系人模糊音匹配。
    pypinyin 为可选依赖：未安装时明确报错，C# 端自动退化为编辑距离匹配。"""
    global _pinyin_table_cache
    if _pinyin_table_cache is None:
        try:
            from pypinyin import pinyin, Style
        except ModuleNotFoundError:
            return {"error": "pypinyin 未安装：请在 agent 目录执行 pip install pypinyin"}
        table: dict[str, list[str]] = {}
        for cp in range(0x4E00, 0x9FFF + 1):
            ch = chr(cp)
            try:
                res = pinyin(ch, style=Style.NORMAL, heteronym=True, errors="ignore")
            except Exception:
                continue
            if res and res[0]:
                table[ch] = [r.lower() for r in res[0]]
        _pinyin_table_cache = table
        log.info("拼音表就绪：%d 字", len(table))
    return {"table": _pinyin_table_cache, "count": len(_pinyin_table_cache)}


@app.post("/vision/step")
def post_vision_step(payload: dict, x_api_key: str | None = Header(default=None)) -> dict:
    key = x_api_key or os.environ.get("QIANG_API_KEY")
    if not key:
        return {"error": "视觉 Agent 未配置：请先在设置里填写 API Key 并保存密钥"}
    if not payload.get("image_base64"):
        return {"error": "缺少截图数据"}
    try:
        return vision_step(payload, key)
    except Exception as exc:  # noqa: BLE001
        log.exception("vision step failed")
        return {"error": str(exc)}


def _dep_api_key_unused() -> None:  # 保留占位避免 FastAPI 把同名函数当依赖
    return None


# ---------------- 浏览器 ----------------

app.include_router(browser_router)


# ---------------- 静态测试页 ----------------

TESTS_DIR = ROOT / "tests"
if TESTS_DIR.exists():
    app.mount("/tests", StaticFiles(directory=str(TESTS_DIR)), name="tests")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=int(os.environ.get("QIANG_AGENT_PORT", "17777")))
    args = parser.parse_args()
    import uvicorn

    log.info("Agent 服务启动: http://127.0.0.1:%s", args.port)
    uvicorn.run(app, host="127.0.0.1", port=args.port, log_level="warning")


if __name__ == "__main__":
    main()
