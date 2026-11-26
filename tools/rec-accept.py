#!/usr/bin/env python3
"""录屏端到端验收（装机版）：真录一段，再用「成片 vs 母带逐帧 PSNR」量出镜头到底动在哪一秒。

为什么用 PSNR 而不是看眼睛：这轮改的三件事（镜头提前 0.4 秒、事件时钟对齐 ffmpeg 第一帧、
60fps 母带）全是「某一秒画面对不对」的问题。人能看出糊不糊，看不出镜头提前了 0.4 还是滞后 0.6。
母带是准 VFR、成片是定帧率，两边帧数天然不同，所以比对前先把母带用同一个 `fps=` 补一遍；
补完逐帧 PSNR 高 = 这一帧没被动过，低 = 镜头正在放大/平移。

时间零点由片头一个「光标方波」钉死（见 sync_strobe）：动作的视频时间原本只能由
「母带时长 ← 停止时刻」反推，而这条链上右键菜单派发 + gdigrab 起进程就要 2~3 秒，比 0.4 秒的
被测信号还大一个量级。方波是光标进出左上角同一个 24x24 取样框，母带里那一跳的帧号就是零点，
误差 ≤1 帧。跑两遍（lead=0.4 和 lead=0）仍然保留：零点管绝对量，两遍做差管「设置里那个数真的进了链」。

3D 档用「双胞胎对照」：把这一路日志里的 -vf 原串摘掉 perspective 两段，同一母带重渲一遍，
再和 App 的成片逐帧比。两版只差一个滤镜，所以差出来的那几段就是形变生效的区间——
跨路比 2D/3D 的移动段 PSNR 中位数不算数，两遍镜头停在别的画面上、动多久也不同，比的是内容不是滤镜。

用法（装机版已安装、桌面 1920x1080、无遮挡）：
    python tools/rec-accept.py            # 三遍（2D 提前 0.4 / 提前 0 / 3D）+ 一组硬断言
    python tools/rec-accept.py --single   # 只按当前设置录一遍，打印量出来的数
产物：.pack/rec-accept/result.json
"""
import argparse
import ctypes
import json
import os
import re
import statistics
import subprocess
import sys
import time
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / ".pack" / "rec-accept"
FF = ROOT / ".pack" / "engines" / "ffmpeg" / "ffmpeg.exe"
FP = ROOT / ".pack" / "engines" / "ffmpeg" / "ffprobe.exe"
RECS = Path.home() / "Videos" / "QiangAssistant"
EXE = Path.home() / "AppData/Local/Programs/QiangAssistant/QiangAssistant.exe"
SETTINGS = Path.home() / "AppData/Roaming/QiangAssistant/settings.json"
LOGS = Path.home() / "AppData/Local/QiangAssistant/logs"
# 装机版真正跑过的 -vf 落盘处：App 只认这个环境变量，而 App 由本脚本重启，所以继承得到。
# 每次开跑先清空，免得上一趟的链被当成这一趟的。
VF_DIR = Path.home() / "AppData/Local/QiangAssistant/vf-dump"
os.environ["QIANG_DUMP_VF"] = str(VF_DIR)
VF_LOG = VF_DIR / "vf.log"
if VF_LOG.exists():
    VF_LOG.unlink()
GUI = str(ROOT / "tools" / "gui.ps1")
UIA = str(ROOT / "tools" / "uia.ps1")
BALL = str(ROOT / "tools" / "ball.ps1")

PSNR_FLOOR = 35.0     # 低于这个值 = 这一帧被镜头动过
PAN_SNR_MIN = 42.0    # 全景段成片该和母带几乎一模一样
LEAD = 0.75           # 设置里默认的提前量，也就是推进时长（ZoomOptions.RampInSec）。0.40 那一档拿同一把
                        # 尺子量出来只有参考片一半的时长，用户判成「抽一下」，这轮按 FocuSee 读数放慢到 0.75
TWIN_NOISE = 35.0     # 双胞胎对照：同一条链摘掉 perspective 重渲，段外本该逐帧一模一样
TWIN_RESHAPED = 30.0  # 段内低到这个以下 = 透视真的把这一帧压歪了


def db(v):
    """成片与母带完全一致时 psnr 给出 inf，打印和断言都按「无穷好」处理。"""
    return "inf" if v == float("inf") else round(v, 2)


user32 = ctypes.windll.user32


def ps(script, *args):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, *args],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    return (r.stdout or "").strip()


def move(x, y):
    user32.SetCursorPos(int(x), int(y))


def click(x, y, label="", right=False, log=None):
    move(x, y)
    time.sleep(0.03)
    down, up = (0x0008, 0x0010) if right else (0x0002, 0x0004)
    user32.mouse_event(down, 0, 0, 0, 0)
    time.sleep(0.05)
    user32.mouse_event(up, 0, 0, 0, 0)
    if log is not None:
        log.append({"t": time.time(), "label": label})


def ball_windows():
    out = [l.strip() for l in ps(BALL).splitlines() if l.strip()]
    if not out or out[0].startswith("NO-"):
        raise RuntimeError(f"找不到悬浮球窗口：{out}")
    smallest = [int(v) for v in out[0].split(",")]
    i = out.index("all:") if "all:" in out else 0
    return smallest, [l for l in out[i + 1:] if "," in l]


