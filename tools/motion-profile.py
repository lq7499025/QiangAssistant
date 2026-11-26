"""从片子本身反推镜头曲线（倍率 + 平移）随时间怎么变，并量出加速度——用来和 FocuSee 逐帧对表。

为什么不读参数：FocuSee 的片子只有画面，没有滤镜串。而"日志说镜头到了哪"和"画面真的到了哪"
是两件事——取景夹子、fps 重采样、编码都在中间。同一把尺子量两边才叫比对，所以两边都只吃像素。

方法：相邻两帧做一次「尺度 + 平移」的全局配准（13 档尺度粗扫 + 两轮换半细化，FFT 互相关取峰、
抛物线亚像素），把每一步的相对尺度累乘成倍率曲线、相对平移累加成镜头轨迹。配准置信度低的步
（画面里内容自己变了、切镜头）直接丢，不污染曲线。采样统一到 30Hz：两边同一个时间步长，
速度和加速度才可比。曲线里的位移换算到「1920 尺」，参考片和我们的片子分辨率不同才摆在一起。

这把尺子先量自己：`--selftest` 造一段镜头曲线已知的片子（倍率和平移都是解析式），跑完比对
解出来的曲线。上一版就是没这一步，把「平移」乘错了单位（dx * W / s），速度量出 7 万 px/步，
五部参考片的表整个是废的。

用法：
    python tools/motion-profile.py --selftest
    python tools/motion-profile.py "D:/software/focusee/录屏/xxx.mp4" ours.mp4 ...
产物：.pack/motion-profile/<片名>.json + 终端一张对照表
"""
import json
import subprocess
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / ".pack" / "motion-profile"
FFMPEG = next((p for p in [ROOT / ".pack" / "engines" / "ffmpeg" / "ffmpeg.exe"] if p.exists()),
              Path("ffmpeg"))            # 随包引擎优先：版本和 App 渲染链一致
W = 384                 # 配准在缩小的灰度图上做：1920 太慢，384 足够定住全局镜头运动
H = 216
RATES = np.arange(0.88, 1.1201, 0.02)   # 单步（1/30 秒）尺度的粗网格：±12%。第一版只开到 ±6%，
                                        # 结果五部参考片和我们的成片全都顶在 1.06（ln=0.0583）这个网格
                                        # 天花板上——「最大单步倍率变化」量到的是尺子的上限，不是片子的。
RULER = 1920.0 / W          # 曲线在 384 宽的缩略图尺上量的，乘这个数换算到「1920 尺」——
                            # 参考片可能是 4K、我们的片子是 1080p，不换算就没有可比性
MIN_CONF = 0.35         # 互相关峰值/标准差归一化后低于它 = 这一帧的内容自己变了，不算镜头动过


def frames(path, fps=30):
    """按 fps 重采样成灰度小图序列。用管道直读，不落几千张 PNG。"""
    p = subprocess.run([str(FFMPEG), "-hide_banner", "-loglevel", "error", "-i", str(path),
                        "-vf", f"fps={fps},scale={W}:{H}:flags=bilinear,format=gray",
                        "-f", "rawvideo", "-"], capture_output=True)
    n = len(p.stdout) // (W * H)
    if n < 10:
        raise RuntimeError(f"{Path(path).name} 只读出 {n} 帧：{p.stderr[-200:]}")
    return np.frombuffer(p.stdout[:n * W * H], dtype=np.uint8).reshape(n, H, W).astype(np.float32)


def peak_shift(c):
    """互相关图 c 的峰位 → 带亚像素的全局平移 (dy, dx)。"""
    iy, ix = np.unravel_index(int(np.argmax(c)), c.shape)

    def sub(i0, i1, i2):
        d = (i0 - 2 * i1 + i2)
        return 0.0 if d == 0 else 0.5 * (i0 - i2) / d

    dy = (iy - H) if iy > H // 2 else iy
    dx = (ix - W) if ix > W // 2 else ix
    dy += sub(c[(iy - 1) % H, ix], c[iy, ix], c[(iy + 1) % H, ix])
    dx += sub(c[iy, (ix - 1) % W], c[iy, ix], c[iy, (ix + 1) % W])
    return dy if dy > -H / 3 else dy + H, dx if dx > -W / 3 else dx + W


