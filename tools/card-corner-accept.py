"""装机验收：窗口取景（带背景边框那一档）录屏时，点窗口的四个角，成片里到底有没有那一下。

为什么必须验这一档：用户报的「点边角完全录不到、放的其实是屏幕偏中间的画面」正是这一路。
窗口内容被贴在 1920x1080 画布中央的一张卡片上，镜头在画布上走；旧版的取景框被夹在卡片内容
矩形里，低倍率下合法区间直接反向（x[193,127]），于是夹子把镜头钉在卡片左上角——点右下角时
画布上放的是卡片中间。全屏那一档没有这圈夹子，所以只在窗口档翻车。

判据全部落在真产物上，不读滤镜串、不读代码：
  · 目标窗口由本脚本自己开（tools/corner-target.py，四角画高对比色块），所以四角在哪、色块在哪是已知的；
  · 时间零点不再自己打光标方波——母带里压根没有光标像素（#141 根因）。改成吃 App 自己贴进成片的
    品牌橙高亮环：它第几帧亮起来就是第几秒点了一下，判据和时钟是同一个信号，两条时间轴对齐的活儿没有了；
  · 每一击取母带帧，把母带那一角的内容按一串倍率放大，钉在成片的高亮环心底下算归一化互相关
    （环峰值前后各 ±0.2 秒的成片帧都试，取最高的那个）；
  · 「钉得住」（NCC ≥ NCC_MIN）只是必要条件——整片纯色的角在哪儿都能钉出 0.6。所以同一批帧上把锚点
    朝画布中心挪 DECOY 再钉一次，真位置必须明显赢过假位置（gain ≥ DEC_MIN），否则这条判据是空的。
    上一版是反过来做的：先满画面自由搜内容、再拿环心去对，结果纯色角到处都能凑出 0.8 的假峰
    （2d/br 被带到 (712,1048)），而 3D 档环真的跟着透视翻了、相似配准不会翻，四个角全被误判。
    用户问的是「环有没有套在点的那一块上」，那就直接问这个。
    老版本这里要么相关值崩了（那块内容压根不在画里），要么环压根不在那一角。
  · 每一击另存 crop-<角>-<档>.png，数字之外再目检一次。

用法（装机版已装、桌面 1920x1080）：
    python tools/card-corner-accept.py            # 2D + 3D 各录一遍
    python tools/card-corner-accept.py 3d         # 只跑一档
产物：.pack/card-corner/{result.json, master-*, film-*, crop-*}
"""
import ctypes
import ctypes.wintypes as wt
import json
import os
import subprocess
import sys
import time
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / ".pack" / "card-corner"
FF = ROOT / ".pack" / "engines" / "ffmpeg" / "ffmpeg.exe"
FP = ROOT / ".pack" / "engines" / "ffmpeg" / "ffprobe.exe"
RECS = Path.home() / "Videos" / "QiangAssistant"
EXE = Path.home() / "AppData/Local/Programs/QiangAssistant/QiangAssistant.exe"
SETTINGS = Path.home() / "AppData/Roaming/QiangAssistant/settings.json"
LOGS = Path.home() / "AppData/Local/QiangAssistant/logs"
# 装机版真正跑过的 -vf 落盘处（App 只认这个环境变量，而 App 由本脚本重启，继承得到）：
# 边角判据本身不吃它，但同一趟录出来的 3D 链要交给 tools/tilt-smoothness.py 逐帧求值。
VF_DIR = Path.home() / "AppData/Local/QiangAssistant/vf-dump"
os.environ["QIANG_DUMP_VF"] = str(VF_DIR)
if (VF_DIR / "vf.log").exists():
    (VF_DIR / "vf.log").unlink()
UIA = str(ROOT / "tools" / "uia.ps1")
BALL = str(ROOT / "tools" / "ball.ps1")
GUI = str(ROOT / "tools" / "gui.ps1")

u = ctypes.windll.user32
u.GetWindowRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
u.GetClientRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
u.ClientToScreen.argtypes = [wt.HWND, ctypes.POINTER(wt.POINT)]
u.SetForegroundWindow.argtypes = [wt.HWND]
TARGET_TITLE = "小秘边角验收靶子"
BALL_TITLE = "强哥小秘"        # 悬浮球那个窗的标题（App 其它窗都带「 · xxx」后缀）

# 目标窗口的矩形：偶数宽高（#105 踩过奇数尺寸让窗口档开不起来），离任务栏留出余量
WIN = (300, 150, 1300, 800)
INSET = 14                 # 角上内缩量：真的 0,0 在窗口边框外，拾取层不会把它算进录制区域
STRIPE = 30                # 搜索用的帧率：两侧都过 fps=30，帧号和视频时间同一把尺
RES = 0.5                  # 搜索在半分辨率上做：母带 661x400、成片 960x540，倍率算起来才一致
SEARCH_HALF = 0.20         # 点击时刻前后各搜多久（零点已钉到 1 帧内，这里只是留余量）
PATCH = 100                # 取样块边长（半分辨率母带像素 = 真 200）：含住角上的边框/标题栏结构才有可对齐的细节
# 母带 → 成片的总倍率：卡片 1.16 倍 × 镜头 1~2.6 倍
S_GRID = [round(1.16 + 0.12 * i, 3) for i in range(17)]
NCC_MIN = 0.45             # 低于它 = 环底下压根不是这块内容
# 「钉得住」必须钉得比旁边钉得住：把锚点朝画布中心挪这么多再钉一次，真位置要明显赢。
# 没有这一条，整片纯色的角在哪儿都能算出 0.6 的相关值，判据就成了自证。
DECOY = 260
DEC_MIN = 0.12
# 锚点周围的搜索半径（标称 1920 尺像素，负/正两边各两档）：环心是拟出来的圆心，光标用的是箭头热点，
# 两者天生差十几到几十像素；钉死在环心会把内容很少的角压出假阴性。
PIN_RANGE = (-40.0, -20.0, 0.0, 20.0, 40.0)
# 高通半径（成片半分辨率像素）：比它粗的结构算「背景」被减掉，只剩边框线和字的边缘参与比对。
HP_R = 12