def probe(path):
    out = subprocess.run([str(FP), "-v", "error", "-select_streams", "v:0", "-show_entries",
                          "stream=r_frame_rate,nb_frames,duration,width,height", "-of",
                          "default=nw=1:nk=0", str(path)], capture_output=True, text=True).stdout
    kv = dict(l.split("=", 1) for l in out.splitlines() if "=" in l)
    missing = {"r_frame_rate", "nb_frames", "duration", "width", "height"} - set(kv)
    if missing:
        raise RuntimeError(f"ffprobe 读不到 {sorted(missing)}（{path.name}）")
    n, d = kv["r_frame_rate"].split("/")
    return {"fps": round(float(n) / float(d), 3), "frames": int(kv["nb_frames"]),
            "duration": round(float(kv["duration"]), 3), "path": str(path)}


def wait_final(path, timeout=420):
    """`_缩放.mp4` 在编码开始那一刻就被创建，而 `-movflags +faststart` 把 moov 放在文件头，
    所以中途 ffprobe 已经能列出一条视频流、却没有帧数和时长——拿它当产物就是拿半截片子当结论。
    等「大小连续三次不变 + ffprobe 字段齐」才算写完（实测一次缩放要跑 30~70 秒）。
    """
    last, stable = -1, 0
    for _ in range(timeout):
        time.sleep(1.0)
        size = path.stat().st_size if path.exists() else -1
        stable = stable + 1 if (size == last and size > 0) else 0
        last = size
        if stable >= 2:
            try:
                return probe(path)
            except RuntimeError:
                stable = 0
    raise RuntimeError(f"{path.name} 等 {timeout} 秒仍没写完")


def psnr_stats(tag):
    vals = []
    for line in (OUT / f"psnr-{tag}.log").read_text(encoding="utf-8", errors="replace").splitlines():
        # 实测这个 nightly 的 stats 行是「n:1 mse_avg:... psnr_avg:7.37 psnr_y:...」，逐帧全片内平均取 psnr_avg
        d = dict(kv.split(":", 1) for kv in line.split() if ":" in kv)
        if "psnr_avg" in d:
            vals.append(float(d["psnr_avg"]))
    if len(vals) < 30:
        raise RuntimeError(f"PSNR 统计只有 {len(vals)} 帧，看不出镜头动在哪一秒：psnr-{tag}.log")
    return vals


def run_ff(args, cwd=None):
    return subprocess.run([str(FF), "-hide_banner", "-loglevel", "error", "-y", *args],
                          capture_output=True, text=True, cwd=cwd or str(OUT))


def psnr_pair(a, b, tag, ref_fps=None):
    """逐帧 PSNR。ref_fps 不为空时先给第二路挂同一个 `fps=`：母带是准 VFR（gdigrab 会丢帧，
    实测 18.07 秒只有 1042 帧），而成片被链头的 fps= 补成了定帧率，两边帧数不同就没法按序配对。
    用同一个重采样规则对齐，两条时间轴才真的按秒对上。"""
    stats = OUT / f"psnr-{tag}.log"
    if stats.exists():
        stats.unlink()
    # stats_file 只能给相对路径：绝对路径里的盘符冒号会被滤镜解析器当成选项分隔符（实测整条命令报错、文件不生成）
    fc = f"psnr=stats_file={stats.name}" if ref_fps is None else \
        f"[1:v]fps={ref_fps:g}[r];[0:v][r]psnr=stats_file={stats.name}"
    r = run_ff(["-i", str(a), "-i", str(b), "-filter_complex", fc, "-f", "null", "-"])
    if not stats.exists():
        raise RuntimeError(f"psnr 没跑起来：{r.stderr[-300:]}")
    return psnr_stats(tag)


def per_frame_psnr(zoomed, master, fps, tag):
    return psnr_pair(zoomed, master, tag, ref_fps=fps)


def runs(flags, fps):
    out, start = [], None
    for i, f in enumerate(flags):
        if f and start is None:
            start = i
        elif not f and start is not None:
            out.append((start / fps, i / fps)); start = None
    if start is not None:
        out.append((start / fps, len(flags) / fps))
    # 60fps 下一两帧的毛刺多半是光标闪烁或编码器抖动，不算一次镜头运动
    return [(round(a, 3), round(b, 3)) for a, b in out if b - a >= 3 / fps]


def zoom_log_line(want_name):
    """App 自己写在 %LOCALAPPDATA% 日志里的那一行「动态缩放: …（N 个关键帧，X 倍，2D/3D，提前 Ys，滤镜 Z 字符）」。

    这是唯一能直接证明「设置里那两个控件真的走到了滤镜」的观测点：产物本身看不出身上的档位，
    而从滤镜长度能反推透视段有没有挂上去（3D 一定比 2D 长）。产物文件先落盘、日志行后写，所以按文件名轮询。
    """
    f = LOGS / f"app-{time.strftime('%Y%m%d')}.log"
    for _ in range(20):
        if f.exists():
            lines = [l for l in f.read_text(encoding="utf-8", errors="replace").splitlines()
                     if "动态缩放:" in l and want_name in l]
            if lines:
                return lines[-1]
        time.sleep(0.5)
    return ""


def invoke_menu(cx, cy, name):
    """右键开菜单 + UIA Invoke，最多三次：刚重启的 App 里悬浮球窗口先出现、菜单随后才接好，
    第一次点空是常态（实测就这么挂在验收第一步）。点菜单不进事件日志，免得搅了提前量的测算。"""
    for i in range(3):
        click(cx, cy, "", right=True)
        time.sleep(0.8)
        out = ps(UIA, "invoke", name)
        if out == "invoked":
            return i
        print(f"  第 {i + 1} 次没点亮 {name}，拿到 {out!r}")
        ps(GUI, "key", "-Text", "esc")
        time.sleep(0.6)
    raise RuntimeError(f"右键菜单里的 {name} 三次都没点到")


