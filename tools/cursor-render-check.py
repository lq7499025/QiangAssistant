"""光标层实渲核对：用 <b>C# 自己生成</b>的那两条 ffmpeg 命令渲一遍，量橙色高亮的质心。

坐标域这件事光看表达式是看不出来的：环贴在母带坐标系里、运镜之前，所以它必须跟着内容一起
被 scale/crop 带走。这里的期望值是按相机链的映射独立算的（母带点 p 在不放大那一刻应该出现在
p·scale+offset 处），和代码里那条 overlay 表达式没有共同来源——错了会当场对不上。

跑法：
    set QIANG_CURSOR_DUMP=1 && dotnet test --filter 导出实渲核对用的命令
    python tools/cursor-render-check.py
"""
import json
import os
import subprocess
import sys

import numpy as np
from PIL import Image

FFMPEG = r"C:\Users\Administrator\AppData\Local\Microsoft\WinGet\Links\ffmpeg.exe"
DIR = os.path.join(os.environ.get("TEMP", "."), "qiang-cursor-render")
# 母带画成中灰＋黑格：任何地方都不许有橙色，否则判据会被内容带偏。


def run(args, cwd=DIR):
    p = subprocess.run(args, cwd=cwd, capture_output=True, text=True, errors="replace")
    if p.returncode != 0:
        print(p.stderr[-1500:])
        raise SystemExit(f"ffmpeg 失败: {' '.join(args[:6])}...")
    return p


def make_master(w, h, fps, seconds):
    run([FFMPEG, "-hide_banner", "-y", "-f", "lavfi",
         "-i", f"color=c=0x808080:s={w}x{h}:r={fps}:d={seconds}",
         "-vf", f"drawbox=x=0:y=0:w={w // 3}:h={h // 3}:c=black@0.5:t=fill,"
                f"drawbox=x={2 * w // 3}:y={2 * h // 3}:w={w // 4}:h={h // 4}:c=black@0.35:t=fill",
         "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "master.mp4"])


def qiang_mask(png):
    """返回橙色像素的 (x, y) 数组。判据用 r−b 而不是绝对色值：环是半透明贴上去的，
    压在不同背景上读数会飘，但 r−b 始终很大，而灰/黑内容接近 0。"""
    a = np.asarray(Image.open(png).convert("RGB")).astype(np.int16)
    m = (a[:, :, 0] - a[:, :, 2] > 70) & (a[:, :, 0] > 130)
    ys, xs = np.nonzero(m)
    return np.stack([xs, ys], 1).astype(np.float64)


def fit_center(pts):
    """同心圆环的最小二乘拟合圆心（Kasa）。被画面边缘裁掉一段也能 recovering 圆心，
    而质心会被裁掉的那一侧带偏——边角点击必须用这个，不能用质心。"""
    A = np.hstack([pts, np.ones((len(pts), 1))])
    b = (pts ** 2).sum(1)
    c = np.linalg.lstsq(A, b, rcond=None)[0]
    cx, cy = c[0] / 2, c[1] / 2
    r = np.sqrt(max(0.0, c[2] + cx * cx + cy * cy))
    return cx, cy, r


def main():
    cases_path = os.path.join(DIR, "cases.json")
    if not os.path.exists(cases_path):
        raise SystemExit("没有 cases.json，先按文件头那两行导出")
    doc = json.load(open(cases_path, encoding="utf-8"))
    make_master(doc["masterW"], doc["masterH"], doc["fps"], 6)
    bad = 0
    for case in doc["cases"]:
        out = f"out-{case['name']}.mp4"
        run([FFMPEG, "-hide_banner", "-y", "-nostdin", *case["args"]])
        size = os.path.getsize(os.path.join(DIR, out))
        print(f"\n[{case['name']}] {out} {size / 1e6:.1f}MB  scale={case['scale']:.3f} "
              f"offset=({case['offX']:.0f},{case['offY']:.0f})")
        for c in doc["clicks"]:
            png = f"f-{case['name']}-{c['t']}.png"
            run([FFMPEG, "-hide_banner", "-y", "-ss", str(c["t"]), "-i", out,
                 "-frames:v", "1", png])
            pts = qiang_mask(os.path.join(DIR, png))
            want_x = c["x"] * case["scale"] + case["offX"]
            want_y = c["y"] * case["scale"] + case["offY"]
            frame_w = case["canvasW"]
            frame_h = case["canvasH"]
            # 期望位置离画面边不到一圈环的半径：环被裁了，只能要求「它确实贴到了那条边」，
            # 也就是这一角真的有橙色像素顶到边上（旧版的内容被镜头挤出画面时这里会是空的）。
            clipped = (want_x < doc["haloRadius"] * case["scale"] or
                       want_y < doc["haloRadius"] * case["scale"] or
                       want_x > frame_w - doc["haloRadius"] * case["scale"] or
                       want_y > frame_h - doc["haloRadius"] * case["scale"])
            if len(pts) < 40:
                print(f"  t={c['t']}  点击({c['x']},{c['y']}) -> 期望({want_x:.0f},{want_y:.0f}) "
                      f"**橙色像素 {len(pts)} 个，几乎没有**  FAIL")
                bad += 1
                continue
            if clipped:
                near = min(pts[:, 0].min(), frame_w - pts[:, 0].max(),
                           pts[:, 1].min(), frame_h - pts[:, 1].max())
                ok = near <= 3
                bad += 0 if ok else 1
                print(f"  t={c['t']}  点击({c['x']},{c['y']}) -> 期望({want_x:.0f},{want_y:.0f}) "
                      f"贴边检查：最近边 {near:.1f}px、{len(pts)}px {'OK' if ok else 'FAIL'}")
                continue
            cx, cy, r = fit_center(pts)
            dx, dy = cx - want_x, cy - want_y
            ok = abs(dx) <= 5 and abs(dy) <= 5
            bad += 0 if ok else 1
            print(f"  t={c['t']}  点击({c['x']},{c['y']}) -> 期望({want_x:.0f},{want_y:.0f}) "
                  f"拟合圆心({cx:.1f},{cy:.1f}) r={r:.1f} 偏差({dx:+.1f},{dy:+.1f}) "
                  f"{'OK' if ok else 'FAIL'}")
    print(f"\n结论：{'全部对上' if bad == 0 else f'{bad} 处对不上'}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