def ps(script, *args):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, *args],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    return (r.stdout or "").strip()


def move(x, y):
    """SetCursorPos 是异步的：不确认光标到位就按下，那一下会落在上一处坐标上（plan-accept 踩过）。"""
    for _ in range(20):
        u.SetCursorPos(int(x), int(y))
        time.sleep(0.04)
        p = wt.POINT()
        u.GetCursorPos(ctypes.byref(p))
        if abs(p.x - x) <= 2 and abs(p.y - y) <= 2:
            return True
    return False


def click(x, y, right=False):
    move(x, y)
    time.sleep(0.06)
    dn, up = (0x0008, 0x0010) if right else (0x0002, 0x0004)
    u.mouse_event(dn, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.06)
    u.mouse_event(up, 0, 0, 0, ctypes.c_void_p(0))


def run_ff(args):
    return subprocess.run([str(FF), "-hide_banner", "-loglevel", "error", "-y", *args],
                          capture_output=True, text=True, cwd=str(OUT))


def probe(path):
    out = subprocess.run([str(FP), "-v", "error", "-select_streams", "v:0", "-show_entries",
                          "stream=r_frame_rate,nb_frames,width,height", "-of", "default=nw=1:nk=0",
                          str(path)], capture_output=True, text=True).stdout
    kv = dict(l.split("=", 1) for l in out.splitlines() if "=" in l)
    n, d = kv["r_frame_rate"].split("/")
    return {"fps": round(float(n) / float(d), 3), "frames": int(kv["nb_frames"]),
            "w": int(kv["width"]), "h": int(kv["height"])}


def ball_center():
    """小球位置按标题找。以前吃的是 ball.ps1 的「本进程最小的可见窗口」，而录制前那一下会先弹
    「开始录屏…」进度气泡（91x45，比 80x80 的小球还小），于是气泡被当成了小球：右键点在气泡上，
    菜单根本不弹，整趟验收判成「停不下来」——build 20 就是这么翻的两次。
    """
    h = find_hwnd(BALL_TITLE)
    r = wt.RECT()
    if not h or not u.GetWindowRect(h, ctypes.byref(r)):
        raise RuntimeError(f"找不到悬浮球窗口（{BALL_TITLE}）")
    return (r.left + r.right) // 2, (r.top + r.bottom) // 2


def rect_of(name, within=None):
    a = [UIA, "find", "-Name", name]
    if within:
        a += ["-Within", within]
    parts = ps(*a).split(",")
    return tuple(int(v) for v in parts) if len(parts) == 4 else None


def wait_output(before, timeout=420):
    """等 App 写出新的成片。窗口档写的是 `_成片.mp4`，全屏/区域档才是 `_缩放.mp4`，两种都认。
    编码一开始文件就被创建，faststart 又让 ffprobe 中途就能列出流，
    所以要等「大小连续不变 + 字段齐」才算写完。
    """
    last, stable, picked = -1, 0, None
    for _ in range(timeout):
        time.sleep(1.0)
        new = sorted(p for p in RECS.glob("录屏_*.mp4") if p not in before and not p.stem.endswith("_母带"))
        cand = [p for p in new if p.stem.endswith(("_缩放", "_成片"))]
        size = cand[0].stat().st_size if cand else -1
        stable = stable + 1 if (size == last and size > 0) else 0
        last = size
        if stable >= 2 and cand:
            picked = cand[0]
            try:
                return picked, probe(picked)
            except Exception:
                stable = 0
    raise RuntimeError("等不到成片产物（_缩放/_成片 都没写出来）")


# ---------------------------------------------------------------- 高亮环就是时间标记

HALO_W, HALO_H = 480, 270   # 扫描尺：46px 半径的环在这把尺上还有 ~11px，够分出它落在哪个格子
CELL = 30                   # 逐帧橙分布按 30x30 的格子统计（16x9 格）
EXCESS_MIN = 40             # 一帧里比基线多出这么多品牌橙像素 = 环正亮着
RUN_MIN = 6                 # 连续帧数下限：0.55 秒的门在 30fps 下是 17 帧，留一半余量