def rescale(img, s):
    im = Image.fromarray(img.astype(np.uint8))
    w, h = max(8, round(W * s)), max(8, round(H * s))
    return np.asarray(im.resize((w, h), Image.BILINEAR), dtype=np.float32)


def place(img, s, fill):
    """把 img 按 s 缩放后居中贴进 384x216 的画布，返回画布和贴图原点在画布里的整数坐标。

    空出来的边填 b 的均值而不是填 0：填 0 等于给画布镶一圈假黑边，互相关的分子分母都被带偏，
    峰位会系统性往画布中心靠（尺度小于 1 时那圈空边最大能有百分之几的画面）。
    """
    r = rescale(img, s)
    oy, ox = int(round((H - r.shape[0]) / 2)), int(round((W - r.shape[1]) / 2))
    cv = np.full((H, W), fill, np.float32)
    ys, xs = max(0, oy), max(0, ox)
    ye, xe = min(H, oy + r.shape[0]), min(W, ox + r.shape[1])
    cv[ys:ye, xs:xe] = r[ys - oy:ye - oy, xs - ox:xe - ox]
    return cv, oy, ox


def fit_pair(a, b):
    """在尺度网格上找 (尺度, 平移) 里置信度最高的组合：把 a 缩放后居中，再和 b 配准。

    返回的平移是「b 相对 a  moved 多少」，单位就是这一幅小图的像素：峰值含义是
    b[t] ≈ canvas[t - d] = a[(t - d - oy)/s]，所以贴图原点那半边偏移 oy 要加回去。
    b 的 FFT 和能量在一整步里被所有尺度共用——不提出来的话每步要多算几十次二维 FFT，
    五部参考片加上我们的片子就得多跑十几分钟。粗网格 13 档 + 两轮换半细化（各 5 档），
    细化是为了让尺度连续：只吃粗网格的话单步尺度会钉在网格边缘（量到 1.03 = 网格上限的
    饱和值），zoom_step_max 就成了网格的读数而不是片子的读数。
    """
    bm = b - b.mean()
    fb, bn = np.fft.rfft2(bm), float((bm * bm).sum())
    fill = float(b.mean())

    def score(s):
        cv, oy, ox = place(a, s, fill)
        cm = cv - cv.mean()
        c = np.fft.irfft2(fb * np.conj(np.fft.rfft2(cm)), s=(H, W))
        conf = float(c.max() / (np.sqrt(float((cm * cm).sum()) * bn) + 1e-9))
        dy, dx = peak_shift(c)
        return conf, float(s), (dy + oy, dx + ox)

    conf, s, off = max((score(v) for v in RATES), key=lambda r: r[0])
    span = float(RATES[1] - RATES[0])
    for shrink in (0.5, 0.2):
        span *= shrink
        cand = max((score(s + span * q) for q in (-1, -0.5, 0, 0.5, 1) if s + span * q > 0.2),
                   key=lambda r: r[0])
        if cand[0] > conf:
            conf, s, off = cand
    return conf, s, off


def profile(path):
    fs = frames(path)
    steps = []
    for i in range(1, len(fs)):
        conf, s, (dy, dx) = fit_pair(fs[i - 1], fs[i])
        if conf < MIN_CONF:
            continue
        steps.append({"i": i, "s": s, "dy": dy, "dx": dx, "conf": conf})
    if not steps:
        raise RuntimeError(f"{Path(path).name} 一步都没配准上")
    zoom, x, y = 1.0, 0.0, 0.0
    curve = []
    for st in steps:
        zoom *= st["s"]
        # 累积的是「取景框左上角」在原始画面坐标系里的位置：先除以当前倍率再累加
        x += st["dx"] / zoom
        y += st["dy"] / zoom
        curve.append((st["i"] / 30.0, zoom, x * RULER, y * RULER))
    return {"frames": len(fs), "matched": len(steps), "curve": curve}