SYNC_ON = (4, 4)        # 左上角：光标进 24x24 取样框
SYNC_OFF = (4, 1000)    # 同一条左边框上、框外


def sync_strobe():
    """在录屏开头打一个「光标方波」当时间零点，返回最后一次进入取样框的墙钟时刻。

    为什么非要有它：动作的视频时间原本只能由「母带时长 ← 停止时刻」反推，而这条链上有三段
    说不清的延迟——右键菜单派发、gdigrab 起进程到第一帧（实测 2~3 秒，比 0.4 秒的提前量还大）、
    停止时等 ffmpeg 落盘。0.4 秒的断言建立在这种秒级误差上等于没测。
    光标是 gdigrab 直接画进帧里的（-draw_mouse 默认开），所以它在左上角出现的那一刻就是零点的
    实证，误差 ≤ 1 帧；两侧都用同一个 Python 单调时钟，菜单/起进程/停止三段延迟一起被消掉。
    """
    move(600, 600)
    time.sleep(0.3)
    for _ in range(3):
        move(*SYNC_ON); time.sleep(0.15)
        move(*SYNC_OFF); time.sleep(0.15)
    move(*SYNC_ON)
    t = time.time()
    time.sleep(0.4)
    move(600, 600)
    return t


def sync_anchor(master, fps):
    """从母带左上角 24x24 的亮度序列里找出最后一次「光标进入」，反推出这一路的 t0（视频第一帧的墙钟）。"""
    stats = OUT / f"sync-{master.stem}.log"
    if stats.exists():
        stats.unlink()
    run_ff(["-i", str(master), "-vf",
            f"fps={fps:g},crop=24:24:0:0,format=gray,signalstats,metadata=print:file={stats.name}",
            "-f", "null", "-"])
    if not stats.exists():
        raise RuntimeError("signalstats 没出文件，量不到光标方波")
    ser = []
    for line in stats.read_text(encoding="utf-8", errors="replace").splitlines():
        if "YAVG" in line:
            ser.append(float(line.split("=", 1)[1]))
    if len(ser) < 60:
        raise RuntimeError(f"亮度序列只有 {len(ser)} 帧")
    lo, hi = min(ser), max(ser)
    if hi - lo < 1.5:
        raise RuntimeError(f"左上角亮度一个像素都没动过（{lo}~{hi}），同步方波没被录进去")
    base = statistics.median(ser)
    on = [abs(v - base) > (hi - lo) / 4 for v in ser]      # 方向不定：白底光标压暗、黑底抬亮，都算「在框里」
    edges = [i for i in range(1, len(on)) if on[i] and not on[i - 1]]
    if len(edges) < 3:
        raise RuntimeError(f"只找到 {len(edges)} 次光标进入取样框，方波被打断了")
    j = edges[-1]
    return round(j / fps, 4), len(edges), round(hi - lo, 1)


def filter_for(master_path):
    """装机版这一路真正跑过的 `-vf` 原串，来自 App 落盘的 vf.log（FFmpegService.DumpFilterChain）。

    为什么非要它：产物本身看不出身上挂没挂透视，而「3D 到底改动了哪几帧」需要一个只差这一个
    变量的对照——只有拿同一条链删掉 perspective 再渲一遍才做得到，那就得先拿到链本身。
    早先是从今天那条 ffmpeg 日志里抠的，可日志只留命令行前 12 个参数，窗口档的 -vf 恰好排在
    那之后，于是永远抠不到——所以改成让 App 在设了 QIANG_DUMP_VF 时把原串一次一行落盘。
    一路一趟按顺序追加，最后一条就是刚刚那趟的链。
    """
    f = Path(os.environ.get("QIANG_DUMP_VF")
             or Path.home() / "AppData/Local/QiangAssistant/vf-dump") / "vf.log"
    if not f.exists():
        return ""
    lines = [l for l in f.read_text(encoding="utf-8").splitlines() if l.strip()]
    return lines[-1] if lines else ""


def split_filters(vf):
    """按顶层逗号切滤镜链。表达式里的逗号都关在单引号里（enable='between(t,1,2)+…'），不能一起切。"""
    parts, buf, quoted = [], [], False
    for ch in vf:
        if ch == "'":
            quoted = not quoted
        if ch == "," and not quoted:
            parts.append("".join(buf)); buf = []
        else:
            buf.append(ch)
    parts.append("".join(buf))
    return parts


def tilt_windows(vf):
    """滤镜串里每个 perspective 的 enable 区间 = 3D 形变真正生效的那几段（镜头正在移动）。"""
    out = []
    for seg in split_filters(vf):
        if not seg.startswith("perspective="):
            continue
        m = re.search(r"enable='([^']+)'", seg)
        if m:
            out += [(float(a), float(b))
                    for a, b in re.findall(r"between\(t,([0-9.]+),([0-9.]+)\)", m.group(1))]
    return sorted(out)