def qiang_cells(film):
    """全片逐帧的品牌橙格子计数，形状 (帧数, 9, 16)。一次管道流式读完，不落 PNG。

    判据用颜色而不是几何：#FF963C 是品牌橙，成片里只有点击高亮环用它（靶子四角那几个色块
    专门避开过它，见 corner-target.py）。
    """
    p = subprocess.Popen([str(FF), "-hide_banner", "-loglevel", "error", "-i", str(film),
                          "-vf", f"fps={STRIPE},scale={HALO_W}:{HALO_H},format=rgb24",
                          "-f", "rawvideo", "-"], stdout=subprocess.PIPE, cwd=str(OUT))
    step, out = HALO_W * HALO_H * 3, []
    while True:
        buf = p.stdout.read(step)
        if len(buf) < step:
            break
        a = np.frombuffer(buf, np.uint8).reshape(HALO_H, HALO_W, 3).astype(np.int16)
        r, g, b = a[..., 0], a[..., 1], a[..., 2]
        m = (r > 140) & (r - g > 50) & (r - g < 170) & (g - b > 40) & (g - b < 150)
        out.append(m.reshape(HALO_H // CELL, CELL, HALO_W // CELL, CELL).sum(axis=(1, 3)))
    p.stdout.close()
    p.wait()
    if not out:
        raise RuntimeError("成片一帧都没读到")
    return np.stack(out).astype(np.float32)


def halo_runs(film):
    """把逐帧橙格子里「比基线多出来的一部分」串成一段一段 = 一次点击一个高亮环。

    为什么不再打光标方波：母带里压根没有光标（#141 的根因，gdigrab 在这一台机器上一个光标
    像素都拍不到），方波量不到东西。现在反过来——环是 App 自己贴进成片的，它在第几帧亮起来
    就是第几秒点了一下，判据和时钟是同一个东西，两条独立时间轴对齐的活儿整个没有了。
    基线取每格的中位数：悬浮球那种常驻的橙会被减掉，一闪一闪的环不会。
    """
    cells = qiang_cells(film)
    ex = np.maximum(cells - np.median(cells, axis=0), 0)
    hot = ex.sum(axis=(1, 2))
    on = hot >= EXCESS_MIN
    runs, i = [], 0
    while i < len(on):
        if not on[i]:
            i += 1
            continue
        j = i
        while j + 1 < len(on) and on[j + 1]:
            j += 1
        if j - i + 1 >= RUN_MIN:
            k = i + int(np.argmax(hot[i:j + 1]))
            cy, cx = np.unravel_index(int(np.argmax(ex[k])), ex[k].shape)
            runs.append({"from": round(i / STRIPE, 3), "to": round(j / STRIPE, 3), "n": j - i + 1,
                         "peak": k, "t": round(k / STRIPE, 3), "peak_px": int(hot[k]),
                         "cell": [int(cx * CELL + CELL / 2), int(cy * CELL + CELL / 2)]})
        i = j + 1
    return runs


def halo_center(film, run, width):
    """峰值帧在原分辨率上的环心与半径：格子只给个大概位置（扫描尺上 ±15px），圆要拟合才准。

    窗口开到 1.6 格见方：环贴在运镜之前，会被镜头放大到 1.05~MaxZoom 倍，再叠上格子本身的定位
    误差，只框一格会把环裁掉。窗口宽了会混进常驻的品牌橙（悬浮球），所以先用外接框定出外沿半径，
    只留落在外沿一半以外的像素——实心盘的像素半径从 0 连续铺到边缘，绝大多数被这一步筛掉，
    细环的像素全在边缘上，一个不剩。
    半径顺带量「有没有被卡片圆角削掉一角」：整圈都在画面里时拟合出来是个正圆，
    被削就只剩一段弧，圆心会被拽向画面中心（实渲核对里量到过 +6.6px 的偏移）。
    """
    png = OUT / f"halo-{Path(str(film)).stem}-{run['peak']}.png"
    run_ff(["-ss", f"{run['t']:.3f}", "-i", str(film), "-frames:v", "1", str(png)])
    if not png.exists():
        return None
    a = np.asarray(Image.open(png).convert("RGB"), dtype=np.int16)
    r, g, b = a[..., 0], a[..., 1], a[..., 2]
    m = (r > 140) & (r - g > 50) & (r - g < 170) & (g - b > 40) & (g - b < 150)
    box = width / HALO_W
    x0, y0 = int(run["cell"][0] * box), int(run["cell"][1] * box)
    half = int(CELL * 1.6 * box)
    win = np.zeros_like(m)
    win[max(0, y0 - half):y0 + half, max(0, x0 - half):x0 + half] = True
    ys, xs = np.nonzero(m & win)
    if len(xs) < 40:
        return {"px": int(len(xs)), "ok": False}
    bx, by = (int(xs.min()) + int(xs.max())) / 2.0, (int(ys.min()) + int(ys.max())) / 2.0
    d = np.hypot(xs - bx, ys - by)
    band = d > 0.55 * np.percentile(d, 90)
    xs, ys = xs[band].astype(np.float64), ys[band].astype(np.float64)
    if len(xs) < 40:
        return {"px": int(band.sum()), "ok": False}
    A = np.stack([xs, ys, np.ones(len(xs))], 1)
    c = np.linalg.lstsq(A, xs ** 2 + ys ** 2, rcond=None)[0]
    cx, cy = c[0] / 2, c[1] / 2
    return {"px": int(len(xs)), "ok": True, "at": [round(float(cx), 1), round(float(cy), 1)],
            "r": round(float(np.sqrt(c[2] + cx * cx + cy * cy)), 1),
            "edge": round(float(min(cx, cy, a.shape[1] - cx, a.shape[0] - cy)), 1)}


# ---------------------------------------------------------------- 像素比对

def frames(video, lo, hi, name, w):
    """取 [lo,hi] 秒的帧（灰度、宽 w），返回 {帧号: 数组}。帧号按 fps=30 这把尺数。"""
    a, b = int(lo * STRIPE), int(hi * STRIPE)
    pat = OUT / f"{name}-%05d.png"
    for p in OUT.glob(f"{name}-*.png"):
        p.unlink()
    r = run_ff(["-i", str(video), "-vf", f"fps={STRIPE},select='between(n\\,{a}\\,{b})',"
                f"scale={w}:-2,format=gray", str(pat)])
    got = sorted(OUT.glob(f"{name}-*.png"))
    if not got:
        raise RuntimeError(f"{Path(str(video)).name} 的 {lo}~{hi}s 没导出帧：{r.stderr[-200:]}")
    return {a + i: np.asarray(Image.open(p).convert("L"), dtype=np.float32) for i, p in enumerate(got)}


def client_box(video, sec, width, name):
    """在母带某一帧里按靶子四角的高对比色块定位客户区，返回这一幅图上的 (x, y, w, h)。

    为什么不用几何公式推：母带到底从窗口矩形还是从客户区起裁、外圈留多少阴影，是 App 内部
    决定的，日志只记「窗口 1322x800」这种尺寸、不记 -offset_x，硬推边距一次错一次（按窗口矩形
    推甚至会推出负的上下边距）。色块就贴在客户区四个角上，按彩度阈值一找就是准的。
    """
    png = OUT / f"{name}.png"
    run_ff(["-ss", f"{sec:.3f}", "-i", str(video), "-frames:v", "1",
            "-vf", f"scale={width}:-2", str(png)])
    if not png.exists():
        raise RuntimeError("母带零点帧没导出来，客户区定不了位")
    a = np.asarray(Image.open(png).convert("RGB"), dtype=np.int16)
    mask = (a.max(axis=2) - a.min(axis=2)) > 40          # 靶子是白底黑字，只有四角色块有彩度
    keep_c = mask.sum(axis=0) >= 20                       # 色块半分辨率下 75px 宽，光标那种小东西滤掉
    keep_r = mask.sum(axis=1) >= 20
    xs, ys = np.where(keep_c)[0], np.where(keep_r)[0]
    if len(xs) < 2 or len(ys) < 2:
        raise RuntimeError("母带帧里没找到靶子的四角色块")
    return int(xs[0]), int(ys[0]), int(xs[-1] - xs[0] + 1), int(ys[-1] - ys[0] + 1)


def corner_patch(win_lo, corner, size=PATCH):
    """从「裁到窗口内容的母带帧」（半分辨率）的某个角上取一块。

    必须先裁到窗口内容：母带是屏幕裁剪，四角外还有一圈桌面，而成片里那一圈被卡片自己的阴影和
    背景替掉了，拿母带角上的桌面去找对应内容只会得到假阴性。
    """
    h, w = win_lo.shape
    size = min(size, h, w)
    return {"tl": win_lo[0:size, 0:size],
            "tr": win_lo[0:size, w - size:w],
            "bl": win_lo[h - size:h, 0:size],
            "br": win_lo[h - size:h, w - size:w]}[corner]


def measure_one(win_lo, film_frames, corner, off, anchor):
    """一角的判定：把母带那一角的色块钉在「高亮环的环心」上，看钉得住钉不住。

    off 是点击点在取样块内部的偏移（半分辨率母带像素）；anchor 是环心在标称 1920x1080 尺上的坐标。

    为什么不再满画面搜：角上那一大块几乎纯色（右下整片紫、只有两个字），在整幅画面里到处都能凑出
    0.8 的相关值——装机验收实测 2d/br 被这种假峰带到 (712,1048)、倍率还挑了个错的 1.88，而目检图
    证明那个角明明就压在环底下。自由搜索回答的是「这块内容在不在画面里」，可用户问的是「环有没有
    套在点的那一块上」，后者才是「点边角录不到」这桩的真判据。
    环心是 App 自己贴出来的标记，内容钉在它底下比，两边都只吃像素，不需要相信镜头参数。
    光有「钉得住」还不够（纯色块在哪儿都钉得住）：同一幅帧上把锚点朝画布中心挪 DECOY 再钉一次，
    真位置必须明显赢过假位置，否则这条判据就是空的。
    比的是「减去局部均值之后的高通残差」而不是灰度本身：右下角整片紫、只有两个字，拿原始灰度算相关
    时那一大片纯色把分子分母都撑起来了，随便挪到同一块紫上都能凑出 0.5 以上——真位置和假位置的差
    被背景吃掉。残差里只剩边框线和字的边缘，纯色背景贡献 0，钉错地方就配不出这些边。
    """
    patch = corner_patch(win_lo, corner)
    if patch.std() < 4.0:                       # 角上一片纯色（空白文档）时换大块，直到有结构
        patch = corner_patch(win_lo, corner, 180)

    temps = {s: resized(patch, s) for s in S_GRID}
    blur = {n: box_blur(fr, HP_R) for n, fr in film_frames.items()}   # 每幅帧只模糊一次

    def pin(dx, dy):
        best = (-1.0, None)
        at = (anchor[0] + dx, anchor[1] + dy)
        for n, fr in film_frames.items():        # 停留窗里镜头几乎不动，取相关最高的那一帧
            bg = blur[n]
            for s, t in temps.items():           # 模板只跟倍率有关，先按倍率算好一遍
                ncc = pin_ncc(fr, bg, t, s, at, off)
                if ncc > best[0]:
                    best = (ncc, s)
        return best

    def best_around(shift):
        """锚点朝画布中心方向挪 shift 之后，在环心周围 ±PIN_RANGE 里钉一圈取最高。

        为什么要挪一圈：环心是拟出来的圆心，箭头用的是热点，两者本来就差十几个像素；钉死在环心上
        会把「结构只有两个字」的右下角压到 0.43，而目检图里那个角明明就压在环底下。
        """
        cands = [pin(shift + dx, dy) + (dx * dx + dy * dy,)
                 for dy in PIN_RANGE for dx in PIN_RANGE]
        return max((c for c in cands if c[1] is not None),
                   key=lambda c: (c[0], -c[2]), default=(-1.0, None, 0.0))

    ncc, s, _ = best_around(0.0)
    decoy, _, _ = best_around(-DECOY if anchor[0] > 960 else DECOY)
    if s is None:
        return {"corner": corner, "ncc": -1.0, "ok": False}
    x, y = anchor
    return {"corner": corner, "ncc": round(ncc, 3), "scale": s,
            "at_film": [round(x, 1), round(y, 1)],
            "edge": round(min(x, 1920 - x, y, 1080 - y), 1),
            "decoy": round(decoy, 3), "gain": round(ncc - decoy, 3),
            "ok": ncc >= NCC_MIN and (ncc - decoy) >= DEC_MIN}


def resized(patch, scale):
    """取样块按倍率放大后的高通残差模板（和它在帧里要占的窗口尺寸）。"""
    th, tw = int(round(patch.shape[0] * scale)), int(round(patch.shape[1] * scale))
    if th < 16 or tw < 16:
        return None
    t = np.asarray(Image.fromarray(patch.astype(np.uint8)).resize((tw, th), Image.LANCZOS),
                   dtype=np.float32)
    return (t - box_blur(t, HP_R), th, tw) if t.std() >= 4.0 else None


def box_blur(a, r):
    """可分离箱式模糊（边缘复制）。用来把画面拆成「局部背景 + 结构残差」两半。"""
    for ax in (0, 1):
        n = a.shape[ax]
        c = np.concatenate([np.zeros_like(np.take(a, [0], axis=ax)), np.cumsum(a, axis=ax)], axis=ax)
        hi = np.clip(np.arange(n) + r + 1, 0, n)
        lo = np.clip(np.arange(n) - r, 0, n)
        shape = [1, 1]
        shape[ax] = n
        a = (np.take(c, hi, axis=ax) - np.take(c, lo, axis=ax)) / (hi - lo).reshape(shape)
    return a


def pin_ncc(frame, bg, t, scale, at, off):
    """把放大好的残差模板让块内偏移 off 那个点落在成片帧的 at 处，算这一窗口残差的归一化相关。

    帧和取样块都是各自画面的半分辨率，所以 scale 就是母带→成片的总倍率；at 在标称 1920 尺上。
    bg 是这幅帧预先模糊好的同尺寸图，窗口减它就得到只剩线条和字边的高通残差。
    """
    if t is None:
        return -1.0
    tem, th, tw = t
    H, W = frame.shape
    x = int(round(at[0] * W / 1920.0 - off[0] * scale))
    y = int(round(at[1] * H / 1080.0 - off[1] * scale))
    if x < 0 or y < 0 or x + tw > W or y + th > H:
        return -1.0
    w = (frame - bg)[y:y + th, x:x + tw]
    if w.std() < 0.5:
        return -1.0
    tc, wc = tem - tem.mean(), w - w.mean()
    return float((tc * wc).sum() / (np.sqrt((tc * tc).sum() * (wc * wc).sum()) + 1e-9))


def crop_shots(master, film, corner, n, tag):
    """目检图：母带整帧 + 成片同一时刻整帧，人眼看一遍比只看数字可靠。"""
    sec = n / STRIPE
    out = []
    for src, name in ((film, f"crop-{corner}-{tag}-film"), (master, f"crop-{corner}-{tag}-master")):
        p = OUT / f"{name}.png"
        run_ff(["-ss", f"{sec:.3f}", "-i", str(src), "-frames:v", "1", str(p)])
        out.append(str(p))
    return out


# ---------------------------------------------------------------- 驱动 App

def find_hwnd(title):
    """按标题找顶层窗口。别按 pid 找：商店版别名的进程对不上，而且回调要传实例而不是类型。"""
    found = []
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)

    def each(h, lp):
        buf = ctypes.create_unicode_buffer(256)
        u.GetWindowTextW(h, buf, 256)
        if buf.value == title and u.IsWindowVisible(h):
            found.append(h)
        return True
    u.EnumWindows(cb(each), 0)
    return found[0] if found else 0


def rects(hwnd):
    r, c, p = wt.RECT(), wt.RECT(), wt.POINT(0, 0)
    u.GetWindowRect(hwnd, ctypes.byref(r))
    u.GetClientRect(hwnd, ctypes.byref(c))
    u.ClientToScreen(hwnd, ctypes.byref(p))
    return {"win": (r.left, r.top, r.right - r.left, r.bottom - r.top),
            "client": (p.x, p.y, c.right, c.bottom)}


def clear_overlay(box):
    """把压在靶子上、又不属于靶子的 App 自己的窗口挪出取景区（挪走，不关）。

    为什么必须挪：判据吃的时钟是「成片里的品牌橙高亮环」，而 App 的录屏提示卡上那颗「打开文件」
    按钮用的就是同一个品牌橙。上一趟 3D 档这张卡一直盖在靶子右上角（画布 x1586-1640, y235-247），
    于是多出三段假环、间距 0.6/3.17/3.0 对不上 2.9 秒，配对判据直接崩——判据行为是对的（宁可报错
    也不瞎配），但这一趟什么都没量到。挪走而不是关掉：关掉会连带丢掉 App 那条录屏记录，而且这是
    别人的窗口，destructive 的活儿不该验收脚本顺手做。

    认「哪些窗是 App 的」按 **进程 id**，不按标题：那两张卡（开始时的提示、结束后的「打开文件」）
    标题是空的，只有悬浮球带「强哥小秘」四个字——按标题筛会一个都漏掉（装机复验时截图里那张卡还在）。
    所以拿悬浮球那个窗的 pid 当 App 的 pid。悬浮球本身在靶子外，天然不会被矩形相交判据命中。
    """
    bx, by, bw, bh = box
    tgt, ball = find_hwnd(TARGET_TITLE), find_hwnd(BALL_TITLE)
    pid = wt.DWORD()
    u.GetWindowThreadProcessId(ball, ctypes.byref(pid))
    if not pid.value:
        return []
    moved = []
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)

    def each(h, lp):
        if h == tgt or h == ball or not u.IsWindowVisible(h):
            return True
        other = wt.DWORD()
        u.GetWindowThreadProcessId(h, ctypes.byref(other))
        if other.value != pid.value:
            return True
        r = wt.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        if r.right <= bx or r.bottom <= by or r.left >= bx + bw or r.top >= by + bh:
            return True
        b = ctypes.create_unicode_buffer(256)
        u.GetWindowTextW(h, b, 256)
        u.SetWindowPos(h, 0, -2000, -2000, 0, 0, 0x0001 | 0x0004)   # NOSIZE | NOZORDER
        moved.append((b.value or "<无标题>", (r.left, r.top, r.right - r.left, r.bottom - r.top)))
        return True
    u.EnumWindows(cb(each), 0)
    return moved