def metrics(prof):
    """镜头曲线的节奏指标：速度、加速度的峰值，以及「一步跳到位」的硬度。"""
    c = prof["curve"]
    if len(c) < 12:
        return {"note": "配准到的步太少，曲线不成形"}
    t = np.array([p[0] for p in c])
    zoom = np.array([p[1] for p in c])
    px = np.array([p[2] for p in c])
    py = np.array([p[3] for p in c])
    vx, vy = np.diff(px), np.diff(py)
    sp = np.hypot(vx, vy)
    ax, ay = np.diff(vx), np.diff(vy)
    acc = np.hypot(ax, ay)
    moving = sp > 0.3                      # 0.3px/步(30Hz) 以下算停着
    # 一个加速度样本夹在两个速度样本中间：两头都在动才算「镜头正在动时的加速度」，
    # 否则镜头起步/停住那一帧的跳变会混进中位数里。
    mv = moving[:-1] & moving[1:]
    acc_m = acc[mv] if mv.any() else acc
    lr = np.abs(np.diff(np.log(zoom)))
    return {
        "zoom_max": round(float(zoom.max()), 3),
        "moving_frames": int(moving.sum()),
        "speed_median_px": round(float(np.median(sp[moving])) if moving.any() else 0.0, 2),
        "speed_max_px": round(float(sp.max()), 2),
        "accel_median_px": round(float(np.median(acc_m)), 2),
        "accel_p99_px": round(float(np.percentile(acc_m, 99)), 2),
        "accel_max_px": round(float(acc.max()), 2),
        # 「抽搐」的读数：最大单帧加速度是中位数的几倍。丝滑的曲线里这个比值接近 1~2。
        "accel_ratio": round(float(acc_m.max() / (np.median(acc_m) + 1e-6)), 1) if len(acc_m) else None,
        "zoom_step_max": round(float(lr.max()), 4),
    }


SW, SH = 1536, 864          # 合成片源：和 384x216 同比例的 16:9，镜头怎么裁都不会露出画布外
Z0, DZ = 1.35, 0.60         # 倍率曲线 z(t) = Z0 + DZ·smoothstep(...)：推进 1.35 → 1.95
AX0, AY0, AXD, AYD = 30, 20, 300, 140   # 取景框左上角走的直线（源像素），配合倍率变化就是「边推边摇」
T0, DUR, N = 0.4, 1.6, 90   # 动作从 0.4s 起、1.6s 内完成，片子共 3 秒


def smooth(x):
    return x * x * (3.0 - 2.0 * x)


def synth(dst):
    """按解析式渲一段 30Hz 的小片子，返回 (真值倍率, 真值取景框 x, y)。"""
    src = Image.new("L", (SW, SH))
    dr = ImageDraw.Draw(src)
    rng = np.random.default_rng(7)
    for _ in range(900):
        x, y = int(rng.integers(0, SW - 90)), int(rng.integers(0, SH - 60))
        w, h = int(rng.integers(14, 90)), int(rng.integers(14, 60))
        dr.rectangle([x, y, x + w, y + h], fill=int(rng.integers(24, 232)))
    zs, axs, ays = [], [], []
    buf = bytearray()
    for i in range(N):
        t = i / 30.0
        e = smooth(min(1.0, max(0.0, (t - T0) / DUR)))
        z = Z0 + DZ * e
        ax, ay = AX0 + AXD * e, AY0 + AYD * e
        cw = min(SW - int(ax), round(SW / z))
        ch = min(SH - int(ay), round(cw * H / W))
        buf += np.asarray(src.crop((int(ax), int(ay), int(ax) + cw, int(ay) + ch))
                          .resize((W, H), Image.BILINEAR), dtype=np.uint8).tobytes()
        zs.append(z)
        axs.append(ax)
        ays.append(ay)
    proc = subprocess.run([str(FFMPEG), "-y", "-hide_banner", "-loglevel", "error",
                           "-f", "rawvideo", "-pix_fmt", "gray", "-s", f"{W}x{H}", "-r", "30",
                           "-i", "pipe:0", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18",
                           "-pix_fmt", "yuv420p", str(dst)], input=bytes(buf), capture_output=True)
    if proc.returncode != 0:
        raise RuntimeError(proc.stderr[-300:].decode("utf-8", "replace"))
    return np.array(zs), np.array(axs), np.array(ays)