def twin_render(run):
    """同一母带、同一条滤镜链、同一套编码参数，只把 perspective 摘掉再渲一遍。

    为什么不拿 2D 那一路的移动段 PSNR 来比：两遍的镜头停在不同的画面上、每段动多久也不一样，
    跨路比中位数比的是内容不是滤镜（实测 2D 移动段 9.27dB「低于」3D 的 9.81dB，方向是反的）。
    双胞胎只差 perspective 这一段，于是逐帧 PSNR 低的地方就是它动过手的地方。
    """
    kept = [s for s in split_filters(run["filter"]) if not s.startswith("perspective=")]
    twin = OUT / f"twin-{Path(run['master_path']).stem}.mp4"
    if twin.exists():
        twin.unlink()
    r = run_ff(["-i", run["master_path"], "-vf", ",".join(kept), "-an", "-c:v", "libx264",
                "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p",
                "-movflags", "+faststart", str(twin)])
    if not twin.exists():
        raise RuntimeError(f"双胞胎没渲出来：{r.stderr[-300:]}")
    return wait_final(twin), twin


# 四个屏幕角，内缩 8px。下面那对刻意停在 y=1032（任务栏上沿）：点到底边 1072 就是按 Start
# 和通知中心，它们会抢走前台，悬浮球的右键菜单随之点不到（实测整条验收卡在 rec-stop）。
# 取景几何要的「离边多近」在 8px 上已经拿到，y 方向差 40px 不影响判据。
CORNER_CLICKS = [("tl", 8, 8), ("tr", 1912, 8), ("bl", 8, 1032), ("br", 1912, 1032)]
PATCH = 70            # 取样块边长（母带像素）：够含住箭头光标和它旁边那点结构，又不至于大到裁出画
ZOOM_GRID = [round(1.05 + 0.05 * i, 2) for i in range(32)]   # 1.05 ~ 2.60，跨过设置里能选到的每一档
NCC_MIN = 0.40        # 最佳相关低于它 = 那块屏幕角压根没出现在成片里（老 bug 就是这么露馅的）
SEARCH_PAD = 44       # 只在这一角的边线附近找：取景框贴边时母带角点就该落在这圈里
STRIDE = 4
FLAT_STD = 6.0        # 模板标准差不到这个值 = 这块内容是纯色，相关没有意义，只能看截图
CORNER_EDGE_MIN = 8.0  # 点击点在成片里离最近边线的距离下限：源里内缩 16px、倍率 ≥1.3，物理上限约 21~35px


def frame_gray(video, n, name, ref_fps=None):
    """按成片帧号取一帧灰度图。母带是准 VFR，所以它要先过同一个 `fps=` 才和成片帧号同一把尺。"""
    out = OUT / f"{name}.png"
    if out.exists():
        out.unlink()
    vf = f"fps={ref_fps:g}," if ref_fps else ""
    r = run_ff(["-i", str(video), "-vf", vf + f"select=eq(n\\,{n}),format=gray",
                "-frames:v", "1", str(out)])
    if not out.exists():
        raise RuntimeError(f"{Path(str(video)).name} 第 {n} 帧没导出来：{r.stderr[-200:]}")
    return np.asarray(Image.open(out).convert("L"), dtype=np.float32)


def match_at_corner(frame, patch, corner, zoom):
    """把母带那一角的内容按倍率放大，在成片对应的角附近找它落在哪。

    只搜角点附近 SEARCH_PAD 圈：镜头要给边角留边距，能装下这个点的取景框必然贴着画框边线，
    于是母带角点在成片里的位置只会在那一小圈里走。搜整幅图既慢又会在纯色桌面上认错。
    返回 (最佳归一化相关, 模板左上角在成片里的坐标)，相关按零均值算，抗得住锐化整体提亮。
    """
    th, tw = int(round(patch.shape[0] * zoom)), int(round(patch.shape[1] * zoom))
    H, W = frame.shape
    if th < 8 or tw < 8 or th > H or tw > W:
        return -1.0, None
    t = np.asarray(Image.fromarray(patch.astype(np.uint8)).resize((tw, th), Image.LANCZOS),
                   dtype=np.float32)
    if t.std() < FLAT_STD:
        return -1.0, None                     # 纯色块：相关没有意义，交回上层标 flat
    base_y = 0 if corner in ("tl", "tr") else H - th
    base_x = 0 if corner in ("tl", "bl") else W - tw
    y0, x0 = max(0, base_y - SEARCH_PAD), max(0, base_x - SEARCH_PAD)
    reg = frame[y0:min(H, y0 + th + 2 * SEARCH_PAD), x0:min(W, x0 + tw + 2 * SEARCH_PAD)]
    if reg.shape[0] < th or reg.shape[1] < tw:
        return -1.0, None
    tc = t - t.mean()
    tn = float(np.sqrt((tc * tc).sum()))
    sw = np.lib.stride_tricks.sliding_window_view(reg, (th, tw))[::STRIDE, ::STRIDE]
    a = sw - sw.mean(axis=(-2, -1), keepdims=True)
    den = np.sqrt((a * a).sum(axis=(-2, -1))) * tn
    ncc = np.where(den > 1e-6, (a * tc).sum(axis=(-2, -1)) / np.maximum(den, 1e-9), -1.0)
    k = np.unravel_index(int(np.argmax(ncc)), ncc.shape)
    if float(ncc[k]) < 0:
        return -1.0, None
    return float(ncc[k]), (y0 + k[0] * STRIDE, x0 + k[1] * STRIDE)


def corner_patch(frame, corner, w, h, size=PATCH):
    """母带某一角的取样块左上角坐标（往画面内收 size 像素）。"""
    px0 = 0 if corner in ("tl", "bl") else w - size
    py0 = 0 if corner in ("tl", "tr") else h - size
    return py0, px0