u.WindowFromPoint.argtypes = [wt.POINT]
u.GetAncestor.argtypes = [wt.HWND, ctypes.c_uint]


def top_owner(x, y):
    """这一点真的落在哪个顶层窗上（子窗向上归到根）。"""
    h = u.WindowFromPoint(wt.POINT(x, y))
    return u.GetAncestor(h, 2) if h else None       # GA_ROOT


def win_title(hwnd):
    b = ctypes.create_unicode_buffer(256)
    u.GetWindowTextW(hwnd, b, 256)
    return b.value or "<无标题>"


def exe_name(pid):
    """pid → 进程名，只为日志可读（拿不到就回 '?'，判据不吃它）。"""
    k = ctypes.windll.kernel32
    h = k.OpenProcess(0x1000, False, pid)        # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return "?"
    try:
        b = ctypes.create_unicode_buffer(260)
        n = wt.DWORD(260)
        if not k.QueryFullProcessImageNameW(h, 0, b, ctypes.byref(n)):
            return "?"
        return os.path.basename(b.value)
    finally:
        k.CloseHandle(h)


def foreign_over(box):
    """列出压在靶子上的**别人**的窗（标题 + pid + 进程名），只报不挪。

    为什么要报：`clear_overlay()` 按 pid 只处理我们自己的窗，而 build 21 的 2D 档成片里一直有个
    带绿色块的白窗压在靶子中部。它不影响「镜头有没有框到那一角」的判据（母带录的就是屏幕那块区域，
    压着谁拍到的就是谁），但会影响「这一下真的点在靶子上吗」——那一条现在由
    `assert_point_on_target` 兜住。这里只负责把它的身份打进日志，别再留一个查不清的悬案。
    """
    bx, by, bw, bh = box
    tgt, ball = find_hwnd(TARGET_TITLE), find_hwnd(BALL_TITLE)
    out = []
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)

    def each(h, lp):
        if h in (tgt, ball) or not u.IsWindowVisible(h):
            return True
        r = wt.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        if r.right <= bx or r.bottom <= by or r.left >= bx + bw or r.top >= by + bh:
            return True
        pid = wt.DWORD()
        u.GetWindowThreadProcessId(h, ctypes.byref(pid))
        out.append((win_title(h), pid.value, (r.left, r.top, r.right, r.bottom)))
        return True
    u.EnumWindows(cb(each), 0)
    return out


