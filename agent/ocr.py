"""本地 OCR（RapidOCR onnxruntime）。图片在本机识别，不上传。"""
from __future__ import annotations

import logging

log = logging.getLogger("qiang.ocr")

_engine = None


def _get_engine():
    global _engine
    if _engine is None:
        from rapidocr_onnxruntime import RapidOCR

        _engine = RapidOCR()
        log.info("RapidOCR 引擎已加载")
    return _engine


def ocr_bytes(png_bytes: bytes) -> list[dict]:
    """输入 PNG 字节，返回 [{text, score, box}]。box 为四点坐标。"""
    engine = _get_engine()
    result, _ = engine(png_bytes)
    items = []
    for box, text, score in (result or []):
        # box 四点嵌套 [[x1,y1],[x2,y2],[x3,y3],[x4,y4]] → 拍平为 8 元素数组，C# 解析简单可靠
        flat = [float(v) for pt in box for v in pt]
        items.append({"text": text, "score": float(score), "box": flat})
    return items