def corner_report(run):
    """每一击：在成片里找到母带那一角，报出点击点到画框边线的距离。

    这是「点边角录不到」唯一的实证判据：不推理滤镜串，直接拿产物和母带对像素。
    老版本的取景框被夹在卡片内容矩形里、合法区间反了，于是角上点下去放的却是画面偏中间——
    这一关必然表现为成片对应角上相关值崩了，而不是靠读代码看出来。
    """
    fps = run["zoomed"]["fps"]
    by_label = {e["label"]: e["t"] for e in run["log"]}
    out = []
    for corner, x, y in CORNER_CLICKS:
        if corner not in by_label:
            continue
        vt = by_label[corner] - run["t0"]
        n = max(0, min(run["zoomed"]["frames"] - 1, round(vt * fps)))
        mf = frame_gray(run["master_path"], n, f"cm-{corner}-{n}", ref_fps=fps)
        of = frame_gray(run["zoomed_path"], n, f"cz-{corner}-{n}")
        h, w = mf.shape
        # 取样块先按 70px 取，那块要是纯色（纯壁纸的角）就放大到 160px 再取：纯色块上
        # 归一化相关没有意义，会得到一个假的「找不到」，而真正要排除的只是「没结构可对齐」。
        size = PATCH
        for cand in (PATCH, 160):
            py0, px0 = corner_patch(mf, corner, w, h, cand)
            if mf[py0:py0 + cand, px0:px0 + cand].std() >= FLAT_STD:
                size = cand
                break
        py0, px0 = corner_patch(mf, corner, w, h, size)
        patch = mf[py0:py0 + size, px0:px0 + size]
        if patch.std() < FLAT_STD:
            out.append({"corner": corner, "video_t": round(vt, 3), "frame": n, "ncc": None,
                        "reason": f"flat-patch（这一角 {size}px 内是纯色，像素对不上，只能看截图）"})
            continue
        best = (-1.0, None, None)
        for z in ZOOM_GRID:
            score, pos = match_at_corner(of, patch, corner, z)
            if score > best[0]:
                best = (score, pos, z)
        score, pos, z = best
        if pos is None:
            out.append({"corner": corner, "video_t": round(vt, 3), "frame": n, "ncc": -1.0,
                        "reason": "no-match"})
            continue
        # 点击点在成片里的位置 = 取样块落点 + 点击点相对块左上角的内缩量 × 倍率
        ox, oy = pos[1] + (x - px0) * z, pos[0] + (y - py0) * z
        out.append({"corner": corner, "video_t": round(vt, 3), "frame": n, "ncc": round(score, 3),
                    "zoom": z, "at": [round(ox, 1), round(oy, 1)],
                    "margin": round(min(ox, w - ox, oy, h - oy), 1)})
        a, b = max(0, int(oy) - 150), max(0, int(ox) - 150)
        Image.fromarray(of[a:int(oy) + 150, b:int(ox) + 150].astype(np.uint8)).save(OUT / f"crop-{corner}.png")
    return out


def record_once(tag, corners=False):
    """录一段约定节奏的操作：四次独立动作 + 中途验一次红点。返回产物、时间戳、UI 判定。

    corners=True 换成「四个屏幕角各点一下」的节奏：这一路量的是取景几何（那一下点得到点不到），
    不是提前量，所以每个动作之间要拉开到 SessionGapSec(2.5) 以上，让它各自成一个放大窗——
    挤在同一个窗里只会平移，平移根本不裁边，边角取景的 bug 就露不出来。
    """
    before = set(RECS.glob("录屏_*.mp4"))
    (bx, by, bw, bh), _ = ball_windows()
    cx, cy = bx + bw // 2, by + bh // 2
    log = []

    invoke_menu(cx, cy, "rec-start")
    time.sleep(2.0)                     # 给 gdigrab 起进程留点时间，剩下的由同步方波自己确认
    t_sync = sync_strobe()
    time.sleep(1.2)                     # 第一个动作离零帧远一点：贴着片头的放大窗会被剪辑截断，量不出提前量

    if corners:
        for name, x, y in CORNER_CLICKS:
            click(x, y, name, log=log)
            time.sleep(2.9)
    else:
        click(520, 420, "click-1", log=log); time.sleep(2.2)
        click(1380, 760, "click-2", log=log); time.sleep(2.2)
        move(900, 500)
        ps(GUI, "type", "-Text", "zicheshuzishuzizishu")      # 连续打字，归成一个簇
        time.sleep(1.6)
        user32.mouse_event(0x0002, 0, 0, 0, 0)                # 框选
        for i in range(1, 41):
            move(700 + 550 * i / 40, 300 + 340 * i / 40); time.sleep(0.012)
        user32.mouse_event(0x0004, 0, 0, 0, 0)
        log.append({"t": time.time(), "label": "select"}); time.sleep(2.2)
        click(1500, 300, "click-3", log=log)

    n0 = len(ball_windows()[1])
    click(bx + 20, by + 28, "dot-click")                  # 红点：什么都不该发生
    time.sleep(0.9)
    n1 = len(ball_windows()[1])
    click(cx, by + 26, "upper-click")                     # 上半部：照常弹指令框
    time.sleep(0.9)
    n2 = len(ball_windows()[1])
    ps(GUI, "key", "-Text", "esc"); time.sleep(0.5)
    # 判据是「点红点没多出窗口」而不是「窗口数一个都没变」：开始/停止录屏会弹提示条，
    # 它自己在两秒内消失，正好落在两次采样之间（实测采到 (2,1,2)，看着像红点把什么关掉了）。
    dot_inert, upper_works = n1 <= n0, n2 > n1

    time.sleep(0.8)
    ps(GUI, "key", "-Text", "esc"); time.sleep(0.3)      # 边角那一路可能把 Start/通知中心点开过，先把前台还回来
    ps(GUI, "key", "-Text", "esc"); time.sleep(0.3)
    invoke_menu(cx, cy, "rec-stop")
    t_stop = time.time()

    zoomed = None
    for _ in range(300):
        time.sleep(1.0)
        new = sorted(p for p in RECS.glob("录屏_*_缩放.mp4") if p not in before)
        if new:
            zoomed = new[-1]; break
    if zoomed is None:
        raise RuntimeError("等不到 _缩放.mp4，动态缩放这一路没出产物")
    master = Path(str(zoomed).replace("_缩放.mp4", ".mp4"))
    z = wait_final(zoomed)
    m = probe(master)
    j_sync, edges, swing = sync_anchor(master, z["fps"])
    vals = per_frame_psnr(zoomed, master, z["fps"], tag)
    moved = [v < PSNR_FLOOR for v in vals]
    windows = runs(moved, z["fps"])        # 逐帧标记是成片帧号，窗口换算必须用成片的帧率
    pan = [v for v, f in zip(vals, moved) if not f]
    motion = [v for v, f in zip(vals, moved) if f]
    return {"master": m, "zoomed": z, "windows": windows, "t_stop": t_stop, "log": log,
            "t0": round(t_sync - j_sync, 4), "sync_frame": j_sync, "sync_edges": edges,
            "sync_swing": swing, "master_path": str(master), "zoomed_path": str(zoomed),
            "filter": filter_for(master),
            "psnr_pan_median": round(statistics.median(pan), 2) if pan else None,
            "psnr_motion_median": round(statistics.median(motion), 2) if motion else None,
            "psnr_min": round(min(vals), 2), "psnr_sampled": len(vals),
            "dot_inert": dot_inert, "upper_works": upper_works, "windows_seen": (n0, n1, n2),
            "zoom_log": zoom_log_line(zoomed.name)}


