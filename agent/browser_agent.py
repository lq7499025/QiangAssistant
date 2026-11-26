"""小秘的 AI 浏览器：Playwright Chromium（持久化用户目录，可登录网站）。

DOM 优先：element_at_point 用 document.elementFromPoint 定位元素，
返回元素信息 + 屏幕坐标矩形（供 C# 端高亮），并提供唯一的 CSS selector。
不做 DRM 破解，不绕过登录/付费墙。
"""
from __future__ import annotations

import asyncio
import logging
import os
import pathlib
import re
import time
import urllib.parse
from typing import Any

from fastapi import APIRouter, Header
from pydantic import BaseModel

log = logging.getLogger("qiang.browser")

router = APIRouter(prefix="/browser", tags=["browser"])

DOWNLOADS_DIR = pathlib.Path.home() / "Downloads" / "QiangAssistant"
DOWNLOADS_DIR.mkdir(parents=True, exist_ok=True)

# 持久化 profile（LocalAppData/QiangAssistant/chromium-profile）
PROFILE_DIR = pathlib.Path(os.environ.get("LOCALAPPDATA", str(pathlib.Path.home() / "AppData/Local"))) / "QiangAssistant" / "chromium-profile"

_context = None  # Playwright BrowserContext


def playwright_importable() -> bool:
    try:
        import playwright  # noqa: F401
        return True
    except Exception:
        return False


def driver_present() -> bool:
    """Playwright 的 node driver 必须在包里：缺了它 import playwright 照样成功，启动才炸（静默退化）。"""
    try:
        import playwright
        base = pathlib.Path(playwright.__file__).parent / "driver"
        return (base / "node.exe").exists() or (base / "node").exists()
    except Exception:
        return False


def resolve_browser() -> dict:
    """给 launch_persistent_context 的引擎参数。

    优先用系统里已有的 Edge / Chrome（channel），这样安装包不必带 ~180MB Chromium，
    而且内核是用户机器上那个一直在更新的浏览器。两条都没有才回退 Playwright 自带 Chromium。
    """
    override = os.environ.get("QIANG_BROWSER_PATH", "").strip()
    if override and pathlib.Path(override).exists():
        return {"executable_path": override}
    channel = os.environ.get("QIANG_BROWSER_CHANNEL", "").strip()
    if channel:
        return {"channel": channel}
    local = pathlib.Path(os.environ.get("LOCALAPPDATA", "")) / "Programs"
    candidates = [
        ("msedge", "Microsoft/Edge/Application/msedge.exe"),
        ("chrome", "Google/Chrome/Application/chrome.exe"),
    ]
    for name, rel in candidates:
        for root in (local, pathlib.Path(os.environ.get("PROGRAMFILES", "C:/Program Files")),
                     pathlib.Path(os.environ.get("PROGRAMFILES(X86)", "C:/Program Files (x86)"))):
            try:
                if (root / rel).exists():
                    return {"channel": name}
            except OSError:
                continue
    return {}


def browser_ready() -> bool:
    """AI 浏览器到底能不能起来——/health 的 browser 位用它，别只看 import 成不成功。"""
    if not (playwright_importable() and driver_present()):
        return False
    spec = resolve_browser()
    if "channel" in spec:
        return True  # resolve_browser 已经确认过磁盘上有这个浏览器
    if "executable_path" in spec:
        return True
    # 自带 Chromium：只有 ms-playwright 目录真在才算就绪
    browsers = pathlib.Path(os.environ.get("LOCALAPPDATA", "")) / "ms-playwright"
    return any(b.startswith("chromium") for b in os.listdir(browsers)) if browsers.exists() else False


class OpenReq(BaseModel):
    url: str = "about:blank"


class SelectorReq(BaseModel):
    selector: str | None = None
    text: str | None = None
    url: str | None = None
    value: str | None = None
    limit: int = 50


class PointReq(BaseModel):
    x: float
    y: float


_pw = None  # Playwright 实例（关浏览器时要一起停，否则 node driver 残留）


def _context_alive(ctx) -> bool:
    """用户把那扇浏览器窗口点掉之后，context 还在但底层 browser 已断连。

    这时访问 _context.pages 不抛异常、只返回空列表，老代码因此把死的 context
    当成好的发出去，端点直接 500，C# 侧只能报「内置 AI 组件无响应」，
    用户看到的就是「功能又坏了，只能重启」。必须自己认出来并重开。
    """
    try:
        if ctx is None:
            return False
        _ = ctx.pages
        browser = ctx.browser
        return browser is None or browser.is_connected()
    except Exception:  # noqa: BLE001
        return False


async def get_context():
    global _context, _pw
    if _context is not None:
        if _context_alive(_context):
            return _context
        try:
            await _context.close()
        except Exception:
            pass
        _context = None
        log.warning("浏览器已被关闭，重新拉起一个（profile 里的登录态保留）")

    try:
        from playwright.async_api import async_playwright
    except ModuleNotFoundError:
        raise RuntimeError(
            "AI 浏览器组件缺失（Playwright 没进包）；格式转换、图片、文档等其他功能不受影响。"
        ) from None

    _pw = await async_playwright().start()
    pw = _pw
    PROFILE_DIR.mkdir(parents=True, exist_ok=True)
    engine = resolve_browser()
    args = ["--start-maximized", "--disable-blink-features=AutomationControlled"]
    # 系统代理挂了（代理软件开着但节点不通）时，浏览器会跟着全站超时，而直连是好的——
    # 这时用 QIANG_BROWSER_PROXY=direct 让 AI 浏览器绕过系统代理自救。
    proxy = os.environ.get("QIANG_BROWSER_PROXY", "").strip()
    if proxy:
        args.append("--no-proxy-server" if proxy.lower() in ("direct", "none") else f"--proxy-server={proxy}")
    _context = await pw.chromium.launch_persistent_context(
        user_data_dir=str(PROFILE_DIR),
        headless=False,
        no_viewport=True,  # 视口跟随窗口内容区（否则被钉在 1280x720 模拟视口，坐标换算全错）
        args=args,
        accept_downloads=True,
        **engine,
    )
    if not _context.pages:
        await _context.new_page()
    log.info("AI 浏览器已启动（engine=%s proxy=%s profile=%s）",
             engine or "bundled-chromium", proxy or "system", PROFILE_DIR)
    return _context


async def close_context() -> dict:
    """干净收尾：Chromium 只在正常退出时才把 cookie 写进 profile。

    直接杀进程 = 用户下次又要扫码，所以 App 退出前必须走这里。
    """
    global _context, _pw
    closed = False
    if _context is not None:
        try:
            await _context.close()
            closed = True
        except Exception as exc:  # noqa: BLE001
            log.warning("关闭 AI 浏览器失败: %s", exc)
        _context = None
    if _pw is not None:
        try:
            await _pw.stop()
        except Exception:  # noqa: BLE001
            pass
        _pw = None
    return {"closed": closed}



_BLANK_URLS = ("about:blank", "chrome://new-tab-page/")


def _find_active_page(context):
    """取最后一个非空白页（新标签页在加载早期是 about:blank，不能当成目标页）。"""
    pages = [p for p in context.pages if not p.is_closed()]
    if not pages:
        return None
    for p in reversed(pages):
        if p.url not in _BLANK_URLS:
            return p
    return pages[-1]


NAV_TIMEOUT_MS = int(os.environ.get("QIANG_BROWSER_NAV_TIMEOUT_MS", "30000"))

# 走代理时偶发的连接层中断（本机 127.0.0.1:7890 对 douyin.com 约 1/3 概率直接 RST），
# 与代码无关，重试一次即可；重试也只针对「一次请求都没发出去」的错误，不会重复提交。
_FLAKY_NET = ("ERR_CONNECTION_CLOSED", "ERR_CONNECTION_RESET", "ERR_CONNECTION_ABORTED",
              "ERR_TIMED_OUT", "ERR_NETWORK_CHANGED", "ERR_NAME_NOT_RESOLVED")


async def _goto(page, url: str) -> dict:
    """导航只等 commit，不等 domcontentloaded。

    抖音这类站点的首页会先弹「Please wait...」反爬中间页，DOM 解析被自家脚本
    长时间阻塞 → 等 domcontentloaded 必然 30s 超时，但页面其实已经可用。
    所以这里 commit 即返回，并把 load 状态作为信息回报，由调用方决定要不要再等。
    """
    for attempt in (1, 2):
        try:
            await page.goto(url, timeout=NAV_TIMEOUT_MS, wait_until="commit")
            break
        except Exception as exc:  # noqa: BLE001
            if attempt == 2 or not any(k in str(exc) for k in _FLAKY_NET):
                raise
            log.info("导航被连接层中断（%s），重试一次", str(exc).splitlines()[0][:80])

    loaded = True
    try:
        await page.wait_for_load_state("domcontentloaded", timeout=5000)
    except Exception:  # noqa: BLE001
        loaded = False
    # SPA 的结果区是 domcontentloaded 之后用 XHR 渲染的：抖音实测此刻快照只有页脚那排链接，
    # 规划器就照着页脚点了「网络谣言曝光台」。多等一小会儿网络安静下来（等不到就算了，不卡住）。
    try:
        await page.wait_for_load_state("networkidle", timeout=3000)
    except Exception:  # noqa: BLE001
        pass
    return {"url": page.url, "title": await page.title(), "loaded": loaded}