def assert_point_on_target(name, x, y):
    """点下去之前先问一句：这个角现在归谁。

    为什么必须问：build 21 头一趟 2D 档的成片里，靶子右半边被一个**不是我们进程**的窗压着
    （`.pack/card-corner/sheet-build21.png` 上排看得清清楚楚，右上/右下那颗色块整个被盖住），
    而 `clear_overlay()` 按 pid 只挪我们自己的窗，别人的窗它不碰——于是那两下点在了别人身上，
    判据却照样 4/4 全绿：它比的是「母带那一角的内容有没有被框进成片」，而母带录的是**屏幕那块
    区域**，压在上面的是谁都一样。镜头取景这个 bug 确实被验到了，但「点边角」这三个字没验到。
    所以这里宁可炸也不放行：这一趟不算，清干净桌面重跑。
    """
    h = top_owner(x, y)
    tgt = find_hwnd(TARGET_TITLE)
    if h != tgt:
        raise RuntimeError(
            f"{name} 这一点 (x{x},y{y}) 落在「{win_title(h) if h else '<无窗>'}」上，不是靶子——"
            f"有别的窗压住了边角，这一趟的判据不成立，请把那个窗挪开再跑")


def open_target():
    """起验收靶子窗口，返回它的窗口矩形和客户区矩形（屏幕坐标）。

    目标由脚本自己开，四角在哪才是已知的；靶子的四角画了高对比色块，成片里有没有那一角
    才判得准。GetWindowRect 含 Win11 那圈不可见缩放边（左右下各 8px、上 31px 是标题栏），
    色块贴在客户区角上，所以点击和取样都以客户区为准。
    """
    p = subprocess.Popen([sys.executable, str(ROOT / "tools" / "corner-target.py"),
                          *map(str, WIN)], env={**os.environ, "PYTHONIOENCODING": "utf-8"})
    for _ in range(40):
        time.sleep(0.5)
        hwnd = find_hwnd(TARGET_TITLE)
        if hwnd:
            u.SetForegroundWindow(hwnd)
            time.sleep(1.5)
            return rects(hwnd), p, hwnd
    raise RuntimeError("验收靶子没起起来")