def leads(run):
    """每个动作 → 所属放大窗口，量「窗口起点 − 动作时刻」。t0 取自开头的光标同步方波，
    所以这些秒数就是母带自己的时间轴，不再欠右键菜单和 ffmpeg 起进程那几秒。
    起点贴着 0 的那一窗标 clamped：提前量被画面的开头截断了，它证明不了一切，也就不能拿去算平均。

    相邻动作会被 zoom hold 合成同一个窗口（3.4B 的设计如此），所以只有**开那个窗的第一个动作**
    的起点差才是提前量；后面那些动作本就落在窗口中间，拿它们量会读出 −3.8 秒这种假数。
    """
    out = []
    for e in run["log"]:
        v = e["t"] - run["t0"]
        cand = [w for w in run["windows"] if w[0] <= v + 1.5 and w[1] >= v - 1.5]
        if cand:
            w = min(cand, key=lambda x: abs((x[0] + x[1]) / 2 - v))
            out.append({"label": e["label"], "video_t": round(v, 3), "window": [w[0], w[1]],
                        "start_offset": round(w[0] - v, 3), "clamped": w[0] < 0.05,
                        "starts_window": False})
    for w in {tuple(x["window"]) for x in out}:
        members = [x for x in out if tuple(x["window"]) == w]
        min(members, key=lambda x: x["video_t"])["starts_window"] = True
    return out


def openers(lst):
    """能拿去和提前量比的那些动作：每个窗口只有一个，且没被片头截断。"""
    return [x for x in lst if x["starts_window"] and not x["clamped"]]


def paired_delta(la, lb):
    """同一个动作在两遍里的「窗口起点 - 动作视频时间」之差。

    零点由方波钉死之后，单遍的绝对量已经能直接和 0.40 秒比；这一层留着是为了钉另一件事：
    设置里那个数确实一进一出地改了每个窗口，而不是整批一起漂移或某一处凑巧对上。
    所以逐动作各算一个，不看中位数。
    """
    by_a = {x["label"]: x for x in la}
    return [{"label": y["label"], "a": x["start_offset"], "b": y["start_offset"],
             "delta": round(y["start_offset"] - x["start_offset"], 3)}
            for y in openers(lb) for x in [by_a.get(y["label"])]
            if x and x["starts_window"] and not x["clamped"]]


def set_setting(**kw):
    s = json.loads(SETTINGS.read_text(encoding="utf-8"))
    s.update(kw)
    SETTINGS.write_text(json.dumps(s, ensure_ascii=False, indent=2), encoding="utf-8")
    return {k: s[k] for k in kw}


def restart_app():
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Stop-Process -Force"],
                   capture_output=True)
    time.sleep(1.5)
    subprocess.Popen([str(EXE)], cwd=str(EXE.parent))
    for _ in range(30):
        time.sleep(1.0)
        try:
            ball_windows()
            time.sleep(2.0)      # 窗口先出现、右键菜单随后才接好，紧接着就点必空
            return
        except Exception:
            pass
    raise RuntimeError("重启后等不到悬浮球")