def selftest():
    """尺子的自检：镜头曲线是自己写的解析式，量出来的必须和它对上（单位错、符号错都会在这里露馅）。

    平移那条真值不是「取景框走了多少源像素」而是尺子约定的量：由 b[t] = a[(t-d)/s] 推得
    报告值 X(t) = Z0·(1920/SW)·(ax0 - ax_t)——注意是 ax0 减 ax_t（镜头往右摇 = 画面往左走），
    上一版把符号和单位都写错就是这个式子对不上。
    """
    OUT.mkdir(parents=True, exist_ok=True)
    vid = OUT / "selftest.mp4"
    zs, axs, ays = synth(vid)
    prof = profile(vid)
    cur = np.array(prof["curve"])
    idx = np.rint(cur[:, 0] * 30).astype(int)       # 曲线时间戳 × 30 = 帧号（必须四舍五入：3/30 存成 0.0999…）
    tz = zs[idx] / zs[0]
    tx = Z0 * (1920.0 / SW) * (axs[0] - axs[idx])
    ty = Z0 * (1920.0 / SW) * (ays[0] - ays[idx])
    rel = np.abs(cur[:, 1] - tz) / tz
    ex = np.abs(cur[:, 2] - tx).max()
    ey = np.abs(cur[:, 3] - ty).max()
    travel = max(abs(tx[-1] - tx[0]), abs(ty[-1] - ty[0]), 1.0)
    m = metrics(prof)
    print(f"片子：{vid.name}  帧 {prof['frames']}  配准上 {prof['matched']}/{len(zs) - 1}")
    print(f"倍率  真值 {tz.min():.3f}→{tz.max():.3f}  量到 {cur[:,1].min():.3f}→{cur[:,1].max():.3f}"
          f"  最大相对误差 {rel.max() * 100:.1f}%")
    print(f"平移  真值行程 {travel:.0f}px(1920尺)  误差 x {ex:.0f}px / y {ey:.0f}px"
          f"  = 行程的 {ex / travel * 100:.0f}% / {ey / travel * 100:.0f}%")
    print(f"速度  真值峰值 {np.abs(np.diff(tx)).max() + np.abs(np.diff(ty)).max():.1f}px/步"
          f"  量到 {m['speed_max_px']}px/步")
    print("节奏指标 " + json.dumps(m, ensure_ascii=False))
    checks = {
        "倍率曲线": rel.max() <= 0.08,
        "平移不溢出": max(ex, ey) <= 0.15 * travel + 25,
        "单步尺度没顶到网格边": m["zoom_step_max"] < 0.055,
        "配准覆盖率": prof["matched"] >= 0.9 * (len(zs) - 1),
    }
    for k, ok in checks.items():
        print(("  ok  " if ok else "  FAIL ") + k)
    return 0 if all(checks.values()) else 1


def main(argv):
    if argv[:1] == ["--selftest"]:
        return selftest()
    OUT.mkdir(parents=True, exist_ok=True)
    rows = []
    for arg in argv:
        p = Path(arg)
        prof = profile(p)
        m = metrics(prof)
        m["file"] = p.name
        rows.append(m)
        json.dump({"curve": prof["curve"], "metrics": m},
                  open(OUT / f"{p.stem}.json", "w", encoding="utf-8"), ensure_ascii=False)
        print(json.dumps(m, ensure_ascii=False))
    keys = [k for k in ("zoom_max", "speed_max_px", "accel_median_px", "accel_p99_px",
                        "accel_max_px", "accel_ratio", "zoom_step_max") if any(k in r for r in rows)]
    print("\n" + "file".ljust(38) + "".join(k.ljust(16) for k in keys))
    for r in rows:
        print(r["file"][:36].ljust(38) +
              "".join(str(r.get(k, "-")).ljust(16) for k in keys))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
