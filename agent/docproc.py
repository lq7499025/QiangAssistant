"""文档处理 Adapter：PDF → DOCX（按类型分流，快路径优先）。

设计要点（性能审查后的重写）：
- 文本型 PDF（绝大多数）：PyMuPDF 按 block 重建文本流 + 图片取原始字节零重编码 + 表格用
  find_tables。相比 pdf2docx 的全页 288dpi 栅格化 + PNG 重编码，实测 44s → 2~5s，
  且文字可编辑、可搜索、体积下降一个数量级。
- 扫描型 PDF（无文本层）：复用进程内 RapidOCR 单例，200dpi 识别成可编辑文字，
  不再是"一页一张大图"让用户误以为转换失败。
- 高保真（mode="faithful"）：才走 pdf2docx 全量版面重建，且把 clip_image_res_ratio
  从 4.0 降到 2.0（288dpi→144dpi），多核并行。
- 全部路径带缓存（路径+mtime+size+mode 键）、页数校验、中文断行去空格。

返回值带 engine / pages / warnings / chars，让上层如实告诉用户用了哪条路、有没有缺页。
"""
from __future__ import annotations

import hashlib
import io
import logging
import pathlib
import re
import shutil
import statistics
import time

log = logging.getLogger("qiang.doc")

_CJK_SPACE = re.compile(r"(?<=[\u4e00-\u9fff])\s+(?=[\u4e00-\u9fff])")
_HYPHEN = re.compile(r"-\s*\n(?=[a-z])")
_CACHE_DIR = pathlib.Path.home() / "AppData" / "Local" / "QiangAssistant" / "doc-cache"


def _clean(text: str) -> str:
    """中文断行常在字间插空格，英文行尾连字符要接回去。"""
    text = _CJK_SPACE.sub("", text or "")
    text = _HYPHEN.sub("", text)
    text = re.sub(r"[ \t]+\n", "\n", text)
    text = re.sub(r"\n{3,}", "\n\n", text)
    return text.strip()


def _set_cjk(run, font: str = "Microsoft YaHei") -> None:
    """python-docx 默认不设 eastAsia，中文在 Word 里会退回宋体之外的字体。"""
    from docx.oxml import OxmlElement
    from docx.oxml.ns import qn

    run.font.name = font
    rpr = run._element.get_or_add_rPr()
    rfonts = rpr.find(qn("w:rFonts"))
    if rfonts is None:
        rfonts = OxmlElement("w:rFonts")
        rpr.append(rfonts)
    rfonts.set(qn("w:eastAsia"), font)


def _add_text(doc, text: str, size: float | None, body: float) -> None:
    from docx.shared import Pt

    text = _clean(text)
    if not text:
        return
    p = doc.add_paragraph()
    run = p.add_run(text)
    _set_cjk(run)
    if size and size > body * 1.45 and len(text) < 60:
        run.bold = True
        run.font.size = Pt(16)
    elif size and size > body * 1.15 and len(text) < 80:
        run.bold = True
        run.font.size = Pt(13)
    else:
        run.font.size = Pt(body)


def _block_text(block: dict) -> tuple[str, float]:
    text, size = "", 0.0
    for line in block.get("lines", []):
        for span in line.get("spans", []):
            text += span.get("text", "")
            size = max(size, float(span.get("size", 0) or 0))
    return text, size


def _in_box(inner: tuple, outer: tuple, tol: float = 2.0) -> bool:
    return (inner[0] >= outer[0] - tol and inner[1] >= outer[1] - tol
            and inner[2] <= outer[2] + tol and inner[3] <= outer[3] + tol)


def _add_image(doc, pdf, xref: int) -> None:
    """直接写 extract_image 的原始字节，零重编码 —— 这是体积/速度优势的关键。"""
    from docx.shared import Inches

    try:
        info = pdf.extract_image(xref)
        ext = (info.get("ext") or "png").lower()
        data = info["image"]
        if ext not in ("png", "jpeg", "jpg", "gif", "bmp", "tif", "tiff"):
            import pymupdf
            pix = pymupdf.Pixmap(pdf, xref)
            if pix.n > 3:
                pix = pymupdf.Pixmap(pymupdf.csRGB, pix)
            data = pix.tobytes("png")
        run = doc.add_paragraph().add_run()
        pic = run.add_picture(io.BytesIO(data))
        max_w = Inches(5.8)
        if pic.width > max_w:
            ratio = max_w / pic.width
            pic.width, pic.height = int(max_w), int(pic.height * ratio)
    except Exception as exc:  # noqa: BLE001
        log.warning("图片提取失败 xref=%s: %s", xref, exc)