def corners_mode(chk, evidence):
    """边角模式：2D、3D 各录一遍「四个屏幕角各点一下」，逐击量成片里那一角在不在画面里。

    为什么两档都要跑：透视挂在卡片/画面层上，收边带最宽处 70~86px，2D 里贴边可见的点，
    3D 里可能被同一条边带压到看不出来——只有把两档各自的产物都量一遍才敢说「3D 也不丢」。
    """
    for style in ("2d", "3d"):
        set_setting(recordingZoomStyle=style, recordingLeadSec=LEAD)
        restart_app()
        run = record_once(style, corners=True)
        rep = corner_report(run)
        print(f"[{style}] 放大窗 {run['windows']}  日志 {run['zoom_log']}")
        print(f"[{style}] 逐角实测 {json.dumps(rep, ensure_ascii=False)}")
        bad = [r for r in rep if r.get("ncc") is None or r.get("ncc", -1) < NCC_MIN
               or r.get("margin", -1) < CORNER_EDGE_MIN]
        chk(f"{style} 档四个屏幕角都进了画面（每击都能在成片对应角上找到母带那块内容，且离边线有余量）",
            len(rep) == 4 and not bad,
            json.dumps([{"c": r["corner"], "ncc": r.get("ncc"), "margin": r.get("margin"),
                         "zoom": r.get("zoom"), "why": r.get("reason")} for r in rep],
                       ensure_ascii=False))
        # 抽搐的产物侧读数交给 tools/tilt-smoothness.py：它直接对日志里那条 -vf 逐帧求值。
        evidence[style] = {"run": run, "corners": rep}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--single", action="store_true", help="只按当前设置录一遍，不做 lead 差分")
    ap.add_argument("--corners", action="store_true", help="边角取景验收：2D/3D 各点一遍四个屏幕角")
    args = ap.parse_args()
    OUT.mkdir(parents=True, exist_ok=True)
    checks = []

    def chk(name, ok, detail):
        checks.append({"name": name, "ok": bool(ok), "detail": detail})
        print(("PASS  " if ok else "FAIL  ") + name + "  ->  " + detail)

    original = SETTINGS.read_bytes()
    evidence = {}
    if args.corners:
        corners_mode(chk, evidence)
        SETTINGS.write_bytes(original)
        restart_app()
        json.dump({"evidence": {k: {"corners": v["corners"]} for k, v in evidence.items()},
                   "checks": checks},
                  open(OUT / "result-corners.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
        bad = [c["name"] for c in checks if not c["ok"]]
        print("结论:", "全部通过" if not bad else "未通过：" + "、".join(bad))
        return 0 if not bad else 1
    restart_app()
    a = record_once("a")
    la = leads(a)
    print(f"[A] 母带 {a['master']}  成片 {a['zoomed']}")
    print(f"[A] 零点 t0={a['t0']}（方波第 {a['sync_frame']} 帧，{a['sync_edges']} 次进入，摆幅 {a['sync_swing']}）")
    print(f"[A] 放大窗 {a['windows']}")
    print(f"[A] 逐动作提前量 {json.dumps(la, ensure_ascii=False)}")
    print(f"[A] 日志 {a['zoom_log']}")

    chk("片头的光标方波真的进了母带（时间零点有实证，不是由时长反推）",
        a["sync_edges"] >= 3 and a["sync_swing"] >= 1.5,
        f"{a['sync_edges']} 次进入取样框，24x24 亮度摆幅 {a['sync_swing']}")
    chk("母带 60 帧", abs(a["master"]["fps"] - 60) < 1, f"r_frame_rate={a['master']['fps']}")
    # 母带是准 VFR（gdigrab 会丢帧），所以「帧数 = 时长×帧率」在母带身上不成立，也不该成立：
    # 要守住的是成片被链头 fps= 补回定帧率，于是成片时长 = 母带时长、成片帧数 = 时长×帧率。
    chk("成片时长 = 母带时长（丢帧被链头 fps= 补回来，没把片子压短）",
        abs(a["zoomed"]["duration"] - a["master"]["duration"]) < 0.1,
        f"{a['zoomed']['duration']}s vs {a['master']['duration']}s"
        f"（母带实到 {round(a['master']['frames'] / a['master']['duration'], 1)}fps）")
    chk("成片是定帧率 60", abs(a["zoomed"]["fps"] - 60) < 1 and
        abs(a["zoomed"]["frames"] - a["zoomed"]["duration"] * a["zoomed"]["fps"]) <= 2,
        f"{a['zoomed']['frames']} 帧 / {a['zoomed']['duration']}s @ {a['zoomed']['fps']}fps")
    chk("PSNR 逐帧覆盖了整条成片", a["psnr_sampled"] == a["zoomed"]["frames"],
        f"{a['psnr_sampled']} 帧 vs 成片 {a['zoomed']['frames']} 帧")
    chk("全景段成片与母带几乎一致（镜头没动时不该重绘出差别）",
        a["psnr_pan_median"] is not None and a["psnr_pan_median"] >= PAN_SNR_MIN,
        f"全景中位 {a['psnr_pan_median']}dB，最低 {a['psnr_min']}dB")
    chk("录制中点红点不会误触（红点只是指示灯）", a["dot_inert"], f"窗口数 {a['windows_seen']}")
    chk("点上半部照常弹指令框（语音那条路没被挡住）", a["upper_works"], "")
    chk("四个动作都放大过", len(la) >= 4, f"{[x['label'] for x in la]}")
    chk("App 日志按新格式报出档位", any(k in a["zoom_log"] for k in ("2D", "3D"))
        and f"提前 {LEAD:g}s" in a["zoom_log"],
        a["zoom_log"][-90:] if a["zoom_log"] else "没等到日志行")
    # 透视节点数按档位分岔：--single 只跑当前设置那一档，硬套 2D 判据等于永远红。
    if "3D" in a["zoom_log"]:
        chk("3D 档挂 1~3 条 perspective", 1 <= a["filter"].count("perspective=") <= 3,
            f"{a['filter'].count('perspective=')} 条")
    else:
        chk("2D 档的滤镜链里一个 perspective 都没有", "perspective" not in a["filter"],
            f"滤镜 {len(a['filter'])} 字符")
    # 提前量现在是绝对量：零点由方波钉死，所以「窗口起点 − 动作时刻」就是 −LEAD 本身，
    # 不必再靠第二遍差分去抵消锚点误差（差分仍然留着，它把「设置里那个数真的起作用」钉得更死）。
    unclamped = openers(la)
    chk(f"镜头比动作早动，早的量就是设置里的 {LEAD:g} 秒",
        len(unclamped) >= 2 and all(abs(x["start_offset"] + LEAD) <= 0.15 for x in unclamped),
        json.dumps(unclamped, ensure_ascii=False))
    evidence["A"] = {"run": a, "leads": la}

    if not args.single:
        set_setting(recordingLeadSec=0)                # 同一条链，只把提前量归零
        restart_app()
        b = record_once("b")
        lb = leads(b)
        print(f"[B] 零点 t0={b['t0']}  放大窗 {b['windows']}")
        print(f"[B] lead=0 时逐动作 {json.dumps(lb, ensure_ascii=False)}")
        print(f"[B] 日志 {b['zoom_log']}")
        ub = openers(lb)
        chk("把提前量归零，镜头就真的卡在动作那一刻才动（±0.15 秒）",
            len(ub) >= 2 and all(abs(x["start_offset"]) <= 0.15 for x in ub),
            json.dumps(ub, ensure_ascii=False))
        # 逐动作各算一个差：光看中位数对还不够，要每个窗口都正好差 LEAD 秒
        pd = paired_delta(la, lb)
        chk(f"每一个放大窗都各自早了 {LEAD:g} 秒（不是某一处凑巧对上）",
            len(pd) >= 2 and all(abs(x["delta"] - LEAD) <= 0.15 for x in pd),
            json.dumps(pd, ensure_ascii=False))
        evidence["B"] = {"run": b, "leads": lb,
                         "leadDelta": [x["delta"] for x in pd]}

        set_setting(recordingLeadSec=LEAD, recordingZoomStyle="3d")
        restart_app()
        c = record_once("c")
        print(f"[C] 3D 档放大窗 {c['windows']}")
        print(f"[C] 日志 {c['zoom_log']}")
        len_c = re.search(r"滤镜 (\d+) 字符", c["zoom_log"])
        len_a = re.search(r"滤镜 (\d+) 字符", a["zoom_log"])
        tilt = tilt_windows(c["filter"])
        chk("3D 档走到了滤镜链（日志标 3D，链上真有 perspective，且比 2D 那条更长）",
            "3D" in c["zoom_log"] and len_c and len_a and int(len_c.group(1)) > int(len_a.group(1))
            and len(tilt) >= 2,
            f"2D {len_a.group(1) if len_a else '?'} 字符 → 3D {len_c.group(1) if len_c else '?'} 字符，"
            f"形变段 {tilt}")
        # 双胞胎对照：同一母带、同一条链、只摘掉 perspective 再渲一遍，逐帧 PSNR 差出来的就是它。
        # 跨路比 2D/3D 的移动段中位数不算数——两遍镜头停在不同画面上，比的是内容不是滤镜。
        _, twin = twin_render(c)
        tv = psnr_pair(c["zoomed_path"], str(twin), "twin")
        inside = [(i / c["zoomed"]["fps"], v) for i, v in enumerate(tv)
                  if any(x[0] - 0.05 <= i / c["zoomed"]["fps"] <= x[1] + 0.05 for x in tilt)]
        outside = [v for i, v in enumerate(tv)
                   if not any(x[0] - 0.05 <= i / c["zoomed"]["fps"] <= x[1] + 0.05 for x in tilt)]
        moved = [v for _, v in inside if v < TWIN_RESHAPED]
        worst_out = max(outside) if outside else None
        chk("3D 的形变恰好只落在镜头移动的那几段（段外两版逐帧一样，段内被压歪）",
            tilt and outside and len(inside) >= 0.5 * sum(x[1] - x[0] for x in tilt) * c["zoomed"]["fps"]
            and worst_out >= TWIN_NOISE and len(moved) >= 10,
            f"段外最高 {db(worst_out)}dB，段内 {len(moved)}/{len(inside)} 帧低于 {TWIN_RESHAPED:g}dB，"
            f"段内最低 {db(min(v for _, v in inside))}dB")
        evidence["C"] = {"run": c, "filterLen2D": len_a.group(1) if len_a else None,
                         "filterLen3D": len_c.group(1) if len_c else None,
                         "tiltWindows": tilt, "twin": str(twin),
                         "twinMaxOutside": min(worst_out, 999.0), "twinFramesInside": len(inside),
                         "twinFramesReshaped": len(moved)}

    SETTINGS.write_bytes(original)                    # 设置回到验收前，别把用户的档位留在实验状态
    restart_app()

    json.dump({"evidence": evidence, "checks": checks},
              open(OUT / "result.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("wrote", OUT / "result.json")
    bad = [c["name"] for c in checks if not c["ok"]]
    print("结论:", "全部通过" if not bad else "未通过：" + "、".join(bad))
    return 0 if not bad else 1


if __name__ == "__main__":
    sys.exit(main())