@router.post("/open")
async def open_url(req: OpenReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        page = await context.new_page()
    try:
        info = await _goto(page, req.url)
    except Exception as exc:  # noqa: BLE001
        return {"error": f"打开失败: {exc}"}
    # 打开后把窗口最大化并置前，让用户明确看到浏览器
    try:
        await page.bring_to_front()
        cdp = await context.new_cdp_session(page)
        win = await cdp.send("Browser.getWindowForTarget")
        await cdp.send("Browser.setWindowBounds", {"windowId": win["windowId"], "bounds": {"windowState": "maximized"}})
    except Exception:
        pass
    return info


@router.post("/new_tab")
async def new_tab(req: OpenReq):
    context = await get_context()
    page = await context.new_page()
    if not req.url or req.url == "about:blank":
        return {"url": page.url, "title": "", "loaded": True}
    try:
        return await _goto(page, req.url)
    except Exception as exc:  # noqa: BLE001
        return {"error": f"打开失败: {exc}"}


@router.post("/back")
async def go_back():
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    await page.go_back()
    return {"url": page.url}


@router.post("/forward")
async def go_forward():
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    await page.go_forward()
    return {"url": page.url}


async def _resolve(page, req: SelectorReq):
    """selector 优先，其次可见文本。"""
    if req.selector:
        return page.locator(req.selector).first
    if req.text:
        return page.get_by_text(req.text, exact=False).first
    return None


@router.post("/click")
async def click_element(req: SelectorReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    loc = await _resolve(page, req)
    if loc is None:
        return {"error": "缺少 selector 或 text"}
    # 截图兜底路径同样要过这道闸：它按 selector/text 点，绕开了 click_ref 的核验
    label = req.text or ""
    if not label:
        try:
            label = ((await loc.inner_text(timeout=1500)) or "").strip()
        except Exception:  # noqa: BLE001
            label = ""
    verb = irreversible_hit(label)
    if verb:
        return _blocked_response(label, verb, "点击")
    try:
        await loc.click(timeout=8000)
        await page.wait_for_load_state("domcontentloaded", timeout=8000)
        return {"ok": True, "url": page.url}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"点击失败: {exc}"}


@router.post("/input")
async def input_element(req: SelectorReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    loc = await _resolve(page, req)
    if loc is None:
        return {"error": "缺少 selector 或 text"}
    try:
        await loc.fill(req.value or "", timeout=8000)
        return {"ok": True}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"输入失败: {exc}"}


@router.post("/scroll")
async def scroll_page(req: SelectorReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    amount = req.value or "600"
    try:
        delta = int(str(amount)) if str(amount).lstrip("-").isdigit() else 600
        await page.mouse.wheel(0, delta)
        return {"ok": True}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"滚动失败: {exc}"}


@router.post("/extract_text")
async def extract_text():
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    try:
        text = await page.inner_text("body", timeout=8000)
        return {"text": text[:20000], "url": page.url, "title": await page.title()}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"读取失败: {exc}"}


@router.post("/find_images")
async def find_images(req: SelectorReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    try:
        items = await page.evaluate(
            """(limit) => Array.from(document.images).slice(0, limit).map(img => ({
                src: img.src, currentSrc: img.currentSrc, alt: img.alt,
                width: img.naturalWidth, height: img.naturalHeight,
            }))""",
            max(1, min(req.limit, 200)),
        )
        return {"items": items}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"查找失败: {exc}"}


ELEMENT_INFO_JS = """
() => {
  let el = document.elementFromPoint(window.__qiangX, window.__qiangY);
  if (!el) return null;
  // AREA 热区 → 找到 usemap 关联的 IMG；其他元素 → 向上找最近 IMG 祖先
  if (el.tagName === 'AREA') {
    const map = el.closest('map');
    if (map) {
      const img = Array.from(document.images).find(i => i.useMap === '#' + map.name || i.useMap === '#' + map.id);
      if (img) el = img;
    }
  } else if (el.tagName !== 'IMG' && el.closest && el.closest('img')) {
    el = el.closest('img');
  }
  const r = el.getBoundingClientRect();
  // 唯一 CSS selector（id 优先，否则构造路径）
  const buildSelector = (e) => {
    if (e.id) return '#' + CSS.escape(e.id);
    const parts = [];
    let cur = e;
    while (cur && cur !== document.body && parts.length < 5) {
      let seg = cur.tagName.toLowerCase();
      if (cur.id) { parts.unshift(seg + '#' + CSS.escape(cur.id)); break; }
      const parent = cur.parentElement;
      if (parent) {
        const same = Array.from(parent.children).filter(c => c.tagName === cur.tagName);
        if (same.length > 1) seg += `:nth-of-type(${same.indexOf(cur) + 1})`;
      }
      parts.unshift(seg);
      cur = cur.parentElement;
    }
    return parts.join(' > ') || el.tagName.toLowerCase();
  };
  const info = {
    tag: el.tagName,
    text: (el.innerText || el.value || el.alt || '').trim().slice(0, 80),
    selector: buildSelector(el),
    href: el.closest && el.closest('a') ? el.closest('a').href : null,
    viewportRect: [r.left, r.top, r.width, r.height],
  };
  if (el.tagName === 'IMG') {
    info.imageSrc = el.currentSrc || el.src;
    const m = el.srcset ? el.srcset.split(',').map(s => s.trim().split(' ')[0]) : [];
    if (m.length) info.imageSrcset = m;
  }
  if (el.tagName === 'VIDEO') {
    const src = el.querySelector('source');
    info.videoSrc = el.currentSrc || el.src || (src ? src.src : null);
  }
  if (el.tagName === 'INPUT') info.inputType = el.type;
  return info;
}
"""


@router.post("/viewport_info")
async def viewport_info():
    """返回当前页面 viewport 的 CSS 宽高（供 C# 做物理↔CSS 比例标定）。"""
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"hit": False}
    try:
        geo = await page.evaluate(
            "() => ({iw: window.innerWidth, ih: window.innerHeight})")
        return {"hit": True, "iw": geo["iw"], "ih": geo["ih"]}
    except Exception as exc:  # noqa: BLE001
        return {"hit": False, "error": str(exc)}


@router.post("/element_at_point")
async def element_at_point(req: PointReq):
    """C# 端负责把物理坐标换算成 viewport CSS 坐标（用 Win32 渲染子窗口矩形标定）。
    这里只做 elementFromPoint 并返回 CSS viewportRect + 窗口几何。"""
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"hit": False}
    try:
        await page.bring_to_front()
        geo = await page.evaluate(
            "() => ({sx: window.screenX, sy: window.screenY, ow: window.outerHeight, ih: window.innerHeight, iw: window.innerWidth, dpr: window.devicePixelRatio})")
        info = await page.evaluate(
            f"(() => {{ window.__qiangX = {req.x}; window.__qiangY = {req.y}; return ({ELEMENT_INFO_JS})() }})()")
        if not info:
            return {"hit": False}
        info["url"] = page.url
        info["title"] = await page.title()
        info["hit"] = True
        info["geo"] = geo
        return info
    except Exception as exc:  # noqa: BLE001
        log.debug("element_at_point failed: %s", exc)
        return {"hit": False}


def _filename_from_url(url: str, content_type: str) -> str:
    path = urllib.parse.urlparse(url).path
    name = pathlib.Path(path).name or "download"
    name = re.sub(r"[\\/:*?\"<>|]", "_", name)
    if "." not in name:
        ext = {
            "image/png": ".png", "image/jpeg": ".jpg", "image/webp": ".webp", "image/gif": ".gif",
            "video/mp4": ".mp4", "video/webm": ".webm",
        }.get(content_type.split(";")[0].strip(), ".bin")
        name += ext
    return name


async def _download(page, url: str, timeout_ms: int) -> dict:
    if not url:
        return {"error": "缺少资源地址"}
    try:
        # data: URI（页面内联图片等）直接解码，不走 HTTP
        if url.startswith("data:"):
            header, _, payload = url.partition(",")
            import base64
            import urllib.parse as up
            body = base64.b64decode(payload) if "base64" in header else up.unquote_to_bytes(payload)
            ctype = header[5:].split(";")[0] or "image/png"
            name = "inline" + _ext_for_ct(ctype)
            out = DOWNLOADS_DIR / name
            i = 2
            while out.exists():
                out = DOWNLOADS_DIR / f"{pathlib.Path(name).stem} ({i}){pathlib.Path(name).suffix}"
                i += 1
            out.write_bytes(body)
            log.info("下载完成(inline): %s (%d bytes)", out, len(body))
            return {"path": str(out), "size": len(body)}

        resp = await page.request.get(url, timeout=timeout_ms)
        if resp.status >= 400:
            return {"error": f"下载失败：HTTP {resp.status}（资源可能需要登录或受保护，不绕过网站安全机制）"}
        body = await resp.body()
        name = _filename_from_url(url, resp.headers.get("content-type", ""))
        out = DOWNLOADS_DIR / name
        i = 2
        while out.exists():
            out = DOWNLOADS_DIR / f"{pathlib.Path(name).stem} ({i}){pathlib.Path(name).suffix}"
            i += 1
        out.write_bytes(body)
        log.info("下载完成: %s (%d bytes)", out, len(body))
        return {"path": str(out), "size": len(body)}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"下载失败: {exc}"}