def card_center(name):
    """向导里的选项卡命中的是卡内那个文字标签（25x16），点它的中心仍落在卡的点击热区里（plan-accept 这么验过）。
    向导窗刚开时 UIA 树要一会儿才齐，所以重试几次。"""
    for _ in range(12):
        r = rect_of(name, within="plan-win")
        if r and r[2] > 0 and r[3] > 0:
            return r[0] + r[2] // 2, r[1] + r[3] // 2
        time.sleep(0.5)
    raise RuntimeError(f"向导里没有 {name}")


def start_via_wizard(geo):
    """右键小球 → 取景向导 → 选「窗口」→ 开始录制 → 点目标窗口正中把它拾起来。

    装机版现在必须先过向导窗（#100），老的 rec-accept.py 直接按下「开始录屏」就录，
    现在已经录不起来——这也是那套验收这几天一直卡在 rec-stop 的真正原因。
    """
    for i in range(3):
        click(*ball_center(), right=True)
        time.sleep(0.8)
        if ps(UIA, "invoke", "-Name", "rec-start") == "invoked":
            break
        ps(GUI, "key", "esc")
        time.sleep(0.5)
    else:
        raise RuntimeError("向导都进不去：开始录屏三次没点亮")
    time.sleep(1.2)
    click(*card_center("plan-window"))
    time.sleep(0.4)
    if ps(UIA, "invoke", "-Name", "plan-start", "-Within", "plan-win") != "invoked":
        raise RuntimeError("向导里的「开始录制」没点亮")
    time.sleep(1.5)
    cl, ct, cw, ch = geo["client"]
    # 拾取点刻意避开向导窗原来那块中心区域（666..1254 × 336..696）：重合时按中心点会拾到别的窗口
    px, py = cl + int(cw * 0.2), ct + int(ch * 0.3)
    move(px, py)
    time.sleep(0.9)
    click(px, py)                       # 光标停在目标窗口上让拾取层描边，再按一下确认
    time.sleep(1.5)