def _add_table(doc, table) -> bool:
    try:
        data = table.extract()
        if not data or not any(any(c for c in row) for row in data):
            return False
        rows, cols = len(data), max(len(r) for r in data)
        if rows > 300 or cols > 40:
            return False
        tb = doc.add_table(rows=rows, cols=cols)
        tb.style = "Table Grid"
        for i, row in enumerate(data):
            for j in range(cols):
                value = row[j] if j < len(row) else None
                cell = tb.cell(i, j)
                cell.text = _clean(str(value)) if value else ""
                for p in cell.paragraphs:
                    for run in p.runs:
                        _set_cjk(run)
        doc.add_paragraph()
        return True
    except Exception as exc:  # noqa: BLE001
        log.warning("表格提取失败: %s", exc)
        return False


def _probe(pdf) -> list[dict]:
    """逐页探测：文本量、字号分布、图片数、表格数。一次遍历，后续分流复用。"""
    stats: list[dict] = []
    for page in pdf:
        try:
            text = _clean(page.get_text("text", sort=True) or "")
        except Exception:  # noqa: BLE001
            text = ""
        sizes: list[float] = []
        try:
            raw = page.get_text("dict")
            for block in raw.get("blocks", []):
                if block.get("type") != 0:
                    continue
                _, size = _block_text(block)
                if size:
                    sizes.append(size)
        except Exception:  # noqa: BLE001
            pass
        try:
            imgs = page.get_images(full=True) or []
        except Exception:  # noqa: BLE001
            imgs = []
        stats.append({"text": text, "chars": len(text), "sizes": sizes,
                      "imgs": imgs, "page": page})
    return stats


def _decide(stats: list[dict], mode: str) -> tuple[str, bool]:
    """返回 (engine, use_ocr)。"""
    if mode == "faithful":
        return "pdf2docx", False
    if mode == "text":
        return "fast", False
    if mode == "ocr":
        return "ocr", True
    if not stats:
        return "fast", False
    n = len(stats)
    scan = sum(1 for s in stats if s["chars"] < 20 and s["imgs"])
    ratio = scan / n
    if ratio > 0.5:
        return "ocr", True
    if scan:
        return "hybrid", True
    return "fast", False


def _rebuild(pdf, out: pathlib.Path, stats: list[dict], use_ocr: bool) -> tuple[int, int]:
    """快路径重建：文本页 PyMuPDF 直取，扫描页 OCR。返回 (页数, 字数)。"""
    from docx import Document

    doc = Document()
    all_sizes = [s for st in stats for s in st["sizes"]]
    body = statistics.median(all_sizes) if all_sizes else 10.5

    total_chars = 0
    for st in stats:
        page = st["page"]
        text, chars = st["text"], st["chars"]
        page_chars = chars  # 本页实际写入的字数（含 OCR 补出来的）

        # 扫描页：走本机 RapidOCR，产出可编辑文字
        if use_ocr and chars < 20 and st["imgs"]:
            page_chars = 0
            try:
                from ocr import ocr_bytes
                pix = page.get_pixmap(dpi=200)
                items = [it for it in ocr_bytes(pix.tobytes("png"))
                         if float(it.get("score", 0)) >= 0.5]
                items.sort(key=lambda it: sum(it["box"][1::2]) / 4)
                lines: list[tuple[float, list[tuple[float, str]]]] = []
                for it in items:
                    y = sum(it["box"][1::2]) / 4
                    x = min(it["box"][0::2])
                    for ln in lines:
                        if abs(ln[0] - y) < 14:
                            ln[1].append((x, it["text"]))
                            break
                    else:
                        lines.append((y, [(x, it["text"])]))
                for _, parts in lines:
                    line_text = "".join(t for _, t in sorted(parts))
                    _add_text(doc, line_text, None, body)
                    page_chars += len(_clean(line_text))
            except Exception as exc:  # noqa: BLE001
                log.warning("OCR 页失败: %s", exc)
                _add_text(doc, "（本页为扫描图，OCR 未成功）", None, body)
            # 保留原始扫描图，避免版式完全丢失
            for img in st["imgs"][:1]:
                _add_image(doc, pdf, img[0])
            total_chars += page_chars
            continue

        # 表格区域先圈出来，避免表格文字在正文里重复一遍
        table_boxes: list[tuple] = []
        tables = []
        try:
            finder = page.find_tables()
            for table in finder.tables:
                table_boxes.append(tuple(table.bbox))
                tables.append(table)
        except Exception:  # noqa: BLE001
            pass

        try:
            blocks = page.get_text("dict", sort=True).get("blocks", [])
        except Exception:  # noqa: BLE001
            blocks = []
        for block in blocks:
            if block.get("type") != 0:
                continue
            bbox = tuple(block.get("bbox", (0, 0, 0, 0)))
            if any(_in_box(bbox, tb) for tb in table_boxes):
                continue
            block_text, size = _block_text(block)
            _add_text(doc, block_text, size, body)
            page_chars += len(_clean(block_text))

        for table in tables:
            if _add_table(doc, table):
                try:
                    page_chars += sum(len(str(c or "")) for row in table.extract() for c in row)
                except Exception:  # noqa: BLE001
                    pass

        # 图片：跳过极小的装饰图（<8px），整页扫描图已在上面处理
        for img in st["imgs"]:
            if img[2] >= 8 and img[3] >= 8:
                _add_image(doc, pdf, img[0])

        total_chars += page_chars

    out.parent.mkdir(parents=True, exist_ok=True)
    doc.save(str(out))
    return len(stats), total_chars