def _ext_for_ct(ctype: str) -> str:
    return {
        "image/png": ".png", "image/jpeg": ".jpg", "image/webp": ".webp", "image/gif": ".gif",
        "image/svg+xml": ".svg", "video/mp4": ".mp4", "video/webm": ".webm",
    }.get(ctype.split(";")[0].strip(), ".bin")


@router.post("/download_image")
async def download_image(req: SelectorReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    url = req.url
    if not url and (req.selector or req.text):
        loc = await _resolve(page, req)
        try:
            url = await loc.evaluate("el => el.currentSrc || el.src")
        except Exception as exc:  # noqa: BLE001
            return {"error": f"读取图片地址失败: {exc}"}
    return await _download(page, url, timeout_ms=60000)


@router.post("/download_resource")
async def download_resource(req: SelectorReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    return await _download(page, req.url, timeout_ms=600000)


@router.post("/screenshot")
async def screenshot(req: SelectorReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    shots = pathlib.Path(os.environ.get("LOCALAPPDATA", str(pathlib.Path.home() / "AppData/Local"))) / "QiangAssistant" / "shots"
    shots.mkdir(parents=True, exist_ok=True)
    out = shots / f"browser_{int(time.time())}.png"
    try:
        # Playwright 截图前会等字体加载完；站点字体挂了（走代理时常见）就会一直等到默认 30s，
        # 这里收到 12s，让兜底路径能快速降级而不是整步卡死。
        await page.screenshot(path=str(out), full_page=False, timeout=12000)
    except Exception as exc:  # noqa: BLE001
        return {"error": f"截图失败: {str(exc).splitlines()[0][:160]}"}
    return {"path": str(out)}


@router.post("/info")
async def info():
    if _context is None:
        return {"running": False}
    pages = [{"url": p.url, "title": await p.title()} for p in _context.pages if not p.is_closed()]
    return {"running": True, "pages": pages}


@router.post("/shutdown")
async def shutdown():
    """App 退出前调用：干净关浏览器，把登录状态刷进 profile。"""
    return await close_context()


# ================= 快照 + 引用号（snapshot/ref） =================
# 参考 microsoft/playwright-mcp 的思路：结构化快照 + 短时效引用号，
# 模型输出「点击 ref」而不是猜坐标。ref 由本服务签发并校验有效期，
# 页面跳转/快照过期一律要求重新 snapshot，不假装能点。

import uuid as _uuid  # noqa: E402

REF_TTL_SECONDS = 90
MAX_REFS_STORED = 20

# {snapshot_id: {"created": float, "expires": float, "page_url": str, "refs": {ref: {...}}}}
_ref_store: dict[str, dict] = {}

SENSITIVE_NAME_RE = re.compile(r"password|passwd|token|cookie|authorization|secret|验证码", re.I)

# ── 不可逆动作硬拦 ─────────────────────────────────────────────
# 用户明确要求：AI 只能做到「发布/发送/付款」那一下**之前**，最后一下由人自己点。
# 这条必须落在工具层，不能靠提示词——模型会忘、会被站点的措辞绕开。
# 判定顺序：先把「定时发布/保存草稿/预览」这类**准备动作**的词从名字里抹掉，
# 再看剩下的是不是还剩一个不可逆动词，避免把创作者中心的「定时发布」误伤掉。
IRREVERSIBLE_ALLOW = (
    "定时发布", "发布设置", "发布时间", "发布计划", "发布预览",
    "草稿箱", "保存草稿", "存草稿", "草稿", "预览",
    "下一步", "上一步", "保存", "暂存", "取消", "关闭", "编辑", "修改", "重新", "更多",
)
# 中文按钮把真正的动作放在最前面，所以「预览发布效果 / 取消发送 / 修改提交信息」里的
# 发布·发送·提交是**宾语**不是动作本身。判据：block 动词前面有这类带头动词、
# 且中间没有连接词（并/后/再），就当准备动作放行。
IRREVERSIBLE_HEAD = ("预览", "取消", "修改", "编辑", "重新", "查看", "关闭", "暂存", "草稿", "定时", "上一步", "下一步")
IRREVERSIBLE_JOIN = ("并", "然后", "再", "后", "且")
IRREVERSIBLE_BLOCK = (
    "发布", "发送", "提交", "付款", "支付", "下单", "转账", "汇款",
    "立即购买", "立即付款", "确认订单", "确认支付", "确认付款",
    "publish", "post now", "send", "submit", "pay now", "pay", "purchase",
    "place order", "transfer", "checkout",
)


def irreversible_hit(name: str) -> str | None:
    """元素名里确实残留着不可逆动词时返回该动词，否则 None。"""
    if not name:
        return None
    s = name.lower().replace(" ", "")
    stripped = s
    for allow in IRREVERSIBLE_ALLOW:
        stripped = stripped.replace(allow.lower(), "")
    for bad in IRREVERSIBLE_BLOCK:
        bl = bad.lower()
        if bl not in stripped:
            continue
        head = s[: s.find(bl)]
        if head and not any(j in head for j in IRREVERSIBLE_JOIN) \
                and any(h in head for h in IRREVERSIBLE_HEAD):
            continue  # 「预览发布效果」这种：发布被前面的准备动词支配
        return bad
    return None


def _blocked_response(name: str, verb: str, action: str) -> dict:
    return {
        "error": "IRREVERSIBLE_ACTION_BLOCKED",
        "message": (
            f"目标「{name[:40]}」是「{verb}」这类不可逆操作，强哥小秘不会代你{action}。"
            "前面的步骤都已就位，请自己核对后点这一下。"
        ),
        "name": name,
        "verb": verb,
    }


SNAPSHOT_JS = """
(maxNodes) => {
  const SENSITIVE = /password|passwd|token|cookie|authorization|secret|验证码/i;
  const out = [];
  const interactive = 'a, button, input, textarea, select, video, summary, ' +
    '[role="button"], [role="link"], [role="tab"], [role="checkbox"], [role="radio"], ' +
    '[role="menuitem"], [role="option"], [role="textbox"], [role="searchbox"], [role="switch"]';
  const CLICKABLE = 'div, li, span, p, h1, h2, h3, td, img, svg, use';
  // 弹层：抖音实测视频弹层开着时，清单里仍然全是背后的搜索卡片，模型连着点 4 轮
  // 全被 "intercepts pointer events" 挡回来。铺满大半个视口的那一层才是此刻能点的东西。
  const overlayRoot = (() => {
    try {
      const hit = document.elementFromPoint(innerWidth / 2, innerHeight / 2);
      for (let el = hit; el && el !== document.body && el !== document.documentElement; el = el.parentElement) {
        const cs = getComputedStyle(el);
        if (cs.position !== 'fixed' && cs.position !== 'absolute') continue;
        if (cs.visibility === 'hidden' || cs.display === 'none') continue;
        const r = el.getBoundingClientRect();
        if (r.width * r.height < innerWidth * innerHeight * 0.5) continue;
        return el;
      }
    } catch (e) { /* 取不到就当没有弹层 */ }
    return null;
  })();
  const roleOf = (el) => {
    const explicit = el.getAttribute && el.getAttribute('role');
    if (explicit) return explicit;
    const tag = el.tagName.toLowerCase();
    return {a: 'link', button: 'button', input: 'textbox', textarea: 'textbox',
            select: 'combobox', video: 'video', summary: 'button'}[tag] || tag;
  };
  // Playwright 点不动的东西不该进清单：它判「可见」用的是 checkVisibility(contentVisibilityAuto)。
  // 长列表里没滚到的卡片常被 content-visibility:auto 整棵跳过——这种节点自己的 rect 有尺寸、
  // computed visibility 也正常，快照收下就等于给 click_ref 埋一个 8 秒超时（抖音搜索结果页实测）。
  const clickableNow = (el) => {
    try {
      return typeof el.checkVisibility === 'function'
        ? el.checkVisibility({ contentVisibilityAuto: true }) : true;
    } catch (e) { return true; }
  };
  const xpathOf = (el) => {
    const parts = [];
    let cur = el;
    while (cur && cur.nodeType === 1 && parts.length < 12) {
      let seg = cur.tagName.toLowerCase();
      if (cur.id) { parts.unshift('//' + seg + '[@id=' + JSON.stringify(cur.id) + ']'); break; }
      const parent = cur.parentElement;
      if (parent) {
        const same = Array.from(parent.children).filter(c => c.tagName === cur.tagName);
        if (same.length > 1) seg += '[' + (same.indexOf(cur) + 1) + ']';
      }
      parts.unshift(seg);
      cur = cur.parentElement;
    }
    // 祖先带 id 时首段已是 "//tag[@id=...]"，不能再补 "/"（会产生非法 "///" 前缀）
    return parts.length && parts[0].startsWith('//') ? parts.join('/') : '/' + parts.join('/');
  };
  // 收两遍：先只收弹层内部的（弹层挡着背后，点背后一定被 "intercepts pointer events" 弹回），
  // 收不出东西再退回整页。抖音实测视频弹层里只有一个没名字的 <video>，
  // 只收弹层等于交出一份空清单，规划器对着黑页排不出步骤，播着的那一段反而报成失败。
  const collect = (scopeRoot) => {
    out.length = 0;
    let els = Array.from(document.querySelectorAll(interactive));
    if (scopeRoot) {
      const scoped = els.filter(el => scopeRoot.contains(el));
      if (scoped.length >= 3) els = scoped;
    }
    els = els.slice(0, maxNodes * 2);
    for (const el of els) {
    if (out.length >= maxNodes) break;
    try {
      if (el.tagName === 'INPUT' && (el.type === 'password' || SENSITIVE.test(el.name || '') || SENSITIVE.test(el.id || ''))) continue;
      if (el.tagName === 'INPUT' && ['hidden','file'].includes(el.type)) continue;
      const r = el.getBoundingClientRect();
      if (r.width < 4 || r.height < 4) continue;
      const st = getComputedStyle(el);
      if (st.visibility === 'hidden' || st.display === 'none') continue;
      if (!clickableNow(el)) continue;
      const disabled = el.disabled === true || el.getAttribute('aria-disabled') === 'true';
      const text = ((el.innerText || el.textContent || '') + '').trim().replace(/\\s+/g, ' ').slice(0, 80);
      const name = (el.getAttribute('aria-label') || el.getAttribute('placeholder')
        || el.getAttribute('alt') || el.getAttribute('title') || text).trim().slice(0, 80);
      // 没有名字的节点不进清单：模型面对一条「」只能瞎猜（实测抖音它连着点了两次空名字链接，
      // 每次点击都「成功」，页面却没动，三轮就这么烧掉）
      if (!name) continue;
      const href = el.closest && el.closest('a') ? el.closest('a').href : null;
      const value = (el.tagName === 'INPUT' && !['password'].includes(el.type) && typeof el.value === 'string')
        ? el.value.slice(0, 40) : null;
      out.push({
        tag: el.tagName.toLowerCase(), role: roleOf(el), name: name,
        text: text, href: href, value: value, enabled: !disabled,
        visible: true, bounds: [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)],
        xpath: xpathOf(el),
      });
    } catch (e) { /* 单个元素失败跳过（部分失败原则） */ }
  }
  // 抖音综合搜索结果里的视频卡片是 <div onclick>，没有 a / role / button：
  // 只按标签收集等于对着一屏结果当空白页，规划器看不见可点的东西就反复回去填搜索框（实测烧掉 5 轮）。
  // 判据用 cursor:pointer —— 站方自己标成可点的才算，纯装饰的 div 不会进来。
  if (out.length < maxNodes) {
    const cand = [];
    for (const el of Array.from(document.querySelectorAll(CLICKABLE)).slice(0, 1500)) {
      try {
        if (el.closest(interactive)) continue;      // 卡片里已经收了链接，不重复收外层
        if (scopeRoot && !scopeRoot.contains(el)) continue;   // 弹层背后的不收成候选
        const st = getComputedStyle(el);
        if (st.cursor !== 'pointer' || st.visibility === 'hidden' || st.display === 'none') continue;
        if (!clickableNow(el)) continue;
        const r = el.getBoundingClientRect();
        if (r.width < 60 || r.height < 24) continue;
        // 名字取**最长的一行**而不是整块 innerText：卡片里第一行是「00:31 2953」这种时长/点赞数，
        // 截断后标题就没了，规划器面对一串数字根本不知道该点哪一张。
        const lines = (((el.innerText || '') + '').split('\\n').map(s => s.trim())
          .filter(s => s.length >= 4));
        const t = (lines.length ? lines.reduce((a, b) => (b.length > a.length ? b : a))
          : ((el.innerText || '') + '').trim()).replace(/\\s+/g, ' ').trim();
        if (t.length < 2 || t.length > 120) continue;
        cand.push([el, t, r]);
      } catch (e) { /* 单个元素失败跳过 */ }
    }
    // 只留最外层的那一个可点容器：卡片整体才是能点的，里面的标题 div 没有 pointer，
    // 收最深层会收到封面上的时长角标（实测抖音第一行卡片全叫「00:31 2953」）
    const keep = cand.filter(([el]) => !cand.some(([o]) => o !== el && o.contains(el)));
    // 同一个入口往往既有一条 <a> 又有一层 div（抖音左侧导航整排都是），
    // 收两遍等于把清单挤满重复项，模型反而看不见真正的结果卡片
    const taken = new Set(out.map(n => n.name));
    for (const [el, t, r] of keep.slice(0, maxNodes * 2)) {
      if (out.length >= maxNodes) break;
      if (taken.has(t)) continue;
      taken.add(t);
      out.push({
        tag: el.tagName.toLowerCase(), role: 'clickable', name: t.slice(0, 80), text: t.slice(0, 80),
        href: null, value: null, enabled: true, visible: true,
        bounds: [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)],
        xpath: xpathOf(el),
      });
    }
  }
  // 看得见的那批排在前面：抖音结果页清单的前 30 条里有 16 条是页脚的备案/协议链接（挂在页面最底下，
  // 屏幕上根本看不见），模型从上往下读，就会把「第一条视频卡片」对到人物卡的「关注」按钮上（实测）。
  // 不丢节点——表单里没滚到的输入框照样要点，只是排在看得见的那批后面。
  const onScreen = (n) => n.bounds[1] + n.bounds[3] > 0 && n.bounds[1] < innerHeight
    && n.bounds[0] + n.bounds[2] > 0 && n.bounds[0] < innerWidth;
  return out.filter(onScreen).concat(out.filter(n => !onScreen(n)));
  };
  let nodes = collect(overlayRoot);
  if (!nodes.length && overlayRoot) nodes = collect(null);
  return nodes;
}
"""


def _prune_ref_store() -> None:
    now = time.time()
    for sid in [k for k, v in _ref_store.items() if v["expires"] < now]:
        _ref_store.pop(sid, None)
    while len(_ref_store) > MAX_REFS_STORED:
        _ref_store.pop(next(iter(_ref_store)), None)


def _page_id(page) -> str:
    # 用 url+title 稳定标识一个标签页（Playwright 无跨进程稳定 page id）
    import hashlib
    return "tab_" + hashlib.md5(f"{page.url}".encode()).hexdigest()[:8]


async def _snapshot_page(page, max_nodes: int) -> tuple[list, dict, bool, list[str]]:
    """对一个 page 的所有 frame 生成快照节点（主 frame 优先）。

    返回的 errors 不能省：抖音这类反爬页会把 execution context 反复销毁，
    evaluate 抛错 → 节点数为 0。若只回 node_count=0，调用方分不清「页面是空的」
    和「快照没做成」，就会拿着空快照往下点。
    """
    nodes = []
    truncated = False
    ref_i = 0
    refs: dict[str, dict] = {}
    errors: list[str] = []
    for frame in page.frames:
        if len(nodes) >= max_nodes:
            truncated = True
            break
        try:
            limit = max_nodes - len(nodes)
            raw = await frame.evaluate(SNAPSHOT_JS, limit)
        except Exception as exc:  # noqa: BLE001
            msg = str(exc).splitlines()[0][:160]
            log.debug("frame 快照失败（跳过）: %s", exc)
            errors.append(f"{frame.url[:60] or '(blank)'}: {msg}")
            continue
        for item in raw:
            if len(nodes) >= max_nodes:
                truncated = True
                break
            ref_i += 1
            ref = f"e{ref_i}"
            item["ref"] = ref
            item["frame_url"] = frame.url
            nodes.append({k: item.get(k) for k in
                          ("ref", "tag", "role", "name", "text", "href", "value",
                           "enabled", "visible", "bounds", "frame_url")})
            refs[ref] = {"xpath": item.get("xpath"), "frame_url": frame.url,
                         "tag": item.get("tag"), "role": item.get("role"),
                         "name": item.get("name"),
                         "bounds": item.get("bounds")}
    return nodes, refs, truncated, errors


class SnapshotReq(BaseModel):
    max_nodes: int = 300
    url: str | None = None  # 指定标签页（可选，默认活动页）


@router.post("/snapshot")
async def snapshot(req: SnapshotReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    try:
        max_nodes = max(50, min(req.max_nodes, 600))
        nodes, refs, truncated, snap_errors = await _snapshot_page(page, max_nodes)
        now = time.time()
        snapshot_id = _uuid.uuid4().hex[:12]
        _prune_ref_store()
        _ref_store[snapshot_id] = {"created": now, "expires": now + REF_TTL_SECONDS,
                                   "page_url": page.url, "refs": refs}
        title = await page.title()
        out = {
            "tab_id": _page_id(page), "url": page.url, "title": title,
            "snapshot_id": snapshot_id, "nodes": nodes, "node_count": len(nodes),
            "truncated": truncated, "created_at": int(now), "expires_at": int(now + REF_TTL_SECONDS),
        }
        if _is_challenge(title, page.url):
            # 抖音实测：连发几次自动搜索后就给一整页图形验证码（标题「验证码中间页」，DOM 里 0 个元素）。
            # 不标出来的话规划器只会看到"读不出元素"，一轮一轮地空转到轮数烧光；
            # 标了 challenge 本地立刻停手，把话讲清楚让用户自己过验证（红线：不替他过验证码）。
            out["challenge"] = True
        if snap_errors:
            out["snapshot_errors"] = snap_errors[:4]
            if not nodes:
                out["retry_after_ms"] = 2000
                out["message"] = "页面脚本把执行上下文打断了（常见于反爬中间页），本次没读到 DOM，等约 2 秒后重新快照。"
        return out
    except Exception as exc:  # noqa: BLE001
        log.exception("snapshot failed")
        return {"error": f"快照失败: {exc}"}


class RefReq(BaseModel):
    snapshot_id: str
    ref: str
    value: str | None = None
    submit: bool = False  # fill_ref 时是否回车提交


def _page_key(url: str) -> str:
    """页面身份 = origin+path，丢掉 query 和 #fragment。

    搜索引擎每点一下都会重写 cvid 这类跟踪参数（实测 Bing 点一条结果就换一个 cvid），
    按整串 URL 比会把「还在同一页」判成跳转，每个动作都触发一次 PAGE_CHANGED → 重新快照 +
    重新规划，DOM 快车道就退化成原来的逐轮截图识别了。
    query 里真的换了页面（翻页、换关键词）由下面的元素存在性校验兜住：元素没了就 REF_EXPIRED。
    C# 侧 BrowserRunFlow.Navigated 用同一判据，两边必须一致。
    """
    return (url or "").split("#", 1)[0].split("?", 1)[0].rstrip("/") or "/"


_CHALLENGE_MARKS = ("验证码", "安全验证", "滑动验证", "验证中心", "人机验证", "accesscheck", "verify")


def _is_challenge(title: str | None, url: str | None) -> bool:
    """这一页是不是站方自己摆出来的人机验证页（不是我们要过的墙，是用户要点的墙）。"""
    text = ((title or "") + " " + (url or "")).lower()
    return any(m in text for m in _CHALLENGE_MARKS)


def _check_ref(snapshot_id: str, ref: str, page_url: str | None = None) -> tuple[dict | None, dict | None]:
    """校验快照存在、未过期、ref 有效、页面未跳转。返回 (错误响应, ref记录)。"""
    snap = _ref_store.get(snapshot_id)
    if snap is None:
        return {"error": "REF_EXPIRED", "message": "快照不存在或已过期，请重新 browser.snapshot。"}, None
    if snap["expires"] < time.time():
        _ref_store.pop(snapshot_id, None)
        return {"error": "REF_EXPIRED", "message": "快照已过期（90 秒有效期），页面可能已变化，请重新 browser.snapshot。"}, None
    rec = snap["refs"].get(ref)
    if rec is None:
        return {"error": "REF_NOT_FOUND", "message": f"快照里没有引用号 {ref}，请重新 browser.snapshot。"}, None
    if page_url is not None and _page_key(page_url) != _page_key(snap["page_url"]):
        return {"error": "PAGE_CHANGED", "message": f"页面已从 {snap['page_url']} 跳转到 {page_url}，必须重新快照。"}, None
    return None, rec


async def _settle_after_click(context, page, before: list):
    """点完之后等一下「这一页到底变了没有」，返回真正该看的页面（和是否另开了标签页）。

    target=_blank 的搜索结果会另开标签页（实测 Bing 第一条就是），而新标签页在点击返回后
    零点几秒才出现。不等就直接回旧页 URL，本地会判成「没跳转」继续用旧引用号，
    到下一个动作才发现换了页——白烧一轮规划。原地跳转成功时这里会立刻返回，不多等。
    `before` 必须在点击那一下**之前**取，否则新标签页已经在了又被当成旧页。
    """
    key = _page_key(page.url)
    pending = None
    for _ in range(6):  # 最多 1.2 秒：新标签页冒出来、或本页 URL 变了就走
        await asyncio.sleep(0.2)
        extra = [p for p in context.pages
                 if not p.is_closed() and not any(p is q for q in before)]
        ready = [p for p in extra if p.url not in _BLANK_URLS]
        if ready:
            new = ready[-1]
            try:
                await new.wait_for_load_state("domcontentloaded", timeout=6000)
            except Exception:  # noqa: BLE001
                pass  # 慢站/SPA 没解析完也认，快照会看到什么就是什么
            return new, True
        if extra:
            pending = extra[-1]      # 标签页已经开出来了，只是还没拿到网址
        if page.is_closed() or _page_key(page.url) != key:
            return _find_active_page(context) or page, False
    if pending is not None:
        # 跨站的新标签页光靠 1.2 秒拿不到网址（实测抖音点人物卡开百科要 2 秒多）。
        # 当成「这一下没动」= 拿着旧清单接着点，整轮规划白烧，还留下一个没人看的标签页。
        try:
            await pending.wait_for_load_state("domcontentloaded", timeout=6000)
        except Exception:  # noqa: BLE001
            pass
        if not pending.is_closed() and pending.url not in _BLANK_URLS:
            return pending, True
    return page, False


async def _relocate_by_name(frame, rec: dict):
    """xpath 落空时按名字在实时页面里重新找一次。

    抖音创作者/主页的作品网格在快照之后会整块重建，DOM 路径全变但元素确实还在，
    于是每一轮规划都卡在「目标元素已不在页面上」。只认**唯一**命中：多个同名元素
    时宁可回 REF_EXPIRED 让上层重新快照，绝不凭位置或顺序猜一个去点——点错那一下
    可能不可逆。
    """
    name = (rec.get("name") or "").strip()
    if len(name) < 2:
        return None
    attempts = []
    role = (rec.get("role") or "").strip()
    if role:
        attempts.append(lambda: frame.get_by_role(role, name=name))
    attempts.append(lambda: frame.get_by_text(name, exact=True))
    for make in attempts:
        try:
            loc = make()
            if await loc.count() == 1:
                return loc.first
        except Exception:  # noqa: BLE001
            continue  # role 不是 playwright 认识的 ARIA 角色（如 video/tag 名）
    return None


def _name_stale(name: str | None, live: str) -> bool:
    """快照里记的名字和实时文本对不对得上（网格插卡后，索引型 xpath 会指向另一个元素）。"""
    a = " ".join((name or "").split())
    b = " ".join((live or "").split())
    if len(a) < 4 or not b:
        return False          # 名字太短没法判，判不动就当没换
    return a not in b and b not in a


@router.post("/click_ref")
async def click_ref(req: RefReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    err, rec = _check_ref(req.snapshot_id, req.ref, page.url)
    if err:
        return err
    verb = irreversible_hit(rec.get("name") or "")
    if verb:
        return _blocked_response(rec.get("name") or "", verb, "点击")
    try:
        frame = _frame_of(page, rec["frame_url"])
        loc = frame.locator(f"xpath={rec['xpath']}").first
        if await loc.count() == 0:
            relocated = await _relocate_by_name(frame, rec)
            if relocated is None:
                return {"error": "REF_EXPIRED", "message": "目标元素已不在页面上（页面内容变化），请重新 browser.snapshot。"}
            loc = relocated
        # ref 里的名字可能因页面重排而滞后，点之前用实时文本再核一次
        try:
            live = ((await loc.inner_text(timeout=1500)) or "").strip()
        except Exception:  # noqa: BLE001
            live = ""
        if _name_stale(rec.get("name"), live):
            # 结构路径还解析得动，但内容已经不是我快照那一个（网格中间插了卡），
            # 照它点就是点到别人身上；认得出唯一同名元素才点，认不出这一步不做。
            moved = await _relocate_by_name(frame, rec)
            if moved is not None:
                loc = moved
                try:
                    live = ((await loc.inner_text(timeout=1500)) or "").strip()
                except Exception:  # noqa: BLE001
                    live = ""
        verb = irreversible_hit(live)
        if verb:
            return _blocked_response(live, verb, "点击")
        before = [p for p in context.pages if not p.is_closed()]
        await loc.click(timeout=8000)
        try:
            await page.wait_for_load_state("domcontentloaded", timeout=8000)
        except Exception:  # noqa: BLE001
            pass  # SPA 不触发 load，不视为失败
        landed, new_tab = await _settle_after_click(context, page, before)
        try:
            title = await landed.title()
        except Exception:  # noqa: BLE001
            title = ""  # 点完就关窗/换页时取不到标题，不影响这一步真的点成功了
        return {"ok": True, "url": landed.url, "title": title, "new_tab": new_tab}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"点击失败: {exc}"}


@router.post("/fill_ref")
async def fill_ref(req: RefReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    err, rec = _check_ref(req.snapshot_id, req.ref, page.url)
    if err:
        return err
    try:
        frame = _frame_of(page, rec["frame_url"])
        loc = frame.locator(f"xpath={rec['xpath']}").first
        if await loc.count() == 0:
            return {"error": "REF_EXPIRED", "message": "目标输入框已不在页面上，请重新 browser.snapshot。"}
        tag = rec.get("tag") or ""
        if not (tag in ("input", "textarea") or rec.get("role") in ("textbox", "searchbox")):
            # 非文本控件走的是「点击聚焦」，那一下和 click_ref 同样危险，得先过闸
            verb = irreversible_hit(rec.get("name") or "")
            if verb:
                return _blocked_response(rec.get("name") or "", verb, "点击")
            await loc.click(timeout=5000)
        else:
            await loc.fill(req.value or "", timeout=8000)
        if req.submit:
            # 回车本身就可能是那一下不可逆动作（评论框/发消息框回车即发出）。
            # 只看目标控件叫什么，不看填的内容——内容里出现「提交」不等于这一下是提交。
            verb = irreversible_hit(rec.get("name") or "")
            if verb:
                return {"error": "IRREVERSIBLE_ACTION_BLOCKED",
                        "message": f"这个输入框回车即触发「{verb}」，强哥小秘不会代你提交。内容已填好，请自己核对后回车。",
                        "filled": True, "ref": req.ref}
            await loc.press("Enter", timeout=5000)
            try:
                await page.wait_for_load_state("domcontentloaded", timeout=8000)
            except Exception:  # noqa: BLE001
                pass
        return {"ok": True, "url": page.url}
    except Exception as exc:  # noqa: BLE001
        return {"error": f"输入失败: {exc}"}


class UploadReq(BaseModel):
    file_path: str
    snapshot_id: str | None = None
    ref: str | None = None      # 上传区那一层（点它本该弹系统文件框）；不给就整页找 input[type=file]


# 创作者中心的「上传视频」是 <div class="upload-container">，真正吃文件的 input[type=file] 藏在里面且被
# 样式藏掉——所以先按引用号定位到容器，再往容器里找 input；找不到才退回整页。
async def _pick_file_input(scope, wanted: str):
    """在 scope（Frame 或 Locator）里挑一个吃 wanted 这个文件的 input[type=file]。"""
    inputs = scope.locator("input[type=file]")
    n = await inputs.count()
    if n == 0:
        return None, 0
    suffix = ("." + wanted.rsplit(".", 1)[-1]).lower() if "." in wanted else ""
    blank = None
    for i in range(n):
        cand = inputs.nth(i)
        accept = ((await cand.get_attribute("accept")) or "").lower().strip()
        if not accept:
            blank = blank or cand
            continue
        # accept 写明了 video/* 或 .mp4 这类，就挑对得上的那个；站点常有「封面 + 视频」两个框，
        # 把视频塞进封面框 = 站点报「格式不支持」，比报「找不到控件」更难查。
        if suffix and suffix in accept:
            return cand, n
        if "video" in accept or "audio" in accept:
            return cand, n
    # 一个都没声明 accept 时（不少站点就这么写）用第一个；声明了却对不上就别硬塞
    return blank, n


@router.post("/upload")
async def upload_file(req: UploadReq):
    """把本地文件塞进页面的 input[type=file]（Playwright 直接赋值，不弹系统文件框、不点上传按钮）。

    这一步不碰「发布/提交」：文件进的是页面的暂存区，站点自己会先转码。
    """
    path = (req.file_path or "").strip().strip('"')
    if not path:
        return {"error": "NO_FILE", "message": "没有给出文件路径。"}
    if not os.path.isfile(path):
        return {"error": "FILE_NOT_FOUND", "message": f"文件不存在或不是文件：{path}"}
    if os.path.getsize(path) == 0:
        return {"error": "FILE_EMPTY", "message": f"文件是空的：{path}"}
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}

    frame = page.main_frame
    scope = frame
    if req.snapshot_id and req.ref:
        err, rec = _check_ref(req.snapshot_id, req.ref, page.url)
        if err:
            return err
        frame = _frame_of(page, rec["frame_url"])
        scope = frame.locator(f"xpath={rec['xpath']}").first
        if await scope.count() == 0:
            return {"error": "REF_EXPIRED", "message": "上传区已不在页面上，请重新 browser.snapshot。"}

    name = os.path.basename(path)
    target, total = await _pick_file_input(scope, name)
    if target is None and scope is not frame:
        target, total = await _pick_file_input(frame, name)
    if target is None:
        return {"error": "NO_FILE_INPUT" if total == 0 else "FILE_TYPE_REJECTED",
                "message": ("这一页没有可上传的控件（页面没加载完，或要先登录）。请人工看一眼再让我重试。"
                            if total == 0 else
                            f"这一页有 {total} 个上传框，但都不收 {name}。请换个格式或人工确认上传入口。")}
    try:
        await target.set_input_files(path, timeout=30000)
    except Exception as exc:  # noqa: BLE001
        return {"error": f"上传失败: {exc}"}
    return {"ok": True, "url": page.url, "file": name, "file_inputs": total}


def _frame_of(page, frame_url: str | None):
    if not frame_url:
        return page.main_frame
    for f in page.frames:
        if f.url == frame_url:
            return f
    return page.main_frame


class VerifyReq(BaseModel):
    text: str | None = None          # 页面正文包含该文本
    url_contains: str | None = None
    selector: str | None = None      # 元素存在
    video_playing: bool = False      # 页面有视频正在播放


@router.post("/verify")
async def verify(req: VerifyReq):
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    checks = []
    ok = True
    if req.url_contains is not None:
        hit = req.url_contains.lower() in page.url.lower()
        checks.append({"check": "url_contains", "ok": hit})
        ok = ok and hit
    if req.text is not None:
        try:
            body = await page.inner_text("body", timeout=8000)
            hit = req.text.lower() in body.lower()
        except Exception as exc:  # noqa: BLE001
            checks.append({"check": "text", "ok": False, "error": str(exc)})
            return {"ok": False, "checks": checks}
        checks.append({"check": "text", "ok": hit})
        ok = ok and hit
    if req.selector is not None:
        try:
            hit = await page.locator(req.selector).first.count() > 0
        except Exception:  # noqa: BLE001
            hit = False
        checks.append({"check": "selector", "ok": hit})
        ok = ok and hit
    if req.video_playing:
        try:
            # 抖音在 DOM 里同时挂着好几条 <video>（当前这条 + 预加载的下一条），
            # querySelector('video') 取到的往往是那条没在播的：实测视频明明在放，
            # 这里回 paused/t=0，整轮被判失败。所以逐条看，有一条在播就算成。
            state = await page.evaluate(
                """() => {
                  const vs = Array.from(document.querySelectorAll('video'));
                  const rows = vs.slice(0, 8).map(v => {
                    const r = v.getBoundingClientRect();
                    return {paused: v.paused, ended: v.ended, t: Math.round((v.currentTime || 0) * 10) / 10,
                            dur: Math.round(v.duration || 0), w: Math.round(r.width), h: Math.round(r.height)};
                  });
                  return {count: vs.length, videos: rows};
                }""")
            rows = (state or {}).get("videos") or []
            # 必须看得见：抖音会偷偷挂一条 0x0 的预加载视频在播，只看"有没有在播"会把
            # 用户面前那张定住的画面报成"已在播放"（实测过一次这种假成功）。
            hit = any(r["w"] > 0 and r["h"] > 0 and not r["ended"]
                      and (not r["paused"] or r["t"] > 0.5) for r in rows)
            checks.append({"check": "video_playing", "ok": hit, "detail": state})
        except Exception as exc:  # noqa: BLE001
            checks.append({"check": "video_playing", "ok": False, "error": str(exc)})
            return {"ok": False, "checks": checks}
        ok = ok and hit
    if not checks:
        return {"error": "没有给出任何验证条件（text / url_contains / selector / video_playing）"}
    return {"ok": ok, "url": page.url, "title": await page.title(), "checks": checks}


# ================= 一次规划多步（DOM 快车道） =================
# 与 vision/plan 同构，但清单来自 DOM 快照而不是屏幕 OCR：
# 一次规划 → 本地按 ref 连跑 → 只在 observe 处回到快照循环。
# 截图/OCR 只在快照拿不到节点时才降级使用。

BROWSER_PLAN_PROMPT = """你是浏览器操作规划器。根据任务与**当前网页元素清单**（DOM 快照，带引用号），
一次性输出完整动作计划。本地会按顺序确定性执行，不会每步都重新问模型。

只输出一个 JSON 对象：
{"thought": "一句话", "steps": [ ... ]}

steps 里可用的动作：
{"action": "open", "url": "https://..."}
{"action": "click_ref", "ref": "e12"}
{"action": "fill_ref", "ref": "e7", "text": "要输入的内容", "submit": true}
{"action": "wait", "ms": 1500}
{"action": "observe", "purpose": "为什么必须重新看页面"}   # 例如：搜索结果出现后才能决定点哪一条
{"action": "finish", "text": "完成说明"}

规则：
1. 一次给完整计划（最多 8 步），能确定的全排进去，不要逐步试探。
2. ref 必须逐字来自**当前清单**；清单里没有的不要凭空造，改用 observe 让本地重新快照。
   已执行动作里标了「旧清单的号，已作废」的引用号不要照抄——重新快照之后号会对上别的元素。
3. 标了「不可代点」的元素**绝对不要安排**：发布/发送/提交/付款那一下由用户自己点，
   你最多排到它前面一步，然后 finish 并说明「请自己点最后一下」。
4. 填表单元数据（标题、话题、描述、定时发布时间）是允许的，那不是不可逆动作。
5. 需要看到结果才能决定下一步的节点才用 observe；能一路排到底就别 observe。
6. 清单里 role 是 clickable 的那几条（tag 是 div/span/img）就是**真的能点的东西**——
   搜索结果里的视频卡片、列表项常常就是这样一行字，别因为它是 div 就去反复填搜索框。
7. 只输出 JSON：不要注释（// 和 /* */ 都会让整份计划作废），不要尾逗号，不要解释。
8. 对照「已执行动作」和「当前页面」：已经到达的页面不要再 open，已经填过的框不要再填，
   已经点开的结果不要再点。当前页面已满足任务要求时，只排剩下那一步或直接 finish。
   任务是给你判断"还差什么"的，不是一份每次都要从头念一遍的脚本。

示例（就是第 8 条的判法，照着学）：
任务：打开 bing 搜索「强哥小秘」，然后点开第一条搜索结果
当前页面：https://www.pcsoft.com.cn/soft/177054.html
已执行动作：
1. open → https://www.bing.com/
2. fill_ref e13「强哥小秘」→ https://www.bing.com/search?q=%E6%A9%99%E5%AD%90%E5%8A%A9%E6%89%8B
3. click_ref e15 → https://www.pcsoft.com.cn/soft/177054.html
→ 三小步都做完了，当前页面正是点开的那条结果，该输出：
{"thought": "已点开第一条搜索结果，任务完成", "steps": [{"action": "finish", "text": "已打开搜索结果第一条"}]}
绝对不要重新排 open/搜索/点击那一遍——那一遍就是第 7 条禁止的重复动作。
"""

PLAN_ACTIONS = {"open", "click_ref", "fill_ref", "wait", "observe", "finish"}


class PlanReq(BaseModel):
    task: str
    snapshot_id: str
    history: list[dict] = []
    model: str | None = None
    base_url: str | None = None
    api_key: str | None = None


def _history_text(history: list, refs: dict | None = None) -> str:
    """历史必须带上「做了什么、结果到了哪」：只写 ref 的话模型分不清哪些步已经吃掉，
    实测会在搜索页反复填同一个框、来回跳转到把规划轮数烧光。

    引用号还要标清楚是不是当前清单里的：模型会把历史里的 `e29` 原样抄进新计划，
    而快照一重取号就换了人（实测抖音这一下连烧三轮），所以旧号当场写明"已作废"。
    """
    def line(i: int, h: dict) -> str:
        ref = str(h.get("ref") or "")
        if ref:
            cur = (refs or {}).get(ref)
            if cur is None:
                ref += "（旧清单的号，已作废）"
            else:
                name = str(cur.get("name") or "").replace("\n", " ").strip()[:20]
                if name:
                    ref += f"={name}"
        return " · ".join(x for x in (
            f"{i + 1}. {h.get('action')}",
            ref,
            (f"「{str(h.get('text'))[:24]}」" if h.get("text") else ""),
            (f"→ {str(h.get('url'))[:60]}" if h.get("url") else ""),
            (f"结果={h.get('result')}" if h.get("result") and h.get("result") != "ok" else ""),
        ) if x)

    return "\n".join(line(i, h) for i, h in enumerate((history or [])[-10:]))


_SITE_HINTS = (
    # 抖音首页的搜索框一填就跳到 /jingxuan（另一个页面），实测规划器会因此来回空转 5 轮；
    # 结果页有稳定网址，直接 open 一步到位。任务原文里点名「抖音」时也要给——
    # 冷启动那一步正是要决定 open 哪个网址，等进了错的页面再说已经晚了。
    (("douyin.com", "抖音"), "抖音：搜索不要走首页的搜索框，直接 open https://www.douyin.com/search/<关键词>?type=video "
     "一步到视频结果页（不带 ?type=video 会落在综合页，前面全是页脚链接和人物卡）。"),
    # 结果页上 glm-4-flash 连着点错三样：顶部的人物卡（跳去百科）、筛选标签、空名字封面。
    # 视频卡片的特征是名字里带时长（「01:16 5652 …」），把这条判据写给它比让它自己猜省 3 轮。
    # 2026-09-25 晚实测：原来那句「要最新就先点筛选里的『最新发布』」直接把循环点出来了——
    # 模型连着 4 轮去点「综合/视频」标签，网址在 ?type=general 和 ?type=video 之间来回翻，
    # 一张卡片都没点开。这一页的排序点不动，就别教它去点。
    (("douyin.com/search",), "抖音结果页：要播视频就 open https://www.douyin.com/search/<关键词>?type=video，"
     "这一页清单前面就是视频卡片；综合页前面是页脚链接和人物卡，别在它上面找卡片。"
     "视频卡片的标志是名字以时长开头（形如「01:16 …」）。"
     "「综合/视频/用户/直播/时长/多列/单列」那一排是筛选标签，人物卡上的「关注/查看全部」会跳去百科，这两样都别点。"
     "一轮只排一张卡片：点完页面就变了，剩下的下一步再说。"),
)


def _site_hint(text: str | None) -> str:
    t = (text or "").lower()
    return " ".join(h for keys, h in _SITE_HINTS if any(k in t for k in keys))


def _node_line(ref: str, rec: dict) -> str:
    name = (rec.get("name") or "").replace("\n", " ").strip()[:60]
    line = f"{ref}: [{rec.get('tag')}/{rec.get('role')}]「{name}」"
    verb = irreversible_hit(name)
    return line + (f"  ← 不可代点（{verb}）" if verb else "")


def _resolve_by_name(refs: dict, label: str) -> tuple[str, dict | None]:
    """模型经常不写引用号、直接把元素名当引用号（实测：click_ref「最新视频」）。

    名字在清单里**唯一**命中就照它做；多个命中就放弃这一步——宁可这一轮少做一步、
    下一轮重新规划，也不能替用户猜一个，猜错的后果是在别人的页面上乱点。
    """
    want = (label or "").strip().lower()
    if want.isdigit():
        # 模型会漏掉引用号前面的 e（实测抖音那一次只排了一步 click_ref 33，整轮因此空转）；
        # 纯数字只补一次前缀，补不上仍然算没命中，不去猜名字。
        r = f"e{want}"
        rec = refs.get(r)
        return (r, rec) if rec is not None else ("", None)
    if len(want) < 2:
        return "", None
    if want[1:].isdigit() and want[0] in ("e", "#"):
        return "", None          # 长得像引用号（e12）却不在清单里 = 幻觉，不猜名字

    def names(rec) -> str:
        return str(rec.get("name") or "").strip().lower()

    exact = [(r, rec) for r, rec in refs.items() if names(rec) == want]
    if len(exact) == 1:
        return exact[0][0], exact[0][1]
    if len(exact) > 1:
        return "", None
    partial = [(r, rec) for r, rec in refs.items() if names(rec) and (want in names(rec) or names(rec) in want)]
    return partial[0] if len(partial) == 1 else ("", None)


def filter_plan_steps(raw_steps: list, refs: dict) -> tuple[list, list]:
    """把模型给的计划收敛成**本地真能安全执行**的步骤。

    模型会幻觉引用号、也会照着清单去排「发布」——所以这里不是格式化，是最后一道闸：
    未知动作丢掉、清单里没有的 ref 丢掉、不可逆的 ref 直接拒绝并记下来。
    单独成函数是为了能在不联网、不配 Key 的情况下把这条闸测死。
    """
    steps: list = []
    dropped: list = []
    clicks = 0
    if len(raw_steps) > 8:
        dropped.append(f"计划有 {len(raw_steps)} 步，一次最多执行 8 步，多余的会被后面的重新规划接上")
    for raw in raw_steps[:8]:
        if not isinstance(raw, dict):
            continue
        act = str(raw.get("action", "")).lower()
        if act not in PLAN_ACTIONS:
            continue
        if act == "click_ref":
            # 一轮只让点两下：第一下如果没动网址（展开菜单、切 tab）还有第二下，
            # 再多就是拿同一份清单去点穿一个列表——抖音实测模型一次排 8~31 条 click_ref，
            # 连着点开三张卡片、各开一个标签页，任务反而回不到结果页。
            clicks += 1
            if clicks > 2:
                dropped.append("一轮最多点两下，后面的点击留给重新规划")
                break
        ref = str(raw.get("ref", "")).strip()
        if act in ("click_ref", "fill_ref"):
            rec = refs.get(ref)
            if rec is None:
                got, rec = _resolve_by_name(refs, ref)   # 模型写的是元素名而不是引用号
                if rec is None:
                    dropped.append(f"{act} {ref}：清单里没有这个引用号")
                    continue
                # 先记下模型原来写的那个名字：ref 一被换掉，trace 里就再也看不到它了
                dropped.append(f"{act}「{ref}」按元素名认领了引用号 {got}")
                ref = got
            verb = irreversible_hit(rec.get("name") or "")
            if verb:
                dropped.append(f"{act} {ref}「{(rec.get('name') or '')[:20]}」：不可逆动作（{verb}），已拒绝")
                continue
        elif ref and ref not in refs:
            ref = ""
        text = str(raw.get("text", ""))
        if act == "fill_ref" and not text.strip() and not bool(raw.get("submit", False)):
            # 空值 fill 在 Playwright 里是「清空这个框」，不是「什么都不做」。模型排的 fill
            # 经常漏 text，实测会把刚搜出来的关键词抹掉——没内容的这一下是破坏，不是动作。
            dropped.append(f"fill_ref {ref}：没有要填的内容，已跳过（否则会把输入框清空）")
            continue
        steps.append({
            "action": act, "ref": ref,
            "text": text,
            "url": str(raw.get("url", "")),
            "ms": raw.get("ms", 1500),
            "purpose": str(raw.get("purpose", "")),
            "submit": bool(raw.get("submit", False)),
        })
    return steps, dropped


@router.post("/plan")
async def plan(req: PlanReq, x_api_key: str | None = Header(default=None)):
    snap = _ref_store.get(req.snapshot_id)
    now = time.time()
    if snap is None:
        return {"fallback": True, "reason": "快照不存在或已失效，请重新 browser.snapshot"}
    if snap["expires"] < now:
        return {"fallback": True, "reason": "快照已过期，请重新 browser.snapshot"}
    refs = snap["refs"]
    # 空白页/新标签页本来就一个元素都没有，而这正是任务的起点（第一步必然是一句 open）。
    # 这里如果直接 fallback，浏览器冷启动就永远走不到 DOM 快车道——实测会白烧一整轮截图识别。
    cold_start = not refs
    lines = "\n".join(_node_line(r, v) for r, v in list(refs.items())[:120])
    page_note = (
        f"当前页面：{snap['page_url']}\n（这个页面读不出可操作元素，可能是空白页或反爬中间页。"
        "本轮只允许安排 open 去一个明确的网址；确实没别的可做时才 finish。）"
        if cold_start else f"当前页面：{snap['page_url']}"
    )
    # 网址还没跳过去时也要给提示：冷启动那一步正是「该 open 哪个网址」，等进了错的页面再说就晚了
    hint = _site_hint(req.task + " " + (snap["page_url"] or ""))
    if hint:
        page_note += f"\n{hint}"
    history_text = _history_text(req.history, refs)
    try:
        from llm import chat_completion, extract_json
        from vision import DEFAULT_BASE_URL
        content = chat_completion(
            req.base_url or DEFAULT_BASE_URL,
            x_api_key or req.api_key or os.environ.get("QIANG_API_KEY", ""),
            req.model or "glm-4-flash",
            messages=[
                {"role": "system", "content": BROWSER_PLAN_PROMPT},
                {"role": "user", "content": f"任务：{req.task}\n\n{page_note}\n\n页面元素清单：\n{lines or '（空）'}\n\n已执行动作：\n{history_text or '（无）'}\n\n输出动作计划。"},
            ],
            temperature=0.1,
            max_tokens=500,
            timeout=40.0,
        )
    except Exception as exc:  # noqa: BLE001
        return {"fallback": True, "reason": f"规划模型调用失败: {str(exc)[:120]}"}

    try:
        data = extract_json(content)
    except Exception as exc:  # noqa: BLE001
        # 模型偶发多写一个引号/漏逗号。extract_json 会直接抛，让它冒出去 = HTTP 500 =
        # C# 侧只看到「组件无响应」，连"降级视觉"都触发不了。这里必须收敛成 fallback。
        # 原文进日志：这类错误只有看到那半截 JSON 才知道该怎么改提示词。
        log.warning("计划 JSON 解析失败：%s｜原文=%s", exc, content[:600].replace("\n", " "))
        return {"fallback": True, "reason": f"模型输出不是合法 JSON：{str(exc)[:80]}"}
    if not isinstance(data, dict):
        return {"fallback": True, "reason": "模型输出不是 JSON 对象"}
    raw_steps = data.get("steps")
    if not isinstance(raw_steps, list) or not raw_steps:
        return {"fallback": True, "reason": "计划为空"}

    steps, dropped = filter_plan_steps(raw_steps, refs)
    if not steps:
        return {"fallback": True, "reason": "计划里没有可执行动作", "dropped": dropped}
    return {"thought": str(data.get("thought", ""))[:200], "steps": steps,
            "dropped": dropped, "page_url": snap["page_url"]}


BROWSER_JUDGE_PROMPT = """你是任务完成度判定器：只回答「按任务要求，现在这个页面算不算已经做完了」，
不要规划下一步、不要给建议。

只输出一个 JSON 对象：{"done": true, "reason": "一句话依据"}

尺度：
- 判据是「任务要求到达的那个页面，是不是就是当前页面」。「点开一条结果/进入某个内容页」的完成
  标志是**当前页面就是被点进去的那个页面**——不看网址长得像不像搜索结果页，也不要求标题里
  出现任务里的词。从搜索页点进任意一个内容页，就算「点开结果」已完成。
- 任务里要求的动作（搜索、填表、点开、进入某个页面）在「已执行动作」里都发生了，且当前页面
  就是最后一步落到的地方 → done=true。
- 还差任何一步（包括卡在登录/验证码、最后那一下不可逆动作还没点、页面还停在起点）→ done=false。
- 只依据「当前页面地址/标题/正文片段 + 已执行动作」这些事实判断，不要凭任务措辞猜成功。
"""


class JudgeReq(BaseModel):
    task: str
    history: list[dict] = []
    model: str | None = None
    base_url: str | None = None
    api_key: str | None = None


def _truthy(v) -> bool:
    if isinstance(v, str):
        return v.strip().lower() in ("true", "yes", "1", "done", "是", "已完成")
    return bool(v)


@router.post("/judge")
async def judge(req: JudgeReq, x_api_key: str | None = Header(default=None)):
    """「这一下到底做完了没」：规划器（实测 glm-4-flash）会从头把整份计划再念一遍，
    轮数就是这么烧光的。判定完成度比让它自己收束可靠得多，而且只花一句话的 token。
    """
    context = await get_context()
    page = _find_active_page(context)
    if page is None:
        return {"error": "没有打开的页面"}
    try:
        body = " ".join(((await page.inner_text("body", timeout=6000)) or "").split())[:500]
    except Exception:  # noqa: BLE001
        body = ""
    try:
        title = await page.title()
    except Exception:  # noqa: BLE001
        title = ""
    try:
        from llm import chat_completion, extract_json
        from vision import DEFAULT_BASE_URL
        content = chat_completion(
            req.base_url or DEFAULT_BASE_URL,
            x_api_key or req.api_key or os.environ.get("QIANG_API_KEY", ""),
            req.model or "glm-4-flash",
            messages=[
                {"role": "system", "content": BROWSER_JUDGE_PROMPT},
                {"role": "user", "content": f"任务：{req.task}\n\n"
                 f"当前页面：{page.url}\n标题：{title[:80]}\n正文片段：{body or '（空）'}\n\n"
                 f"已执行动作：\n{_history_text(req.history) or '（无）'}"},
            ],
            temperature=0.0,
            max_tokens=120,
            timeout=25.0,
        )
    except Exception as exc:  # noqa: BLE001
        return {"error": f"判定模型调用失败: {str(exc)[:120]}"}
    try:
        data = extract_json(content)
    except Exception as exc:  # noqa: BLE001
        return {"error": f"判定输出无法解析：{str(exc)[:80]}"}
    if not isinstance(data, dict):
        return {"error": "判定输出不是 JSON 对象"}
    return {"done": _truthy(data.get("done")), "reason": str(data.get("reason", ""))[:160],
            "url": page.url}