def stop_recording():
    """右键小球点「停止录屏」。和开录一样要重试：菜单偶尔不弹（指针刚在靶子上点完四下，小球那一下
    被吞掉），只试一次就会把整趟验收判成失败。"""
    for i in range(3):
        click(*ball_center(), right=True)
        time.sleep(0.8)
        if ps(UIA, "invoke", "-Name", "rec-stop") == "invoked":
            return
        ps(GUI, "key", "esc")
        time.sleep(0.5)
    raise RuntimeError("停不下来：右键菜单里三次都没有停止录屏")


def film_log_line(name):
    f = LOGS / f"app-{time.strftime('%Y%m%d')}.log"
    if not f.exists():
        return ""
    for l in reversed(f.read_text(encoding="utf-8", errors="replace").splitlines()):
        if "动态缩放:" in l and name in l:
            return l.strip()
    return ""


# ---------------------------------------------------------------- 主流程

def run_style(style, geo):
    """改设置 → 重启 App → 走向导开录 → 四角各点一下 → 停 → 量产物。

    每一击的两个读数：
      · 成片里那一段品牌橙高亮环（App 贴上去的）——它在不在、圆不圆、离画框边多远；
      · 母带那一角的色块内容钉在环心下能不能钉住（NCC），以及朝画布中心挪开 DECOY 还钉不钉得住。
    钉不住、或者挪开也照样钉得住，就是「点的是角、放的还是中间」。
    """
    s = json.loads(SETTINGS.read_text(encoding="utf-8"))
    s.update({"recordingZoomStyle": style, "recordingZoom": True})
    SETTINGS.write_text(json.dumps(s, ensure_ascii=False, indent=2), encoding="utf-8")
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Stop-Process -Force"])
    time.sleep(1.5)
    subprocess.Popen([str(EXE)], cwd=str(EXE.parent))
    for _ in range(30):
        time.sleep(1.0)
        out = ps(BALL)
        if out and not out.startswith("NO-"):
            time.sleep(2.5)
            break
    else:
        raise RuntimeError("App 重启后悬浮球没出来")

    before = set(RECS.glob("录屏_*.mp4"))
    # App 刚重启、菜单也抢过前台，开录前把靶子重新顶上来：拾取层和录制区都只认最上面那个窗口
    hwnd = find_hwnd(TARGET_TITLE)
    if not hwnd:
        raise RuntimeError("靶子窗口没了")
    u.SetForegroundWindow(hwnd)
    time.sleep(0.8)
    start_via_wizard(geo)
    time.sleep(1.0)
    cl, ct, cw, ch = geo["client"]
    over = foreign_over(geo["client"])
    if over:
        print(f"[{style}] 压在靶子上的别人的窗（不动它，只记身份）：")
        for t, pid, rc in over:
            print(f"       {t!r} pid={pid} {exe_name(pid)} rect={rc}")
    log = []
    for name, x, y in [("tl", cl + INSET, ct + INSET), ("tr", cl + cw - INSET, ct + INSET),
                       ("bl", cl + INSET, ct + ch - INSET), ("br", cl + cw - INSET, ct + ch - INSET)]:
        shoved = clear_overlay(geo["client"])
        if shoved:
            print(f"[{style}]  挪开压在靶子上的 App 窗口 {shoved}")
        assert_point_on_target(name, x, y)
        click(x, y)
        log.append({"corner": name, "x": x, "y": y, "wall": time.time()})
        time.sleep(2.9)
    stop_recording()
    film, meta = wait_output(before)
    master = film.parent / (film.stem.replace("_成片", "").replace("_缩放", "") + ".mp4")
    print(f"[{style}] 成片 {film.name} {meta}  母带 {master.name}")

    runs = halo_runs(film)
    print(f"[{style}] 高亮环 {len(runs)} 段：" +
          " ".join(f"{r['from']}~{r['to']}s(峰{r['peak_px']}橙)" for r in runs))
    if len(runs) < len(log):
        raise RuntimeError(f"四下点击只量到 {len(runs)} 段高亮环，成片里根本没有那一下的标记")
    # 一击一段、按时间排；间距该是脚本自己按 2.9 秒打的，偏了说明配对错了
    gaps = [round(runs[i + 1]["t"] - runs[i]["t"], 2) for i in range(len(log) - 1)]
    if any(abs(g - 2.9) > 0.8 for g in gaps):
        raise RuntimeError(f"高亮环间距 {gaps} 对不上 2.9 秒的点击节奏，配对不可信")
    k = meta["w"] / 1920          # 片子是 4K 档时所有阈值都要按宽折算
    mm = probe(master)
    t0 = runs[0]["t"]
    # 零点帧上按色块量出客户区在母带里的位置和尺寸（倍率、取样块、点击点全以它为准）
    box = client_box(master, t0, int(round(mm["w"] * RES)), f"m0-{style}")
    master_lo = frames(master, t0, t0 + 0.2, f"m0lo-{style}", int(round(mm["w"] * RES)))[
        int(t0 * STRIPE)]
    x0, y0, bw, bh = box
    if abs(bw - cw * RES) > 3 or abs(bh - ch * RES) > 3:
        print(f"[{style}] ⚠ 色块量出的客户区 {bw}x{bh}，期望 {cw * RES:.0f}x{ch * RES:.0f}，靶子可能被遮挡")
    # 裁到客户区本身：卡片把母带四角外那圈桌面换成了自己的阴影/背景，带着桌面去找就是假阴性
    win0 = master_lo[y0:y0 + bh, x0:x0 + bw]
    print(f"[{style}] 母带 {mm['w']}x{mm['h']} 半分辨率 {master_lo.shape}，客户区 {win0.shape}"
          f"（原点 {x0},{y0}）")
    mh, mw = win0.shape
    rows = []
    for i, e in enumerate(log):
        corner = e["corner"]
        # 点击点在「客户区（半分辨率）」里的坐标，和取样块左上角的差就是块内偏移
        cx = (e["x"] - cl) * RES
        cy = (e["y"] - ct) * RES
        ox = {"tl": 0, "tr": mw - PATCH, "bl": 0, "br": mw - PATCH}[corner]
        oy = {"tl": 0, "tr": 0, "bl": mh - PATCH, "br": mh - PATCH}[corner]
        run = runs[i]
        vt = run["t"]
        # 取样块从「这一击自己那一刻」的母带帧里取，不是从零点帧取：零点那一帧向导窗口还压在靶子
        # 右下角上（装机实测 2d/br 两帧差 78 灰度），拿被浮层挡住的角当模板当然钉不住，是假阴性。
        mlo = frames(master, vt, vt + 0.05, f"mlo-{style}-{corner}", int(round(mm["w"] * RES)))
        n = int(vt * STRIPE)
        mframe = mlo[n] if n in mlo else mlo[max(mlo)]
        win_lo = mframe[y0:y0 + bh, x0:x0 + bw]
        halo = halo_center(film, run, meta["w"])
        fr = frames(film, vt - SEARCH_HALF, vt + SEARCH_HALF, f"film-{style}-{corner}", w=int(1920 * RES))
        # 环心折到标称 1920 尺上（片子是 4K 档时读数要按宽折算），内容就钉在它底下量
        r = measure_one(win_lo, fr, corner, (cx - ox, cy - oy),
                        (halo["at"][0] / k, halo["at"][1] / k))
        r["corner"], r["vt"], r["halo"] = corner, round(vt, 3), halo
        r["ok"] = (r["ok"] and bool(halo) and halo.get("ok") and halo["edge"] >= 8 * k)
        r["shots"] = crop_shots(master, film, corner, run["peak"], style)
        rows.append(r)
        print(f"  {corner}: 环 {halo and halo.get('at')} r={halo and halo.get('r')} "
              f"离边={halo and halo.get('edge')} ｜ 角内容钉在环下 NCC={r['ncc']}（挪开 {DECOY}px 只有 "
              f"{r.get('decoy')}，差 {r.get('gain')}）倍率={r.get('scale')} 离边={r.get('edge')} "
              f"→ {'录到了' if r['ok'] else '没录到'}")
    return {"film": str(film), "master": str(master), "meta": meta, "anchor": t0,
            "runs": runs, "clicks": log, "measure": rows, "film_log": film_log_line(film.name)}


def main():
    styles = sys.argv[1:] or ["2d", "3d"]
    OUT.mkdir(parents=True, exist_ok=True)
    original = SETTINGS.read_bytes()
    result = {}
    geo, proc, hwnd = open_target()
    print("目标窗口矩形", geo["win"], "客户区", geo["client"])
    bad = []
    try:
        for style in styles:
            r = run_style(style, geo)
            result[style] = r
            bad += [f"{style}/{m['corner']}" for m in r["measure"] if not m["ok"]]
    finally:
        SETTINGS.write_bytes(original)
        subprocess.run(["powershell", "-NoProfile", "-Command",
                        "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Stop-Process -Force"])
        time.sleep(1.0)
        subprocess.Popen([str(EXE)], cwd=str(EXE.parent))
        try:
            proc.terminate()
        except Exception:
            pass
    json.dump({"geo": geo, "result": result, "failed": bad},
              open(OUT / "result.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("=== 结论 ===")
    print("全部四角都录到了" if not bad else "没录到：" + " ".join(bad))
    print("wrote", OUT / "result.json")
    return 0 if not bad else 1


if __name__ == "__main__":
    sys.exit(main())