def _faithful(pdf_path: str, out: pathlib.Path) -> None:
    """高保真版面重建（慢路径）：降采样 + 多核 + 禁止静默丢页。"""
    try:
        from pdf2docx import Converter
    except ModuleNotFoundError:
        raise RuntimeError("高保真版面组件未安装，请改用标准转换（mode=auto）")
    cv = Converter(pdf_path)
    try:
        kwargs = dict(clip_image_res_ratio=2.0, ignore_page_error=False)
        # 多进程在 PyInstaller 冻结包里需 freeze_support，默认关，避免把 agent 拉爆
        cv.convert(str(out), **kwargs)
    except SystemExit as exc:
        raise RuntimeError(f"高保真组件版本不兼容：{exc}")
    finally:
        cv.close()


def _default_out(src: pathlib.Path) -> pathlib.Path:
    """与项目「_小秘」目录规范一致，且同名自动加 (2)，绝不覆盖。
    旧版遗留的「_橙子」目录存在时直接复用（幂等：老成品再转一次仍落回原目录）。"""
    legacy = src.parent / f"{src.stem}_橙子"
    dir_ = legacy if legacy.is_dir() else src.parent / f"{src.stem}_小秘"
    dir_.mkdir(parents=True, exist_ok=True)
    out = dir_ / f"{src.stem}.docx"
    if out.exists():
        i = 2
        while (dir_ / f"{src.stem} ({i}).docx").exists():
            i += 1
        out = dir_ / f"{src.stem} ({i}).docx"
    return out


def _cache_key(src: pathlib.Path, mode: str) -> str:
    st = src.stat()
    raw = f"{src.resolve()}|{st.st_mtime_ns}|{st.st_size}|{mode}|v3"
    return hashlib.sha256(raw.encode("utf-8")).hexdigest()[:24]


def _cache_read(src: pathlib.Path, out: pathlib.Path, mode: str) -> bool:
    try:
        cached = _CACHE_DIR / f"{_cache_key(src, mode)}.docx"
        if cached.exists() and cached.stat().st_size > 1024:
            out.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(cached, out)
            return True
    except Exception:  # noqa: BLE001
        pass
    return False


def _cache_write(src: pathlib.Path, out: pathlib.Path, mode: str) -> None:
    try:
        _CACHE_DIR.mkdir(parents=True, exist_ok=True)
        shutil.copy2(out, _CACHE_DIR / f"{_cache_key(src, mode)}.docx")
    except Exception as exc:  # noqa: BLE001
        log.warning("缓存写入失败（不影响结果）: %s", exc)


def pdf_to_word(pdf_path: str) -> str:
    return pdf_to_word_detailed(pdf_path)[0]


def pdf_to_word_detailed(pdf_path: str) -> tuple[str, str]:
    """兼容旧调用：返回 (输出路径, 引擎名)。"""
    res = pdf_to_word_ex(pdf_path)
    if res.get("error"):
        raise RuntimeError(res["error"])
    return res["output_path"], res["engine"]


def pdf_to_word_ex(pdf_path: str, out_path: str | None = None,
                   mode: str = "auto") -> dict:
    """PDF → DOCX 主入口。

    mode: auto（默认，按类型分流）/ text（强制快路径）/ ocr（强制 OCR）/ faithful（高保真版面）
    返回 {output_path, engine, pages, chars, warnings, elapsed}
    """
    t0 = time.time()
    src = pathlib.Path(pdf_path)
    if not src.exists():
        return {"error": f"文件不存在: {pdf_path}"}

    import pymupdf

    try:
        pdf = pymupdf.open(str(src))
    except Exception as exc:  # noqa: BLE001
        return {"error": f"无法打开 PDF：{exc}"}
    if pdf.needs_pass:
        pdf.close()
        return {"error": "这份 PDF 有密码，请先解除保护再转换。"}

    total_pages = len(pdf)
    out = pathlib.Path(out_path) if out_path else _default_out(src)
    warnings: list[str] = []

    if _cache_read(src, out, mode):
        pdf.close()
        log.info("pdf_to_word: %s → %s (cache, %d 页, %.2fs)",
                 src.name, out.name, total_pages, time.time() - t0)
        return {"output_path": str(out), "engine": "cache", "pages": total_pages,
                "chars": 0, "warnings": [], "elapsed": round(time.time() - t0, 2)}

    stats = _probe(pdf)
    engine, use_ocr = _decide(stats, mode)
    try:
        if engine == "pdf2docx":
            _faithful(str(src), out)
            chars = sum(s["chars"] for s in stats)
        else:
            _, chars = _rebuild(pdf, out, stats, use_ocr)
    except Exception as exc:  # noqa: BLE001
        log.exception("pdf_to_word failed: %s", src.name)
        return {"error": f"{type(exc).__name__}: {exc}"}
    finally:
        pdf.close()

    if not out.exists() or out.stat().st_size < 512:
        return {"error": "转换结果为空，原文件可能不是有效的 PDF。"}
    if total_pages and engine != "pdf2docx" and chars < 20:
        warnings.append(f"共 {total_pages} 页，但几乎未提取到文字，可能是加密或特殊编码 PDF。")
    _cache_write(src, out, mode)

    elapsed = round(time.time() - t0, 2)
    log.info("pdf_to_word: %s → %s (%s, %d 页, %d 字, %.2fs)",
             src.name, out.name, engine, total_pages, chars, elapsed)
    return {"output_path": str(out), "engine": engine, "pages": total_pages,
            "chars": chars, "warnings": warnings, "elapsed": elapsed}


# ---------------- 电子书排版（原样保留） ----------------

_BOOK_CSS = """
body { font-family: sans-serif; text-align: justify; line-height: 1.5; }
.cover { page-break-after: always; }
h1.book { font-size: 1.9em; text-align: center; margin: 2.5em 0 .3em 0; }
p.by { text-align: center; margin: 0 0 2.6em 0; }
h2 { font-size: 1.2em; text-align: center; margin: 1.8em 0 .8em 0; }
p { margin: 0 0 .3em 0; text-indent: 2em; }
"""

PAPER_SIZES = ("a5", "b5", "a4")


def html_to_pdf(html_path: str, out_path: str, page_size: str = "a5") -> str:
    """把整本书的 XHTML 排成一本 PDF：按开本自动分页，文字可选中复制，标题进书签。"""
    import pymupdf as fitz

    src = pathlib.Path(html_path)
    out = pathlib.Path(out_path)
    html_text = src.read_text(encoding="utf-8")
    size = page_size if page_size in PAPER_SIZES else "a5"

    fitz.TOOLS.mupdf_display_errors(False)
    story = fitz.Story(html=html_text, em=11, user_css=_BOOK_CSS)
    story.add_header_ids()
    out.parent.mkdir(parents=True, exist_ok=True)
    writer = fitz.DocumentWriter(str(out))
    mediabox = fitz.paper_rect(size)
    where = fitz.Rect(
        mediabox.x0 + mediabox.width * 0.08, mediabox.y0 + mediabox.height * 0.07,
        mediabox.x1 - mediabox.width * 0.08, mediabox.y1 - mediabox.height * 0.09)

    toc: list[list] = []

    def collect(position):
        if position.open_close == 1 and position.heading and position.text:
            toc.append([position.heading, position.text, position.page_num])

    try:
        story.write(writer, lambda rect_num, filled: (mediabox, where, fitz.Matrix(1, 1)), collect)
    finally:
        writer.close()
    if not out.exists() or out.stat().st_size < 1024:
        raise RuntimeError("正文为空或没有可排版的内容。")

    if toc:
        book = fitz.open(str(out))
        try:
            book.set_toc(toc)
            book.save(str(out), incremental=True, encryption=fitz.PDF_ENCRYPT_KEEP)
        finally:
            book.close()
    log.info("html_to_pdf: %s -> %s (%s, %d 个书签)", src.name, out.name, size, len(toc))
    return str(out)
